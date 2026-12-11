using System.ComponentModel.DataAnnotations;
using TurniejePro.Contracts.Validation;

namespace TurniejePro.Contracts.Tournaments;

/// <summary>
/// Dane potrzebne do utworzenia turnieju.
/// </summary>
/// <param name="Name">Nazwa turnieju (3-100 znaków).</param>
/// <param name="Discipline">Dyscyplina sportowa (maks. 50 znaków).</param>
/// <param name="Format">System rozgrywek (jedna z wartości <see cref="TournamentFormat"/>).</param>
/// <param name="StartsAt">Termin rozpoczęcia (UTC, w przyszłości).</param>
/// <param name="MaxTeams">Limit drużyn (2-128).</param>
/// <param name="ScoringRules">Punktacja. Gdy brak, używana jest domyślna dla formatu.</param>
/// <param name="Description">Opis turnieju (zwykły tekst, maks. 2000 znaków); pusty albo brak oznacza turniej bez opisu.</param>
public sealed record CreateTournamentRequest(
    [Required, StringLength(100, MinimumLength = 3)] string Name,
    [Required, StringLength(50)] string Discipline,
    [EnumDataType(typeof(TournamentFormat))] TournamentFormat Format,
    [FutureDate] DateTimeOffset StartsAt,
    [Range(2, 128)] int MaxTeams,
    ScoringRulesRequest? ScoringRules = null,
    [Range(1, 50)] int MinPlayersPerTeam = 1,
    [Range(1, 50)] int MaxPlayersPerTeam = 30,
    [Range(0, 100000)] decimal EntryFee = 0m,
    string EntryFeeCurrency = "PLN",
    [StringLength(2000, ErrorMessage = "Opis turnieju może mieć najwyżej 2000 znaków.")] string? Description = null);
