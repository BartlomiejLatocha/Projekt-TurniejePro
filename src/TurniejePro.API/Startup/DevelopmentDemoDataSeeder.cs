using Microsoft.EntityFrameworkCore;
using TurniejePro.Data;
using TurniejePro.Domain;
using TurniejePro.Domain.Enums;
using TurniejePro.Domain.Scheduling;

namespace TurniejePro.Api.Startup;

/// <summary>
/// Wynik próby zasilenia bazy danymi demo w środowisku Development.
/// </summary>
public enum DemoSeedResult
{
    /// <summary>Seed danych demo jest wyłączony w konfiguracji.</summary>
    Disabled,

    /// <summary>W bazie istnieją już turnieje, nic nie zmieniono.</summary>
    AlreadyExists,

    /// <summary>Utworzono turnieje demo (liga i puchar) z drużynami, terminarzem i wynikami.</summary>
    Seeded
}

/// <summary>
/// Tworzy przykładowe dane demo (turniej ligowy i pucharowy z drużynami, zawodnikami,
/// terminarzem i częściowymi wynikami) przy pustej bazie w środowisku Development (KAN-316).
/// </summary>
public static partial class DevelopmentDemoDataSeeder
{
    private const int RoundSpacingDays = 7;

    public static async Task<DemoSeedResult> SeedAsync(
        TurniejeProDbContext dbContext,
        ScheduleService scheduleService,
        MatchResultService matchResultService,
        DevSeedOptions options,
        Guid? organizerId,
        ILogger logger,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(scheduleService);
        ArgumentNullException.ThrowIfNull(matchResultService);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        if (!options.SeedDemoData)
        {
            return DemoSeedResult.Disabled;
        }

        if (await dbContext.Tournaments.AnyAsync(cancellationToken))
        {
            return DemoSeedResult.AlreadyExists;
        }

        var baseDate = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(-14).AddHours(18), TimeSpan.Zero);

        var league = CreateTournamentWithTeams(
            name: "Liga Miejska Piłki Nożnej (Demo)",
            discipline: "football",
            format: TournamentFormat.League,
            startsAt: baseDate,
            organizerId: organizerId,
            scoringRules: ScoringRules.DefaultLeague,
            teamsSpec:
            [
                ("FC Orły Warszawa", "orly@demo.turniejepro.pl", [("Jan Kowalski", 9), ("Piotr Nowak", 10), ("Marek Zieliński", 1)]),
                ("KS Błyskawica Kraków", "blyskawica@demo.turniejepro.pl", [("Tomasz Wiśniewski", 7), ("Adam Wójcik", 11), ("Kamil Kamiński", 12)]),
                ("Wicher Gdańsk", "wicher@demo.turniejepro.pl", [("Michał Lewandowski", 8), ("Paweł Dąbrowski", 5), ("Łukasz Szymański", 22)]),
                ("Sokół Wrocław", "sokol@demo.turniejepro.pl", [("Jakub Woźniak", 4), ("Mateusz Kozłowski", 14), ("Bartosz Jankowski", 19)])
            ]);

        var cup = CreateTournamentWithTeams(
            name: "Puchar Wiosny Siatkówki (Demo)",
            discipline: "volleyball",
            format: TournamentFormat.Cup,
            startsAt: baseDate.AddDays(3),
            organizerId: organizerId,
            scoringRules: new ScoringRules(3, 0, 0, allowDraws: false),
            teamsSpec:
            [
                ("Tytani Katowice", "tytani@demo.turniejepro.pl", [("Dawid Mazur", 3), ("Krzysztof Krawczyk", 6), ("Szymon Piotrowski", 15)]),
                ("Huragan Poznań", "huragan@demo.turniejepro.pl", [("Oskar Grabowski", 2), ("Filip Pawłowski", 11), ("Maciej Michalski", 18)]),
                ("Grom Lublin", "grom@demo.turniejepro.pl", [("Igor Nowicki", 13), ("Wiktor Adamczyk", 21), ("Karol Dudek", 24)]),
                ("Rakiety Szczecin", "rakiety@demo.turniejepro.pl", [("Patryk Zając", 1), ("Rafał Wieczorek", 16), ("Dominik Jabłoński", 20)])
            ]);

