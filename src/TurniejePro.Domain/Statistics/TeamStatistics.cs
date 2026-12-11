namespace TurniejePro.Domain.Statistics;

/// <summary>
/// Statystyki jednej drużyny w turnieju. Definicje metryk: <c>docs/statistics.md</c> (KAN-327).
/// </summary>
/// <param name="TeamId">Drużyna.</param>
/// <param name="TeamName">Nazwa drużyny.</param>
/// <param name="Played">Rozegrane mecze.</param>
/// <param name="Won">Wygrane.</param>
/// <param name="Drawn">Remisy.</param>
/// <param name="Lost">Porażki.</param>
/// <param name="GoalsFor">Zdobyte bramki (punkty).</param>
/// <param name="GoalsAgainst">Stracone bramki (punkty).</param>
/// <param name="Points">Punkty według zasad punktacji turnieju, ze wszystkich policzonych meczów.</param>
/// <param name="CleanSheets">Mecze, w których przeciwnik nie zdobył nic.</param>
/// <param name="ScorelessMatches">Mecze, w których drużyna nie zdobyła nic.</param>
/// <param name="Form">Wyniki ostatnich meczów (najwyżej <see cref="TeamStatisticsCalculator.FormLength"/>), od najstarszego do najnowszego.</param>
public sealed record TeamStatistics(
    Guid TeamId,
    string TeamName,
    int Played,
    int Won,
    int Drawn,
    int Lost,
    int GoalsFor,
    int GoalsAgainst,
    decimal Points,
    int CleanSheets,
    int ScorelessMatches,
    IReadOnlyList<MatchOutcome> Form)
{
    /// <summary>Bilans: zdobyte minus stracone.</summary>
    public int GoalDifference => GoalsFor - GoalsAgainst;

    /// <summary>Procent wygranych (0–100, bez zaokrąglenia); null, gdy drużyna nie rozegrała meczu.</summary>
    public double? WinPercentage => PerMatch(100.0 * Won);

    /// <summary>Średnio zdobyte na mecz (bez zaokrąglenia); null, gdy drużyna nie rozegrała meczu.</summary>
    public double? AverageGoalsFor => PerMatch(GoalsFor);

    /// <summary>Średnio stracone na mecz (bez zaokrąglenia); null, gdy drużyna nie rozegrała meczu.</summary>
    public double? AverageGoalsAgainst => PerMatch(GoalsAgainst);

    private double? PerMatch(double total) => Played == 0 ? null : total / Played;
}
