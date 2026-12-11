using System.Globalization;

namespace TurniejePro.Blazor.Services;

/// <summary>
/// Punkty w tabeli i punktacji: całkowite bez części dziesiętnej (3), ułamkowe z polskim przecinkiem (2,5).
/// </summary>
public static class PointsFormatter
{
    private static readonly CultureInfo Polish = CultureInfo.GetCultureInfo("pl-PL");

    public static string Format(decimal points) => points.ToString("0.##", Polish);
}
