using System.ComponentModel.DataAnnotations;

namespace TurniejePro.Contracts.Tournaments;

/// <summary>
/// Punktacja turnieju: punkty za wygraną, remis i porażkę oraz informacja, czy remisy są dozwolone.
/// </summary>
/// <param name="PointsForWin">Punkty za wygraną (0–99, najwyżej dwie cyfry po przecinku, np. 0.5).</param>
/// <param name="PointsForDraw">Punkty za remis (0–99, najwyżej dwie cyfry po przecinku, np. 0.5 w szachach).</param>
/// <param name="PointsForLoss">Punkty za porażkę (0–99, najwyżej dwie cyfry po przecinku).</param>
/// <param name="AllowDraws">Czy remisy są dozwolone.</param>
public sealed record ScoringRulesRequest(
    [Range(0, 99)] decimal PointsForWin,
    [Range(0, 99)] decimal PointsForDraw,
    [Range(0, 99)] decimal PointsForLoss,
    bool AllowDraws);
