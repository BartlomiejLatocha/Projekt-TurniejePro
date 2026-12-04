using TurniejePro.Domain;
using TurniejePro.Domain.Scheduling;
using TurniejePro.Domain.Standings;
using TurniejePro.Domain.Statistics;
using Xunit;

namespace TurniejePro.Tests;

/// <summary>KAN-328: statystyki drużyn według definicji z <c>docs/statistics.md</c> (KAN-327).</summary>
public class TeamStatisticsCalculatorTests
{
    private const MatchOutcome W = MatchOutcome.Win;
    private const MatchOutcome D = MatchOutcome.Draw;
    private const MatchOutcome L = MatchOutcome.Loss;

    private static readonly Guid TournamentId = Guid.NewGuid();

    // --- Przykład z dokumentacji ---

    [Fact]
    public void DocumentedExample_GivesExactlyTheNumbersFromTheDocumentation()
    {
        var eagles = NewTeam("Orły");
        var falcons = NewTeam("Sokoły");
        var wolves = NewTeam("Wilki");
        var matches = new[]
        {
            Finished(1, eagles, falcons, 3, 1),
            Finished(2, wolves, eagles, 0, 0),
            Finished(3, falcons, wolves, 2, 0),
            Scheduled(4, falcons, eagles)
        };

        // Kolejność wejściowa inna niż wynikowa
        var statistics = TeamStatisticsCalculator.Calculate([wolves, eagles, falcons], matches, ScoringRules.DefaultLeague);

        Assert.Equal(["Orły", "Sokoły", "Wilki"], statistics.Select(s => s.TeamName));
        AssertNumbers(statistics[0], eagles, played: 2, won: 1, drawn: 1, lost: 0, goalsFor: 3, goalsAgainst: 1, points: 4, cleanSheets: 1, scoreless: 1, W, D);
        AssertNumbers(statistics[1], falcons, played: 2, won: 1, drawn: 0, lost: 1, goalsFor: 3, goalsAgainst: 3, points: 3, cleanSheets: 1, scoreless: 0, L, W);
        AssertNumbers(statistics[2], wolves, played: 2, won: 0, drawn: 1, lost: 1, goalsFor: 0, goalsAgainst: 2, points: 1, cleanSheets: 1, scoreless: 2, D, L);
        Assert.Equal([2, 0, -2], statistics.Select(s => s.GoalDifference));
        Assert.Equal([50.0, 50.0, 0.0], statistics.Select(s => s.WinPercentage));
        Assert.Equal([1.5, 1.5, 0.0], statistics.Select(s => s.AverageGoalsFor));
        Assert.Equal([0.5, 1.5, 1.0], statistics.Select(s => s.AverageGoalsAgainst));
    }

    // --- Brak meczów i mecze, które się nie liczą ---

    [Fact]
    public void TeamWithoutMatches_HasZeros_NoRatios_AndEmptyForm()
    {
        var team = NewTeam("Nowi");

        var statistics = Assert.Single(TeamStatisticsCalculator.Calculate([team], [], ScoringRules.DefaultLeague));

        AssertNumbers(statistics, team, played: 0, won: 0, drawn: 0, lost: 0, goalsFor: 0, goalsAgainst: 0, points: 0, cleanSheets: 0, scoreless: 0);
        Assert.Null(statistics.WinPercentage);
        Assert.Null(statistics.AverageGoalsFor);
        Assert.Null(statistics.AverageGoalsAgainst);
    }

    [Fact]
    public void OnlyFinishedMatchesBetweenTwoListedTeamsCount()
    {
        var home = NewTeam("Gospodarze");
        var away = NewTeam("Goście");
        var outsider = NewTeam("Spoza listy");

        var inProgress = Scheduled(3, home, away);
        inProgress.StartMatch();
        var cancelled = Finished(4, home, away, 7, 0);
        cancelled.Cancel();
        var bye = new Match(TournamentId, 5, 1, home.Id);
        bye.MarkAsBye();
        var unknownOpponent = new Match(TournamentId, 6, 1, home.Id);
        unknownOpponent.SetResult(5, 0);

        var statistics = TeamStatisticsCalculator.Calculate(
            [home, away],
            [Finished(1, home, away, 2, 1), Scheduled(2, away, home), inProgress, cancelled, bye, unknownOpponent, Finished(7, outsider, home, 4, 0), Finished(8, away, outsider, 9, 0)],
            ScoringRules.DefaultLeague);

        AssertNumbers(statistics[0], home, played: 1, won: 1, drawn: 0, lost: 0, goalsFor: 2, goalsAgainst: 1, points: 3, cleanSheets: 0, scoreless: 0, W);
        AssertNumbers(statistics[1], away, played: 1, won: 0, drawn: 0, lost: 1, goalsFor: 1, goalsAgainst: 2, points: 0, cleanSheets: 0, scoreless: 0, L);
    }

