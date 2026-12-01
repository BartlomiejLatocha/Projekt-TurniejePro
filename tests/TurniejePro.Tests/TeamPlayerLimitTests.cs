using TurniejePro.Domain;
using TurniejePro.Domain.Enums;
using TurniejePro.Domain.Exceptions;
using Xunit;

namespace TurniejePro.Tests;

public class TeamPlayerLimitTests
{
    private static Team CreateTeam() => new("Test", Guid.NewGuid());

    private static List<(string FullName, int? JerseyNumber)> Roster(int count) =>
        Enumerable.Range(1, count).Select(i => ($"Zawodnik {i}", (int?)null)).ToList();

    private static Tournament CreateTournament(int min = 3, int max = 5) =>
        new("Test turniej", "football", TournamentFormat.Cup, DateTimeOffset.UtcNow.AddDays(7), 8,
            minPlayersPerTeam: min, maxPlayersPerTeam: max);

    [Fact]
    public void ValidatePlayerCount_BelowMinimum_Throws()
    {
        Assert.Throws<BusinessRuleException>(() => Team.ValidatePlayerCount(2, 3, 5));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void ValidatePlayerCount_WithinLimits_DoesNotThrow(int count)
    {
        Team.ValidatePlayerCount(count, 3, 5);
    }

    [Fact]
    public void ValidatePlayerCount_AboveMaximum_Throws()
    {
        Assert.Throws<BusinessRuleException>(() => Team.ValidatePlayerCount(6, 3, 5));
    }

    [Fact]
    public void ReplacePlayers_ReplacesWholeRoster()
    {
        var team = CreateTeam();
        team.ReplacePlayers(Roster(4), 3, 5);

        team.ReplacePlayers(Roster(3), 3, 5);

        Assert.Equal(3, team.Players.Count);
    }

    [Fact]
    public void ReplacePlayers_OutsideLimits_LeavesRosterUnchanged()
    {
        var team = CreateTeam();
        team.ReplacePlayers(Roster(4), 3, 5);

        Assert.Throws<BusinessRuleException>(() => team.ReplacePlayers(Roster(6), 3, 5));

        Assert.Equal(4, team.Players.Count);
    }

    [Fact]
    public void ReplacePlayers_DuplicateJerseyNumber_Throws()
    {
        var team = CreateTeam();

        Assert.Throws<BusinessRuleException>(() => team.ReplacePlayers(
        [
            ("Jan Kowalski", 7),
            ("Adam Nowak", 7)
        ], 1, 30));
    }

    [Fact]
    public void Tournament_DefaultsToOneToThirtyPlayers()
    {
        var tournament = new Tournament("Domyslny", "football", TournamentFormat.Cup, DateTimeOffset.UtcNow.AddDays(7), 8);

        Assert.Equal(1, tournament.MinPlayersPerTeam);
        Assert.Equal(30, tournament.MaxPlayersPerTeam);
    }

    [Fact]
    public void Tournament_StoresLimitsSetByOrganizer()
    {
        var tournament = CreateTournament(min: 4, max: 9);

        Assert.Equal(4, tournament.MinPlayersPerTeam);
        Assert.Equal(9, tournament.MaxPlayersPerTeam);
    }

    [Theory]
    [InlineData(0, 5)]
    [InlineData(3, 51)]
    [InlineData(6, 5)]
    public void ValidatePlayerLimits_InvalidRange_Throws(int min, int max)
    {
        Assert.ThrowsAny<ArgumentException>(() => Tournament.ValidatePlayerLimits(min, max));
    }

    [Fact]
    public void UpdateDetails_ChangesLimitsBeforeStart()
    {
        var tournament = CreateTournament(min: 3, max: 5);

        tournament.UpdateDetails(tournament.Name, tournament.Discipline, tournament.Format, tournament.StartsAt,
            tournament.MaxTeams, minPlayersPerTeam: 2, maxPlayersPerTeam: 7);

        Assert.Equal(2, tournament.MinPlayersPerTeam);
        Assert.Equal(7, tournament.MaxPlayersPerTeam);
    }

    [Fact]
    public void UpdateDetails_ChangesLimitsAfterStart_Throws()
    {
        var tournament = CreateTournament(min: 3, max: 5);
        tournament.Start();

        Assert.Throws<BusinessRuleException>(() => tournament.UpdateDetails(
            tournament.Name, tournament.Discipline, tournament.Format, tournament.StartsAt,
            tournament.MaxTeams, minPlayersPerTeam: 2, maxPlayersPerTeam: 7));
    }
}
