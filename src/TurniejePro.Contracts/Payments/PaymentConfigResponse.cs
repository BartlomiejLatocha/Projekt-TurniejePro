namespace TurniejePro.Contracts.Payments;

/// <summary>
/// Konfiguracja płatności dla przeglądarki (<c>GET /api/v1/payments/config</c>). Nie zawiera sekretu.
/// </summary>
/// <param name="Mode"><c>Fake</c> (atrapa: UI pokazuje przycisk symulujący płatność) albo <c>Sandbox</c>
/// (UI ładuje PayPal JS SDK z <paramref name="ClientId"/>).</param>
/// <param name="ClientId">Publiczny identyfikator aplikacji PayPal; null w trybie <c>Fake</c>.</param>
/// <param name="Currency">Waluta płatności, np. PLN.</param>
public sealed record PaymentConfigResponse(string Mode, string? ClientId, string Currency);