    // --- Forma ---

    [Fact]
    public void Form_ShowsTheLastFiveMatches_OldestFirst_ByRoundNumber()
    {
        var first = NewTeam("A");
        var second = NewTeam("B");
        (int Round, int For, int Against)[] results = [(1, 1, 0), (2, 0, 1), (3, 2, 2), (4, 3, 0), (5, 2, 1), (6, 0, 4), (7, 1, 1)];

        // Mecze podane w pomieszanej kolejności, a daty rund ułożone odwrotnie niż numery: liczy się numer rundy
        int[] inputOrder = [4, 0, 6, 2, 5, 1, 3];
        var matches = inputOrder
            .Select(index => results[index])
            .Select(result =>
            {
                var match = Finished(result.Round, first, second, result.For, result.Against);
                match.ScheduledAt = new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero).AddDays(-result.Round);
                return match;
            })
            .ToList();

        var statistics = TeamStatisticsCalculator.Calculate([first, second], matches, ScoringRules.DefaultLeague);

        Assert.Equal(TeamStatisticsCalculator.FormLength, statistics[0].Form.Count);
        Assert.Equal([D, W, W, L, D], statistics.Single(s => s.TeamId == first.Id).Form);
        Assert.Equal([D, L, L, W, D], statistics.Single(s => s.TeamId == second.Id).Form);
        Assert.All(statistics, s => Assert.Equal(7, s.Played));
    }

    [Fact]
    public void GoallessDraw_IsACleanSheetAndAScorelessMatchForBothTeams()
    {
        var first = NewTeam("A");
        var second = NewTeam("B");

        var statistics = TeamStatisticsCalculator.Calculate([first, second], [Finished(1, first, second, 0, 0)], ScoringRules.DefaultLeague);

        Assert.All(statistics, s => Assert.Equal((1, 1), (s.CleanSheets, s.ScorelessMatches)));
    }

    // --- Punkty i kolejność ---

    [Fact]
    public void Points_FollowTheScoringRulesOfTheTournament()
    {
        var winner = NewTeam("A");
        var loser = NewTeam("B");

        var statistics = TeamStatisticsCalculator.Calculate(
            [winner, loser],
            [Finished(1, winner, loser, 1, 0), Finished(2, loser, winner, 2, 2)],
            new ScoringRules(5, 2, 1));

        Assert.Equal([7, 3], statistics.Select(s => s.Points));
    }

    [Fact]
    public void GroupAndKnockoutMatches_BothCount_UnlikeInTheGroupTable()
    {
        var first = NewTeam("A");
        var second = NewTeam("B");
        var group = Finished(1, first, second, 1, 0);
        group.IsGroupStage = true;
        var knockout = Finished(2, second, first, 5, 0);

        var statistics = TeamStatisticsCalculator.Calculate([first, second], [group, knockout], ScoringRules.DefaultLeague);

        Assert.All(statistics, s => Assert.Equal(2, s.Played));
        Assert.Equal([second.Id, first.Id], statistics.Select(s => s.TeamId));
        Assert.Equal([W, L], statistics.Single(s => s.TeamId == first.Id).Form);
    }

    [Fact]
    public void FullTie_KeepsTheInputOrder_LikeTheTable()
    {
        var first = NewTeam("Z");
        var second = NewTeam("A");

        var statistics = TeamStatisticsCalculator.Calculate([first, second], [], ScoringRules.DefaultLeague);

        Assert.Equal([first.Id, second.Id], statistics.Select(s => s.TeamId));
    }

    [Fact]
    public void CorrectedResult_ChangesTheStatistics()
    {
        var first = NewTeam("A");
        var second = NewTeam("B");
        var match = Finished(1, first, second, 3, 0);
        var before = TeamStatisticsCalculator.Calculate([first, second], [match], ScoringRules.DefaultLeague);

        match.SetResult(0, 2);
        var after = TeamStatisticsCalculator.Calculate([first, second], [match], ScoringRules.DefaultLeague);

        Assert.Equal(first.Id, before[0].TeamId);
        Assert.Equal(second.Id, after[0].TeamId);
        AssertNumbers(after[1], first, played: 1, won: 0, drawn: 0, lost: 1, goalsFor: 0, goalsAgainst: 2, points: 0, cleanSheets: 0, scoreless: 1, L);
    }

    // --- Całe ligi ---

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(8)]
    [InlineData(16)]
    public void FullLeague_AgreesWithTheTable_AndTotalsAreConsistent(int teamCount)
    {
        var teams = Enumerable.Range(1, teamCount).Select(number => NewTeam($"Drużyna {number:00}")).ToList();
        var byId = teams.ToDictionary(t => t.Id);
        var matches = RoundRobinScheduler.Generate(teams.Select(t => t.Id).ToList())
            .SelectMany(round => round.Pairings.Select((pairing, position) =>
            {
                var home = teams.IndexOf(byId[pairing.HomeTeamId]);
                var away = teams.IndexOf(byId[pairing.AwayTeamId]);
                var match = new Match(TournamentId, round.Number, position + 1, pairing.HomeTeamId, pairing.AwayTeamId);
                match.SetResult(((home * 3) + away) % 4, (home + (away * 2)) % 3);
                return match;
            }))
            .ToList();

        var statistics = TeamStatisticsCalculator.Calculate(teams, matches, ScoringRules.DefaultLeague);
        var table = StandingsCalculator.Calculate(teams.Select(t => t.Id).ToList(), matches, ScoringRules.DefaultLeague);

        Assert.Equal(
            table.Select(r => (r.TeamId, r.Played, r.Won, r.Drawn, r.Lost, r.GoalsFor, r.GoalsAgainst, r.GoalDifference, r.Points)),
            statistics.Select(s => (s.TeamId, s.Played, s.Won, s.Drawn, s.Lost, s.GoalsFor, s.GoalsAgainst, s.GoalDifference, s.Points)));
        Assert.Equal(statistics.Sum(s => s.GoalsFor), statistics.Sum(s => s.GoalsAgainst));
        Assert.Equal(statistics.Sum(s => s.Won), statistics.Sum(s => s.Lost));
        Assert.Equal(2 * matches.Count, statistics.Sum(s => s.Played));

        foreach (var team in statistics)
        {
            // Liczone niezależnie od kalkulatora: bramki drużyny i przeciwnika w jej meczach według rund
            var scores = matches
                .Where(m => m.HomeTeamId == team.TeamId || m.AwayTeamId == team.TeamId)
                .OrderBy(m => m.Round)
                .Select(m => m.HomeTeamId == team.TeamId ? (For: m.HomeScore!.Value, Against: m.AwayScore!.Value) : (For: m.AwayScore!.Value, Against: m.HomeScore!.Value))
                .ToList();

            Assert.Equal(scores.Count(s => s.Against == 0), team.CleanSheets);
            Assert.Equal(scores.Count(s => s.For == 0), team.ScorelessMatches);
            Assert.Equal(scores.TakeLast(5).Select(s => s.For > s.Against ? W : s.For == s.Against ? D : L), team.Form);
        }
    }

    // --- Argumenty ---

    [Fact]
    public void InvalidArguments_Throw()
    {
        var team = NewTeam("A");

        Assert.Throws<ArgumentNullException>(() => TeamStatisticsCalculator.Calculate(null!, [], ScoringRules.DefaultLeague));
        Assert.Throws<ArgumentNullException>(() => TeamStatisticsCalculator.Calculate([team], null!, ScoringRules.DefaultLeague));
        Assert.Throws<ArgumentNullException>(() => TeamStatisticsCalculator.Calculate([team], [], null!));
        Assert.Throws<ArgumentException>(() => TeamStatisticsCalculator.Calculate([team, team], [], ScoringRules.DefaultLeague));
    }

    // --- Pomocnicze ---

    private static Team NewTeam(string name) => new(name, TournamentId);

    private static Match Scheduled(int round, Team home, Team away) => new(TournamentId, round, 1, home.Id, away.Id);

    private static Match Finished(int round, Team home, Team away, int homeScore, int awayScore)
    {
        var match = Scheduled(round, home, away);
        match.SetResult(homeScore, awayScore);
        return match;
    }

    private static void AssertNumbers(
        TeamStatistics statistics,
        Team team,
        int played,
        int won,
        int drawn,
        int lost,
        int goalsFor,
        int goalsAgainst,
        int points,
        int cleanSheets,
        int scoreless,
        params MatchOutcome[] form)
    {
        Assert.Equal((team.Id, team.Name), (statistics.TeamId, statistics.TeamName));
        Assert.Equal(
            (played, won, drawn, lost, goalsFor, goalsAgainst, points, cleanSheets, scoreless),
            (statistics.Played, statistics.Won, statistics.Drawn, statistics.Lost, statistics.GoalsFor, statistics.GoalsAgainst, statistics.Points, statistics.CleanSheets, statistics.ScorelessMatches));
        Assert.Equal(form, statistics.Form);
    }
}
