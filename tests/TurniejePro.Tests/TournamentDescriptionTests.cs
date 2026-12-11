using TurniejePro.Domain;
using TurniejePro.Domain.Enums;
using TurniejePro.Domain.Exceptions;

namespace TurniejePro.Tests;

/// <summary>Opis turnieju w domenie: porządkowanie tekstu, limit długości, „bez zmian” i usuwanie.</summary>
public class TournamentDescriptionTests
{
    private static readonly DateTimeOffset InTwoWeeks = DateTimeOffset.UtcNow.AddDays(14);

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("  \r\n\t ", null)]
    [InlineData("  Opis  ", "Opis")]
    [InlineData("Linia 1\r\nLinia 2\rLinia 3", "Linia 1\nLinia 2\nLinia 3")]
    public void NormalizeDescription_TrimsAndUnifiesLineEndings(string? input, string? expected)
    {
        Assert.Equal(expected, Tournament.NormalizeDescription(input));
    }

    [Fact]
    public void NormalizeDescription_AcceptsMaxLength_RejectsLonger()
    {
        Assert.Equal(Tournament.DescriptionMaxLength, Tournament.NormalizeDescription(new string('a', Tournament.DescriptionMaxLength))!.Length);
        Assert.Throws<ArgumentException>(() => Tournament.NormalizeDescription(new string('a', Tournament.DescriptionMaxLength + 1)));
    }

    [Fact]
    public void LengthLimit_CountsTextAfterTrimming()
    {
        var padded = "  " + new string('a', Tournament.DescriptionMaxLength) + "\n";

        Assert.Equal(Tournament.DescriptionMaxLength, Tournament.NormalizeDescription(padded)!.Length);
    }

    [Fact]
    public void Constructor_SetsNormalizedDescription()
    {
        var tournament = new Tournament("Turniej", "football", TournamentFormat.League, InTwoWeeks, 8, description: " Opis\r\n");

        Assert.Equal("Opis", tournament.Description);
    }

    [Fact]
    public void UpdateDetails_NullDescription_KeepsCurrent_EmptyRemoves()
    {
        var tournament = new Tournament("Turniej", "football", TournamentFormat.League, InTwoWeeks, 8, description: "Opis");

        Update(tournament, null);
        Assert.Equal("Opis", tournament.Description);

        Update(tournament, "   ");
        Assert.Null(tournament.Description);
    }

    [Fact]
    public void UpdateDetails_SameDescriptionInFinishedTournament_IsNotAChange()
    {
        var tournament = Finished("Opis");

        // Formularz odsyła ten sam opis (inne końce linii, spacje) – to nie jest zmiana, więc nie ma błędu
        Update(tournament, "Opis\r\n");

        Assert.Equal("Opis", tournament.Description);
    }

    [Fact]
    public void UpdateDetails_NewDescriptionInFinishedTournament_BlockedForOrganizer_MessageNamesField()
    {
        var tournament = Finished("Opis");

        var error = Assert.Throws<BusinessRuleException>(() => Update(tournament, "Inny opis"));

        Assert.Equal("Opis", tournament.Description);
        Assert.NotEmpty(error.Message);
    }

    [Fact]
    public void UpdateDetails_InRegistration_BlockedFieldMessage_ListsDescriptionAsAllowed()
    {
        var tournament = new Tournament("Turniej", "football", TournamentFormat.League, InTwoWeeks, 8);
        tournament.OpenRegistration();

        var error = Assert.Throws<BusinessRuleException>(() => tournament.UpdateDetails(
            tournament.Name, "chess", tournament.Format, tournament.StartsAt, tournament.MaxTeams, description: "Opis"));

        Assert.Contains("opis", error.Message, StringComparison.Ordinal);
        Assert.Null(tournament.Description);
    }

    private static void Update(Tournament t, string? description) =>
        t.UpdateDetails(t.Name, t.Discipline, t.Format, t.StartsAt, t.MaxTeams, description: description);

    private static Tournament Finished(string description)
    {
        var tournament = new Tournament("Turniej", "football", TournamentFormat.League, InTwoWeeks, 8, description: description);
        var match = new Match(tournament.Id, 1, 1, Guid.NewGuid(), Guid.NewGuid());
        tournament.Matches.Add(match);
        tournament.Start();
        match.SetResult(1, 0);
        tournament.CompleteIfAllMatchesFinished([match]);
        Assert.Equal(TournamentStatus.Finished, tournament.Status);
        return tournament;
    }
}
