using TurniejePro.Domain.Enums;

namespace TurniejePro.Domain;

/// <summary>
/// Punktacja turnieju. Punkty mogą być ułamkowe (najwyżej dwie cyfry po przecinku), np. w szachach
/// wygrana 1, remis 0,5, porażka 0.
/// </summary>
public sealed record ScoringRules
{
    /// <summary>Najwięcej punktów za jeden wynik meczu.</summary>
    public const decimal MaxPoints = 99m;

    public static ScoringRules Default => new(3, 1, 0, true);
    public static ScoringRules DefaultLeague => new(3, 1, 0, true);
    public static ScoringRules DefaultCup => new(3, 1, 0, false);

    public decimal PointsForWin { get; }
    public decimal PointsForDraw { get; }
    public decimal PointsForLoss { get; }
    public bool AllowDraws { get; }

    public ScoringRules(decimal pointsForWin, decimal pointsForDraw, decimal pointsForLoss, bool allowDraws = true)
    {
        PointsForWin = Validate(pointsForWin, nameof(pointsForWin), "Punkty za wygraną");
        PointsForDraw = Validate(pointsForDraw, nameof(pointsForDraw), "Punkty za remis");
        PointsForLoss = Validate(pointsForLoss, nameof(pointsForLoss), "Punkty za porażkę");
        AllowDraws = allowDraws;
    }

    public static ScoringRules DefaultFor(TournamentFormat format) =>
        new(3, 1, 0, format != TournamentFormat.Cup);

    private static decimal Validate(decimal points, string parameterName, string label)
    {
        if (points < 0m)
        {
            throw new ArgumentOutOfRangeException(parameterName, $"{label} nie mogą być ujemne.");
        }

        if (points > MaxPoints)
        {
            throw new ArgumentOutOfRangeException(parameterName, $"{label} nie mogą przekraczać {MaxPoints}.");
        }

        if (decimal.Round(points, 2) != points)
        {
            throw new ArgumentException($"{label} mogą mieć najwyżej dwie cyfry po przecinku.", parameterName);
        }

        return points;
    }
}
