using System.Globalization;

namespace TurniejePro.Api.Payments;

/// <summary>
/// Kwoty PayPala są tekstem z kropką i dwoma miejscami po przecinku („50.00”), a my liczymy w groszach (5000).
/// </summary>
public static class PayPalMoney
{
    public static string Format(int amountInGrosze)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(amountInGrosze);
        return (amountInGrosze / 100m).ToString("0.00", CultureInfo.InvariantCulture);
    }

    public static int Parse(string? value)
    {
        if (!decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount))
        {
            throw new FormatException($"Niepoprawna kwota od PayPala: „{value}”.");
        }

        return (int)decimal.Round(amount * 100m, MidpointRounding.AwayFromZero);
    }
}
