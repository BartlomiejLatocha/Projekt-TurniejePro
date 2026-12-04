using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using TurniejePro.Contracts.Standings;
using TurniejePro.Data;
using TurniejePro.Domain;
using TurniejePro.Domain.Enums;
using TurniejePro.Domain.Exceptions;
using TurniejePro.Domain.Scheduling;
using TurniejePro.Domain.Statistics;
using Xunit;

namespace TurniejePro.Tests;

/// <summary>
/// KAN-328: serwis statystyk na prawdziwej bazie (SQLite w pamięci) i usługach z kontenera API. Terminarz i wyniki
/// powstają przez <see cref="ScheduleService"/> i <see cref="MatchResultService"/>, tak jak w działającej aplikacji.
/// </summary>
public class TeamStatisticsServiceTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory;

    public TeamStatisticsServiceTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
        _ = factory.CreateClient(); // uruchamia host i tworzy bazę
    }

    [Fact]
    public async Task UnknownTournament_ThrowsNotFound()
    {
        var id = Guid.NewGuid();

        var exception = await Assert.ThrowsAsync<NotFoundException>(() => StatisticsAsync(id));

        Assert.Contains(id.ToString(), exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TournamentWithoutTeams_GivesAnEmptyList()
    {
        var tournamentId = await SeedTournamentAsync(TournamentFormat.League);

        Assert.Empty(await StatisticsAsync(tournamentId));
    }

    [Fact]
    public async Task OnlyAcceptedTeamsAreListed_AndMatchesWithOthersDoNotCount()
    {
        var tournamentId = await SeedTournamentAsync(TournamentFormat.League);
        var ids = await SeedAsync(tournamentId, db =>
        {
            var alfa = Accepted("Alfa", tournamentId);
            var beta = Accepted("Beta", tournamentId);
            var pending = new Team("Oczekująca", tournamentId);
            var rejected = new Team("Odrzucona", tournamentId);
            rejected.Reject();
            db.Teams.AddRange(alfa, beta, pending, rejected);
            db.Matches.AddRange(
                Finished(tournamentId, 1, alfa, beta, 2, 0),
                Finished(tournamentId, 2, alfa, pending, 9, 0),
                Finished(tournamentId, 3, rejected, beta, 4, 1));
            return new[] { alfa.Id, beta.Id };
        });

        var statistics = await StatisticsAsync(tournamentId);

        Assert.Equal(ids, statistics.Select(s => s.TeamId));
        Assert.Equal((1, 2, 0, 3), (statistics[0].Played, statistics[0].GoalsFor, statistics[0].GoalsAgainst, statistics[0].Points));
        Assert.Equal((1, 0, 2, 0), (statistics[1].Played, statistics[1].GoalsFor, statistics[1].GoalsAgainst, statistics[1].Points));
    }

    [Fact]
    public async Task Points_UseTheScoringRulesOfTheTournament()
    {
        var tournamentId = await SeedTournamentAsync(TournamentFormat.League, new ScoringRules(5, 2, 1));
        await SeedAsync(tournamentId, db =>
        {
            var alfa = Accepted("Alfa", tournamentId);
            var beta = Accepted("Beta", tournamentId);
            db.Teams.AddRange(alfa, beta);
            db.Matches.AddRange(Finished(tournamentId, 1, alfa, beta, 1, 0), Finished(tournamentId, 2, beta, alfa, 3, 3));
            return 2;
        });

        var statistics = await StatisticsAsync(tournamentId);

        Assert.Equal([7, 3], statistics.Select(s => s.Points));
    }

    [Fact]
    public async Task League_HasTheSameNumbersAndOrderAsTheStandingsEndpoint()
    {
        var tournamentId = await SeedTournamentWithAcceptedTeamsAsync(TournamentFormat.League, 5);
        await GenerateScheduleAsync(tournamentId);
        var matches = await MatchesAsync(tournamentId);
        for (var index = 0; index < matches.Count; index++)
        {
            await SetResultAsync(tournamentId, matches[index].Id, index % 3, index % 2);
        }

        var statistics = await StatisticsAsync(tournamentId);
        var standings = await _factory.CreateClient().GetFromJsonAsync<StandingsResponse>($"/api/v1/tournaments/{tournamentId}/standings");

        Assert.Equal(
            standings!.Rows.Select(r => (r.TeamId, r.TeamName, r.Played, r.Won, r.Drawn, r.Lost, r.GoalsFor, r.GoalsAgainst, r.Points)),
            statistics.Select(s => (s.TeamId, s.TeamName, s.Played, s.Won, s.Drawn, s.Lost, s.GoalsFor, s.GoalsAgainst, s.Points)));
        Assert.All(statistics, s => Assert.Equal(4, s.Form.Count));
    }

    [Fact]
    public async Task Cup_ByeIsNotAMatch()
    {
        var tournamentId = await SeedTournamentWithAcceptedTeamsAsync(TournamentFormat.Cup, 3);
        await GenerateScheduleAsync(tournamentId);
        var matches = await MatchesAsync(tournamentId);
        var byeTeam = matches.Single(m => m.IsBye).HomeTeamId ?? matches.Single(m => m.IsBye).AwayTeamId;

        Assert.All(await StatisticsAsync(tournamentId), s => Assert.Equal(0, s.Played));

        var played = matches.Single(m => m.Round == 1 && !m.IsBye);
        await SetResultAsync(tournamentId, played.Id, 2, 1);
        var statistics = await StatisticsAsync(tournamentId);

        // Domyślna kolejność jak w tabeli: zwycięzca, drużyna z wolnym losem (bilans 0), pokonany (bilans −1)
        Assert.Equal([played.HomeTeamId!.Value, byeTeam!.Value, played.AwayTeamId!.Value], statistics.Select(s => s.TeamId));
        Assert.Equal([1, 0, 1], statistics.Select(s => s.Played));
        Assert.Equal([3, 0, 0], statistics.Select(s => s.Points));
    }

    [Fact]
    public async Task GroupsAndCup_CountsBothPhases()
    {
        var tournamentId = await SeedTournamentWithAcceptedTeamsAsync(TournamentFormat.GroupsAndCup, 6);
        await GenerateScheduleAsync(tournamentId);
        foreach (var match in await MatchesAsync(tournamentId))
        {
            await SetResultAsync(tournamentId, match.Id, 1, 0);
        }

        // Drabinka powstała po ostatnim meczu grupowym: dwa półfinały i finał
        foreach (var semifinal in (await MatchesAsync(tournamentId)).Where(m => !m.IsGroupStage && m.HomeTeamId is not null))
        {
            await SetResultAsync(tournamentId, semifinal.Id, 2, 0);
        }

        var final = (await MatchesAsync(tournamentId)).Single(m => m.Status == Domain.Enums.MatchStatus.Scheduled);
        await SetResultAsync(tournamentId, final.Id, 3, 1);

        var statistics = await StatisticsAsync(tournamentId);

        // 6 meczów grupowych i 3 w drabince, każdy liczony obu drużynom
        Assert.Equal(18, statistics.Sum(s => s.Played));
        Assert.Equal([2, 2, 3, 3, 4, 4], statistics.Select(s => s.Played).Order());
        var champion = statistics.Single(s => s.TeamId == final.HomeTeamId);
        Assert.Equal(4, champion.Played);
        Assert.Equal(MatchOutcome.Win, champion.Form[^1]);
    }

    [Fact]
    public async Task CorrectedResult_IsVisibleImmediately()
    {
        var tournamentId = await SeedTournamentWithAcceptedTeamsAsync(TournamentFormat.League, 2);
        await GenerateScheduleAsync(tournamentId);
        var match = Assert.Single(await MatchesAsync(tournamentId));
        await SetResultAsync(tournamentId, match.Id, 3, 0);
        var before = await StatisticsAsync(tournamentId);

        await SetResultAsync(tournamentId, match.Id, 0, 1);
        var after = await StatisticsAsync(tournamentId);

        Assert.Equal(match.HomeTeamId, before[0].TeamId);
        Assert.Equal(match.AwayTeamId, after[0].TeamId);
        Assert.Equal((0, 1, 1), (after[1].Won, after[1].Lost, after[1].ScorelessMatches));
    }

    // --- Pomocnicze ---

    private Task<IReadOnlyList<TeamStatistics>> StatisticsAsync(Guid tournamentId) =>
        InScopeAsync(services => services.GetRequiredService<TeamStatisticsService>().GetForTournamentAsync(tournamentId));

    private Task<IReadOnlyList<Match>> GenerateScheduleAsync(Guid tournamentId) =>
        InScopeAsync(services => services.GetRequiredService<ScheduleService>().GenerateScheduleAsync(tournamentId));

    private Task<Match> SetResultAsync(Guid tournamentId, Guid matchId, int homeScore, int awayScore) =>
        InScopeAsync(services => services.GetRequiredService<MatchResultService>().SetResultAsync(tournamentId, matchId, homeScore, awayScore));

    private Task<List<Match>> MatchesAsync(Guid tournamentId) =>
        InScopeAsync(services => Task.FromResult(services.GetRequiredService<TurniejeProDbContext>().Matches
            .Where(m => m.TournamentId == tournamentId)
            .AsEnumerable()
            .OrderBy(m => m.Round)
            .ThenBy(m => m.Position)
            .ToList()));

    private Task<Guid> SeedTournamentAsync(TournamentFormat format, ScoringRules? scoringRules = null) =>
        InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<TurniejeProDbContext>();
            var tournament = new Tournament(
                $"Statystyki {Guid.NewGuid():N}", "football", format, DateTimeOffset.UtcNow.AddDays(7), 16, scoringRules: scoringRules);
            db.Tournaments.Add(tournament);
            await db.SaveChangesAsync();
            return tournament.Id;
        });

    private async Task<Guid> SeedTournamentWithAcceptedTeamsAsync(TournamentFormat format, int teamCount)
    {
        var tournamentId = await SeedTournamentAsync(format);
        await SeedAsync(tournamentId, db =>
        {
            db.Teams.AddRange(Enumerable.Range(1, teamCount).Select(number => Accepted($"Drużyna {number}", tournamentId)));
            return teamCount;
        });

        return tournamentId;
    }

    private Task<T> SeedAsync<T>(Guid tournamentId, Func<TurniejeProDbContext, T> seed) =>
        InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<TurniejeProDbContext>();
            Assert.NotNull(await db.Tournaments.FindAsync(tournamentId));
            var result = seed(db);
            await db.SaveChangesAsync();
            return result;
        });

    private async Task<T> InScopeAsync<T>(Func<IServiceProvider, Task<T>> action)
    {
        using var scope = _factory.Services.CreateScope();
        return await action(scope.ServiceProvider);
    }

    private static Team Accepted(string name, Guid tournamentId)
    {
        var team = new Team(name, tournamentId);
        team.Accept();
        return team;
    }

    private static Match Finished(Guid tournamentId, int round, Team home, Team away, int homeScore, int awayScore)
    {
        var match = new Match(tournamentId, round, 1, home.Id, away.Id);
        match.SetResult(homeScore, awayScore);
        return match;
    }
}
