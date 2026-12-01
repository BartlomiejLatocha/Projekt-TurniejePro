using System.Globalization;

namespace TurniejePro.Blazor.Services;

/// <summary>
/// Format daty rundy w terminarzu i drabince. Brak daty oznacza, że termin nie jest jeszcze ustalony.
/// </summary>
public static class RoundDateFormatter
{
    public static string Label(DateTimeOffset? date) =>
        date is { } value ? value.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) : "termin do ustalenia";
}
