using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace TurniejePro.Api.Payments;

/// <summary>
/// Tryb pracy z PayPalem. Trybu produkcyjnego celowo nie ma: projekt działa wyłącznie na sandboxie (docs/payments.md).
/// </summary>
public enum PayPalMode
{
    /// <summary>Atrapa w pamięci; żadne żądanie nie wychodzi do internetu. Domyślny tryb (praca lokalna, testy).</summary>
    Fake,

    /// <summary>Prawdziwe API PayPala w trybie testowym (sandbox), bez prawdziwych pieniędzy.</summary>
    Sandbox
}

/// <summary>
/// Sekcja <c>PayPal</c> w konfiguracji. <see cref="Secret"/> trzymamy wyłącznie w User Secrets, nigdy w repozytorium.
/// </summary>
public sealed class PayPalOptions
{
    public const string SectionName = "PayPal";

    /// <summary>Jedyny dopuszczalny host API PayPala: sandbox.</summary>
    public const string SandboxHost = "api-m.sandbox.paypal.com";

    public PayPalMode Mode { get; init; } = PayPalMode.Fake;

    public Uri BaseUrl { get; init; } = new($"https://{SandboxHost}");

    /// <summary>Identyfikator aplikacji z PayPal Developer (publiczny, trafia do przycisku w przeglądarce).</summary>
    public string? ClientId { get; init; }

    /// <summary>Sekret aplikacji z PayPal Developer (tylko serwer, tylko User Secrets).</summary>
    public string? Secret { get; init; }

    [Required, RegularExpression("^PLN$", ErrorMessage = "Obsługiwana jest tylko waluta PLN.")]
    public string Currency { get; init; } = "PLN";
}

/// <summary>
/// Sprawdza konfigurację przy starcie aplikacji. W trybie <see cref="PayPalMode.Sandbox"/> wymaga danych aplikacji
/// i <b>blokuje start</b>, jeśli adres API nie jest adresem sandboxa – pomyłkowe użycie produkcyjnego PayPala
/// (prawdziwych pieniędzy) jest niemożliwe.
/// </summary>
public sealed class PayPalOptionsValidator : IValidateOptions<PayPalOptions>
{
    public ValidateOptionsResult Validate(string? name, PayPalOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (options.Mode == PayPalMode.Fake)
        {
            return ValidateOptionsResult.Success;
        }

        var errors = new List<string>();

        if (options.BaseUrl.Scheme != Uri.UriSchemeHttps
            || !string.Equals(options.BaseUrl.Host, PayPalOptions.SandboxHost, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"PayPal:BaseUrl musi wskazywać sandbox (https://{PayPalOptions.SandboxHost}). Projekt nie obsługuje produkcyjnego PayPala.");
        }

        if (string.IsNullOrWhiteSpace(options.ClientId))
        {
            errors.Add("Brak PayPal:ClientId. Ustaw go w User Secrets (docs/payments.md, „Jak przygotować sandbox”).");
        }

        if (string.IsNullOrWhiteSpace(options.Secret))
        {
            errors.Add("Brak PayPal:Secret. Ustaw go w User Secrets (docs/payments.md, „Jak przygotować sandbox”).");
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
