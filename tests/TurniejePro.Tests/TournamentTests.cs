using TurniejePro.Domain;
using TurniejePro.Domain.Enums;
using TurniejePro.Domain.Exceptions;
using Xunit;

namespace TurniejePro.Tests;

public class TournamentTests
{
    [Fact]
    public void TournamentShouldInitializeWithCorrectNameAndStatus()
    {
        var tournamentName = "Mistrzostwa Polski w eSporcie";

        var tournament = new Tournament(tournamentName);

        Assert.Equal(tournamentName, tournament.Name);
        Assert.False(tournament.IsStarted);
        Assert.Equal("Ogólna", tournament.Discipline);
        Assert.Equal(TournamentFormat.Cup, tournament.Format);
        Assert.Equal(16, tournament.MaxTeams);
        Assert.NotEqual(Guid.Empty, tournament.Id);
    }

    [Fact]
    public void FullConstructor_ValidArguments_ShouldSetAllProperties()
    {
        var organizerId = Guid.NewGuid();
        var startsAt = DateTimeOffset.UtcNow.AddDays(7);

        var tournament = new Tournament(
            "Liga Szkolna",
            "Piłka Nożna",
            TournamentFormat.League,
            startsAt,
            8,
            organizerId);

        Assert.Equal("Liga Szkolna", tournament.Name);
        Assert.Equal("Piłka Nożna", tournament.Discipline);
        Assert.Equal(TournamentFormat.League, tournament.Format);
        Assert.Equal(startsAt, tournament.StartsAt);
        Assert.Equal(8, tournament.MaxTeams);
        Assert.Equal(organizerId, tournament.OrganizerId);
        Assert.False(tournament.IsStarted);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void FullConstructor_InvalidName_ShouldThrowArgumentException(string? invalidName)
    {
        Assert.Throws<ArgumentException>(() => new Tournament(
            invalidName!,
            "Szachy",
            TournamentFormat.Cup,
            DateTimeOffset.UtcNow,
            8));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(-5)]
    public void FullConstructor_MaxTeamsLessThanTwo_ShouldThrowArgumentOutOfRangeException(int invalidMaxTeams)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Tournament(
            "Turniej",
            "Szachy",
            TournamentFormat.Cup,
            DateTimeOffset.UtcNow,
            invalidMaxTeams));
    }

    [Fact]
    public void Start_WhenNotStarted_ShouldSetIsStartedToTrue()
    {
        var tournament = new Tournament("Turniej CS");

        tournament.Start();

        Assert.True(tournament.IsStarted);
    }

    [Fact]
    public void Start_WhenAlreadyStarted_ShouldThrowBusinessRuleException()
    {
        var tournament = new Tournament("Turniej CS");
        tournament.Start();

        var ex = Assert.Throws<BusinessRuleException>(() => tournament.Start());
        Assert.Equal("Turniej został już rozpoczęty.", ex.Message);
    }

    [Fact]
    public void CanRegisterTeam_WhenNotStartedAndBelowLimit_ShouldReturnTrue()
    {
        var tournament = new Tournament("Turniej CS");

        Assert.True(tournament.CanRegisterTeam());
    }

    [Fact]
    public void CanRegisterTeam_WhenStarted_ShouldReturnFalse()
    {
        var tournament = new Tournament("Turniej CS");
        tournament.Start();

        Assert.False(tournament.CanRegisterTeam());
    }

    [Fact]
    public void CanRegisterTeam_WhenMaxTeamsReached_ShouldReturnFalse()
    {
        var tournament = new Tournament("Turniej 2 Drużyn", "FIFA", TournamentFormat.Cup, DateTimeOffset.UtcNow, 2);
        tournament.Teams.Add(new Team("Team A", tournament.Id));
        tournament.Teams.Add(new Team("Team B", tournament.Id));

        Assert.False(tournament.CanRegisterTeam());
    }

    [Fact]
    public void UpdateDetails_ValidArguments_ShouldUpdateProperties()
    {
        var tournament = new Tournament("Stara Nazwa", "FIFA", TournamentFormat.Cup, DateTimeOffset.UtcNow, 8);
        var newStartsAt = DateTimeOffset.UtcNow.AddDays(10);

        tournament.UpdateDetails("Nowa Nazwa", "Koszykówka", TournamentFormat.League, newStartsAt, 16);

        Assert.Equal("Nowa Nazwa", tournament.Name);
        Assert.Equal("Koszykówka", tournament.Discipline);
        Assert.Equal(TournamentFormat.League, tournament.Format);
        Assert.Equal(newStartsAt, tournament.StartsAt);
        Assert.Equal(16, tournament.MaxTeams);
    }

    [Fact]
    public void UpdateDetails_WhenStarted_FormatChange_ShouldThrowBusinessRuleException()
    {
        var tournament = new Tournament("Turniej", "FIFA", TournamentFormat.Cup, DateTimeOffset.UtcNow, 8);
        tournament.Start();

        // Po starcie wolno zmienić tylko nazwę (KAN-290), więc zmiana formatu jest odrzucana
        Assert.Throws<BusinessRuleException>(() =>
            tournament.UpdateDetails("Turniej", "FIFA", TournamentFormat.League, DateTimeOffset.UtcNow, 8));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void UpdateDetails_InvalidName_ShouldThrowArgumentException(string? invalidName)
    {
        var tournament = new Tournament("Turniej", "FIFA", TournamentFormat.Cup, DateTimeOffset.UtcNow, 8);

        Assert.Throws<ArgumentException>(() =>
            tournament.UpdateDetails(invalidName!, "FIFA", TournamentFormat.Cup, DateTimeOffset.UtcNow, 8));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void UpdateDetails_InvalidDiscipline_ShouldThrowArgumentException(string? invalidDiscipline)
    {
        var tournament = new Tournament("Turniej", "FIFA", TournamentFormat.Cup, DateTimeOffset.UtcNow, 8);

        Assert.Throws<ArgumentException>(() =>
            tournament.UpdateDetails("Turniej", invalidDiscipline!, TournamentFormat.Cup, DateTimeOffset.UtcNow, 8));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(-10)]
    public void UpdateDetails_MaxTeamsLessThanTwo_ShouldThrowArgumentOutOfRangeException(int invalidMaxTeams)
    {
        var tournament = new Tournament("Turniej", "FIFA", TournamentFormat.Cup, DateTimeOffset.UtcNow, 8);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            tournament.UpdateDetails("Turniej", "FIFA", TournamentFormat.Cup, DateTimeOffset.UtcNow, invalidMaxTeams));
    }

    [Fact]
    public void UpdateDetails_MaxTeamsLessThanRegisteredTeams_ShouldThrowBusinessRuleException()
    {
        var tournament = new Tournament("Turniej", "FIFA", TournamentFormat.Cup, DateTimeOffset.UtcNow, 8);
        tournament.Teams.Add(new Team("Drużyna 1", tournament.Id));
        tournament.Teams.Add(new Team("Drużyna 2", tournament.Id));
        tournament.Teams.Add(new Team("Drużyna 3", tournament.Id));

        Assert.Throws<BusinessRuleException>(() =>
            tournament.UpdateDetails("Turniej", "FIFA", TournamentFormat.Cup, DateTimeOffset.UtcNow, 2));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void FullConstructor_BlankDiscipline_ShouldFallBackToDefaultDiscipline(string? blankDiscipline)
    {
        var tournament = new Tournament("Turniej", blankDiscipline!, TournamentFormat.Cup, DateTimeOffset.UtcNow, 8);

        Assert.Equal("Ogólna", tournament.Discipline);
    }

    [Fact]
    public void FullConstructor_MaxTeamsEqualToTwo_ShouldCreateTournament()
    {
        var tournament = new Tournament("Turniej", "Szachy", TournamentFormat.Cup, DateTimeOffset.UtcNow, 2);

        Assert.Equal(2, tournament.MaxTeams);
    }

    [Fact]
    public void UpdateDetails_MaxTeamsEqualToRegisteredTeams_ShouldUpdateMaxTeams()
    {
        var tournament = new Tournament("Turniej", "FIFA", TournamentFormat.Cup, DateTimeOffset.UtcNow, 8);
        tournament.Teams.Add(new Team("Drużyna 1", tournament.Id));
        tournament.Teams.Add(new Team("Drużyna 2", tournament.Id));

        tournament.UpdateDetails("Turniej", "FIFA", TournamentFormat.Cup, DateTimeOffset.UtcNow, 2);

        Assert.Equal(2, tournament.MaxTeams);
    }

    [Fact]
    public void ScoringRules_DefaultForFormat_SetsExpectedValues()
    {
        var leagueTournament = new Tournament("Liga", "Piłka nożna", TournamentFormat.League, DateTimeOffset.UtcNow, 8);
        var cupTournament = new Tournament("Puchar", "Piłka nożna", TournamentFormat.Cup, DateTimeOffset.UtcNow, 8);

        Assert.Equal(new ScoringRules(3, 1, 0, true), leagueTournament.ScoringRules);
        Assert.Equal(new ScoringRules(3, 1, 0, false), cupTournament.ScoringRules);
        Assert.Equal(new ScoringRules(3, 1, 0, true), ScoringRules.Default);
        Assert.Equal(new ScoringRules(3, 1, 0, true), ScoringRules.DefaultLeague);
        Assert.Equal(new ScoringRules(3, 1, 0, false), ScoringRules.DefaultCup);
    }

    [Fact]
    public void FullConstructor_WithCustomScoringRules_SetsScoringRules()
    {
        var customRules = new ScoringRules(2, 0, 1, false);

        var tournament = new Tournament(
            "Koszykówka Liga",
            "Koszykówka",
            TournamentFormat.League,
            DateTimeOffset.UtcNow,
            8,
            null,
            customRules);

        Assert.Equal(customRules, tournament.ScoringRules);
    }

    [Theory]
    [InlineData(-1, 1, 0)]
    [InlineData(3, -1, 0)]
    [InlineData(3, 1, -1)]
    public void ScoringRules_NegativePoints_ThrowsArgumentOutOfRangeException(int win, int draw, int loss)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ScoringRules(win, draw, loss));
    }

    [Fact]
    public void UpdateScoringRules_WhenNotStarted_UpdatesScoringRules()
    {
        var tournament = new Tournament("Liga", "Siatkówka", TournamentFormat.League, DateTimeOffset.UtcNow, 8);
        var newRules = new ScoringRules(2, 0, 1, false);

        tournament.UpdateScoringRules(newRules);

        Assert.Equal(newRules, tournament.ScoringRules);
    }

    [Fact]
    public void UpdateScoringRules_WhenStarted_ThrowsBusinessRuleException()
    {
        var tournament = new Tournament("Liga", "Siatkówka", TournamentFormat.League, DateTimeOffset.UtcNow, 8);
        tournament.Start();

        Assert.Throws<BusinessRuleException>(() => tournament.UpdateScoringRules(new ScoringRules(2, 0, 1, false)));
    }

    [Fact]
    public void UpdateScoringRules_Null_ThrowsArgumentNullException()
    {
        var tournament = new Tournament("Liga");

        Assert.Throws<ArgumentNullException>(() => tournament.UpdateScoringRules(null!));
    }

    [Fact]
    public void UpdateDetails_WithCustomScoringRules_UpdatesScoringRules()
    {
        var tournament = new Tournament("Turniej", "FIFA", TournamentFormat.Cup, DateTimeOffset.UtcNow, 8);
        var customRules = new ScoringRules(5, 2, 1, true);

        tournament.UpdateDetails("Turniej", "FIFA", TournamentFormat.League, DateTimeOffset.UtcNow, 8, customRules);

        Assert.Equal(customRules, tournament.ScoringRules);
    }

    [Fact]
    public void Tournament_DefaultEntryFee_IsZeroPln()
    {
        var tournament = new Tournament("Darmowy Turniej");

        Assert.Equal(0m, tournament.EntryFee);
        Assert.Equal("PLN", tournament.EntryFeeCurrency);
        Assert.False(tournament.HasEntryFee);
    }

    [Fact]
    public void FullConstructor_WithValidEntryFee_SetsAmountAndNormalizedCurrency()
    {
        var tournament = new Tournament(
            "Płatny Turniej",
            "Piłka nożna",
            TournamentFormat.League,
            DateTimeOffset.UtcNow.AddDays(5),
            8,
            entryFee: 99.50m,
            entryFeeCurrency: " pln ");

        Assert.Equal(99.50m, tournament.EntryFee);
        Assert.Equal("PLN", tournament.EntryFeeCurrency);
        Assert.True(tournament.HasEntryFee);
    }

    [Theory]
    [InlineData(-0.01)]
    [InlineData(-50)]
    public void FullConstructor_NegativeEntryFee_ThrowsArgumentOutOfRangeException(decimal invalidFee)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Tournament(
            "Turniej",
            "Szachy",
            TournamentFormat.Cup,
            DateTimeOffset.UtcNow.AddDays(5),
            8,
            entryFee: invalidFee));
    }

    [Fact]
    public void FullConstructor_EntryFeeWithMoreThanTwoDecimalPlaces_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() => new Tournament(
            "Turniej",
            "Szachy",
            TournamentFormat.Cup,
            DateTimeOffset.UtcNow.AddDays(5),
            8,
            entryFee: 10.125m));
    }

    [Theory]
    [InlineData("EUR")]
    [InlineData("USD")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void FullConstructor_UnsupportedCurrency_ThrowsArgumentException(string? invalidCurrency)
    {
        Assert.Throws<ArgumentException>(() => new Tournament(
            "Turniej",
            "Szachy",
            TournamentFormat.Cup,
            DateTimeOffset.UtcNow.AddDays(5),
            8,
            entryFee: 50m,
            entryFeeCurrency: invalidCurrency!));
    }

    [Fact]
    public void UpdateEntryFee_InDraft_UpdatesEntryFee()
    {
        var tournament = new Tournament("Turniej", "Szachy", TournamentFormat.Cup, DateTimeOffset.UtcNow.AddDays(5), 8);

        tournament.UpdateEntryFee(75.25m, "pln");

        Assert.Equal(75.25m, tournament.EntryFee);
        Assert.Equal("PLN", tournament.EntryFeeCurrency);
        Assert.True(tournament.HasEntryFee);
    }

    [Fact]
    public void UpdateEntryFee_InRegistrationOpen_ThrowsBusinessRuleException()
    {
        var tournament = new Tournament("Turniej", "Szachy", TournamentFormat.Cup, DateTimeOffset.UtcNow.AddDays(5), 8);
        tournament.OpenRegistration();

        Assert.Throws<BusinessRuleException>(() => tournament.UpdateEntryFee(50m));
    }

    [Fact]
    public void UpdateEntryFee_InRegistrationOpenWithSameValue_DoesNotThrow()
    {
        var tournament = new Tournament("Turniej", "Szachy", TournamentFormat.Cup, DateTimeOffset.UtcNow.AddDays(5), 8, entryFee: 50m);
        tournament.OpenRegistration();

        tournament.UpdateEntryFee(50m, "pln");

        Assert.Equal(50m, tournament.EntryFee);
    }

    [Fact]
    public void UpdateEntryFee_InRegistrationOpenAsAdmin_UpdatesEntryFee()
    {
        var tournament = new Tournament("Turniej", "Szachy", TournamentFormat.Cup, DateTimeOffset.UtcNow.AddDays(5), 8, entryFee: 50m);
        tournament.OpenRegistration();

        tournament.UpdateEntryFee(80m, asAdmin: true);

        Assert.Equal(80m, tournament.EntryFee);
    }

    [Fact]
    public void UpdateDetails_WithEntryFeeInDraft_UpdatesEntryFee()
    {
        var startsAt = DateTimeOffset.UtcNow.AddDays(5);
        var tournament = new Tournament("Turniej", "Szachy", TournamentFormat.Cup, startsAt, 8);

        tournament.UpdateDetails("Turniej", "Szachy", TournamentFormat.Cup, startsAt, 8, entryFee: 120m);

        Assert.Equal(120m, tournament.EntryFee);
    }

    [Fact]
    public void UpdateDetails_WithChangedEntryFeeInRegistrationOpen_ThrowsBusinessRuleException()
    {
        var startsAt = DateTimeOffset.UtcNow.AddDays(5);
        var tournament = new Tournament("Turniej", "Szachy", TournamentFormat.Cup, startsAt, 8, entryFee: 20m);
        tournament.OpenRegistration();

        Assert.Throws<BusinessRuleException>(() =>
            tournament.UpdateDetails("Turniej", "Szachy", TournamentFormat.Cup, startsAt, 8, entryFee: 40m));
    }
}
