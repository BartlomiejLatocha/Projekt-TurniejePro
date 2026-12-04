namespace TurniejePro.Domain.Statistics;

/// <summary>Wynik meczu z punktu widzenia jednej drużyny.</summary>
public enum MatchOutcome
{
    /// <summary>Wygrana.</summary>
    Win = 1,

    /// <summary>Remis.</summary>
    Draw = 2,

    /// <summary>Porażka.</summary>
    Loss = 3
}