        dbContext.Tournaments.AddRange(league, cup);
        await dbContext.SaveChangesAsync(cancellationToken);

        var leagueMatches = await scheduleService.GenerateScheduleAsync(
            league.Id,
            ScheduleSeeding.Registration,
            new RoundDates(league.StartsAt.AddDays(1), RoundSpacingDays),
            cancellationToken);

        await EnterLeagueDemoResultsAsync(matchResultService, league.Id, leagueMatches, cancellationToken);

        var cupMatches = await scheduleService.GenerateScheduleAsync(
            cup.Id,
            ScheduleSeeding.Registration,
            new RoundDates(cup.StartsAt.AddDays(1), RoundSpacingDays),
            cancellationToken);

        await EnterCupDemoResultsAsync(matchResultService, cup.Id, cupMatches, cancellationToken);

        LogSeeded(logger, league.Name, cup.Name);
        return DemoSeedResult.Seeded;
    }

    private static Tournament CreateTournamentWithTeams(
        string name,
        string discipline,
        TournamentFormat format,
        DateTimeOffset startsAt,
        Guid? organizerId,
        ScoringRules scoringRules,
        IReadOnlyList<(string TeamName, string ContactEmail, IReadOnlyList<(string FullName, int JerseyNumber)> Players)> teamsSpec)
    {
        var tournament = new Tournament(
            name: name,
            discipline: discipline,
            format: format,
            startsAt: startsAt,
            maxTeams: 8,
            organizerId: organizerId,
            scoringRules: scoringRules);

        tournament.OpenRegistration();

        foreach (var (teamName, contactEmail, players) in teamsSpec)
        {
            var team = new Team(teamName, tournament.Id, captainId: organizerId, contactEmail: contactEmail);
            foreach (var (fullName, jerseyNumber) in players)
            {
                team.AddPlayer(fullName, jerseyNumber);
            }

            team.Accept();
            tournament.Teams.Add(team);
        }

        return tournament;
    }

    private static async Task EnterLeagueDemoResultsAsync(
        MatchResultService matchResultService,
        Guid tournamentId,
        IReadOnlyList<Match> matches,
        CancellationToken cancellationToken)
    {
        // Uzupełniamy dwie z trzech kolejek: tabela i statystyki są zapełnione, a turniej pozostaje w trakcie.
        (int Round, int Position, int HomeScore, int AwayScore)[] results =
        [
            (1, 1, 2, 1),
            (1, 2, 1, 1),
            (2, 1, 3, 0),
            (2, 2, 0, 2)
        ];

        await ApplyResultsAsync(matchResultService, tournamentId, matches, results, cancellationToken);
    }

    private static async Task EnterCupDemoResultsAsync(
        MatchResultService matchResultService,
        Guid tournamentId,
        IReadOnlyList<Match> matches,
        CancellationToken cancellationToken)
    {
        // Rozgrywamy oba półfinały (runda 1), dzięki czemu finaliści automatycznie awansują do finału.
        (int Round, int Position, int HomeScore, int AwayScore)[] results =
        [
            (1, 1, 3, 1),
            (1, 2, 2, 3)
        ];

        await ApplyResultsAsync(matchResultService, tournamentId, matches, results, cancellationToken);
    }

    private static async Task ApplyResultsAsync(
        MatchResultService matchResultService,
        Guid tournamentId,
        IReadOnlyList<Match> matches,
        IReadOnlyList<(int Round, int Position, int HomeScore, int AwayScore)> results,
        CancellationToken cancellationToken)
    {
        var bySlot = matches.ToDictionary(m => (m.Round, m.Position));
        foreach (var (round, position, homeScore, awayScore) in results)
        {
            if (bySlot.TryGetValue((round, position), out var match))
            {
                await matchResultService.SetResultAsync(tournamentId, match.Id, homeScore, awayScore, cancellationToken);
            }
        }
    }

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Zasilono bazę danymi demo (Development): „{LeagueName}” oraz „{CupName}”.")]
    private static partial void LogSeeded(ILogger logger, string leagueName, string cupName);
}
