using TurniejePro.Contracts.Tournaments;
using TurniejePro.Domain;
using TurniejePro.Domain.Standings;

namespace TurniejePro.Tests;

/// <summary>Punktacja ułamkowa (np. szachy: wygrana 1, remis 0,5, porażka 0): walidacja zasad i liczenie tabeli.</summary>
public class FractionalScoringTests
{
    private static readonly Guid TournamentId = Guid.NewGuid();
    private static readonly ScoringRules Chess = new(1, 0.5m, 0);

    [Theory]
    [InlineData("0.5")]
    [InlineData("0.25")]
    [InlineData("2.5")]
    [InlineData("99")]
    [InlineData("0")]
    public void ScoringRules_AcceptsUpToTwoDecimalPlaces(string value)
    {
        var points = decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture);

        var rules = new ScoringRules(points, points, points);

        Assert.Equal(points, rules.PointsForDraw);
    }

    [Theory]
    [InlineData("0.555")]
    [InlineData("1.001")]
    public void ScoringRules_MoreThanTwoDecimalPlaces_ThrowsArgumentException(string value)
    {
        var points = decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture);

        var error = Assert.Throws<ArgumentException>(() => new ScoringRules(1, points, 0));
        Assert.Contains("dwie cyfry po przecinku", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("-0.5")]
    [InlineData("99.5")]
    [InlineData("100")]
    public void ScoringRules_OutOfRange_ThrowsArgumentOutOfRangeException(string value)
    {
        var points = decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture);

        Assert.Throws<ArgumentOutOfRangeException>(() => new ScoringRules(points, 0, 0));
    }

    [Fact]
    public void ScoringRules_SameValueWithTrailingZero_IsEqual()
    {
        Assert.Equal(new ScoringRules(1, 0.5m, 0), new ScoringRules(1.00m, 0.50m, 0.0m));
    }

    [Fact]
    public void Calculate_ChessRules_DrawsGiveHalfPoints()
    {
        var (a, b, c) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var matches = new[]
        {
            Finished(a, b, 1, 1), // remis: po 0,5
            Finished(a, c, 1, 0), // wygrana a: 1
            Finished(b, c, 1, 1)  // remis: po 0,5
        };

        var rows = StandingsCalculator.Calculate([a, b, c], matches, Chess);

        Assert.Equal(1.5m, rows.Single(row => row.TeamId == a).Points);
        Assert.Equal(1m, rows.Single(row => row.TeamId == b).Points);
        Assert.Equal(0.5m, rows.Single(row => row.TeamId == c).Points);
        Assert.Equal([a, b, c], rows.Select(row => row.TeamId));
    }

    [Fact]
    public void Calculate_HalfPointDifference_DecidesOrder_BeforeGoalDifference()
    {
        var (a, b, c) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var matches = new[]
        {
            Finished(a, c, 1, 1), // a: 0,5
            Finished(b, c, 0, 0), // b: 0,5
            Finished(a, b, 0, 5)  // b wygrywa wysoko: b 1,5, a 0,5
        };

        var rows = StandingsCalculator.Calculate([a, b, c], matches, Chess);

        Assert.Equal(b, rows[0].TeamId);
        Assert.Equal(1.5m, rows[0].Points);
        // c ma 1 pkt z dwóch remisów, a tylko 0,5: różnica pół punktu wystarcza do wyższego miejsca
        Assert.Equal([b, c, a], rows.Select(row => row.TeamId));
        Assert.Equal([1.5m, 1m, 0.5m], rows.Select(row => row.Points));
    }

    [Fact]
    public void Calculate_HeadToHeadWithHalfPoints_BreaksTie()
    {
        // Dwie drużyny z równą liczbą punktów, bilansem i bramkami; mecz bezpośredni rozstrzyga wygrana (1 pkt > 0)
        var (a, b, c, d) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var matches = new[]
        {
            Finished(b, a, 1, 0), // b wygrywa bezpośrednio
            Finished(a, c, 1, 0),
            Finished(d, b, 1, 0)
        };

        var rows = StandingsCalculator.Calculate([a, b, c, d], matches, Chess);

        var aRow = rows.Single(row => row.TeamId == a);
        var bRow = rows.Single(row => row.TeamId == b);
        Assert.Equal(aRow.Points, bRow.Points);
        Assert.True(bRow.Place < aRow.Place);
    }

    [Fact]
    public void ChessDiscipline_DefaultsToOneHalfZero()
    {
        var chess = DisciplineCatalog.Find("chess")!;

        Assert.Equal((1m, 0.5m, 0m, true), (chess.PointsForWin, chess.PointsForDraw, chess.PointsForLoss, chess.AllowDraws));
    }

    private static Match Finished(Guid home, Guid away, int homeScore, int awayScore)
    {
        var match = new Match(TournamentId, 1, 1, home, away);
        match.SetResult(homeScore, awayScore);
        return match;
    }
}
