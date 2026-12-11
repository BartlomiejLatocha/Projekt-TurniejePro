using System.Text.Json.Serialization;

namespace TurniejePro.Contracts.Statistics;

/// <summary>
/// Wynik meczu z punktu widzenia drużyny w formie (<see cref="TeamStatisticsResponse.Form"/>).
/// Wartości muszą odpowiadać TurniejePro.Domain.Statistics.MatchOutcome.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum MatchOutcome
{
    Win = 1,
    Draw = 2,
    Loss = 3
}

/// <summary>
/// Statystyki drużyny w turnieju (<c>GET /api/v1/tournaments/{id}/statistics</c>, KAN-329). Definicje metryk:
/// docs/statistics.md. Wartości nie są zaokrąglone; zaokrąglenie należy do widoku.
/// </summary>
/// <param name="TeamId">Drużyna.</param>
/// <param name="TeamName">Nazwa drużyny.</param>
/// <param name="Played">Rozegrane mecze.</param>
/// <param name="Won">Wygrane.</param>
/// <param name="Drawn">Remisy.</param>
/// <param name="Lost">Porażki.</param>
/// <param name="GoalsFor">Zdobyte bramki (punkty).</param>
/// <param name="GoalsAgainst">Stracone bramki (punkty).</param>
/// <param name="GoalDifference">Bilans: zdobyte minus stracone.</param>
/// <param name="Points">Punkty według zasad punktacji turnieju.</param>
/// <param name="WinPercentage">Procent wygranych (0–100); null bez rozegranych meczów.</param>
/// <param name="AverageGoalsFor">Średnio zdobyte na mecz; null bez rozegranych meczów.</param>
/// <param name="AverageGoalsAgainst">Średnio stracone na mecz; null bez rozegranych meczów.</param>
/// <param name="CleanSheets">Mecze, w których przeciwnik nie zdobył nic.</param>
/// <param name="ScorelessMatches">Mecze, w których drużyna nie zdobyła nic.</param>
/// <param name="Form">Wyniki ostatnich meczów, od najstarszego do najnowszego.</param>
public sealed record TeamStatisticsResponse(
    Guid TeamId,
    string TeamName,
    int Played,
    int Won,
    int Drawn,
    int Lost,
    int GoalsFor,
    int GoalsAgainst,
    int GoalDifference,
    decimal Points,
    double? WinPercentage,
    double? AverageGoalsFor,
    double? AverageGoalsAgainst,
    int CleanSheets,
    int ScorelessMatches,
    IReadOnlyList<MatchOutcome> Form);
