namespace TurniejePro.Domain.Payments;

/// <summary>
/// Operacje u operatora płatności (PayPal Orders v2). Kwoty w groszach. Logika płatności zna tylko ten interfejs,
/// więc w testach i w trybie „Fake” podstawiamy atrapę, a z PayPalem rozmawia jedna klasa w API.
/// Błędy operatora (odmowa, niedostępność) zgłaszane są jako <see cref="Exceptions.PaymentProviderException"/>.
/// </summary>
public interface IPayPalClient
{
    /// <summary>
    /// Tworzy zamówienie (intent CAPTURE). Kwota pochodzi z serwera, nigdy z przeglądarki.
    /// <see cref="PayPalOrderRequest.PaymentId"/> trafia do nagłówka <c>PayPal-Request-Id</c>, więc powtórzone
    /// żądanie nie tworzy drugiego zamówienia.
    /// </summary>
    Task<PayPalOrder> CreateOrderAsync(PayPalOrderRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Pobiera pieniądze z zamówienia zatwierdzonego przez kupującego i zwraca wynik odczytany od PayPala.
    /// Ponowne wywołanie dla już opłaconego zamówienia zwraca jego stan zamiast błędu.
    /// </summary>
    Task<PayPalCapture> CaptureOrderAsync(string orderId, Guid paymentId, CancellationToken cancellationToken = default);

    /// <summary>Zwraca kupującemu całą pobraną kwotę.</summary>
    Task<PayPalRefund> RefundCaptureAsync(string captureId, int amount, string currency, Guid paymentId, CancellationToken cancellationToken = default);
}

/// <summary>Dane zamówienia.</summary>
/// <param name="PaymentId">Nasz identyfikator płatności (idempotencja, <c>invoice_id</c>).</param>
/// <param name="TeamId">Drużyna (<c>custom_id</c>); sprawdzana przy potwierdzeniu płatności.</param>
/// <param name="Amount">Kwota w groszach, większa od zera.</param>
/// <param name="Currency">Waluta, np. PLN.</param>
/// <param name="Description">Opis widoczny dla kupującego w okienku PayPal.</param>
public sealed record PayPalOrderRequest(Guid PaymentId, Guid TeamId, int Amount, string Currency, string Description);

/// <summary>Utworzone zamówienie.</summary>
/// <param name="OrderId">Identyfikator zamówienia w PayPalu (przekazywany do przycisku w przeglądarce).</param>
/// <param name="Status">Status zamówienia w PayPalu, np. CREATED albo PAYER_ACTION_REQUIRED.</param>
public sealed record PayPalOrder(string OrderId, string Status);

/// <summary>Wynik pobrania pieniędzy, odczytany od PayPala (nie z przeglądarki).</summary>
/// <param name="OrderId">Zamówienie.</param>
/// <param name="Status">Status płatności, np. COMPLETED, PENDING, DECLINED.</param>
/// <param name="CaptureId">Identyfikator pobrania, potrzebny do zwrotu (null, gdy nic nie pobrano).</param>
/// <param name="Amount">Pobrana kwota w groszach.</param>
/// <param name="Currency">Waluta pobranej kwoty.</param>
/// <param name="TeamId">Drużyna zapisana w zamówieniu (<c>custom_id</c>), null gdy brak.</param>
public sealed record PayPalCapture(string OrderId, string Status, string? CaptureId, int Amount, string Currency, Guid? TeamId)
{
    /// <summary>Czy pieniądze zostały pobrane.</summary>
    public bool IsCompleted => string.Equals(Status, "COMPLETED", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Wynik zwrotu.</summary>
/// <param name="RefundId">Identyfikator zwrotu w PayPalu.</param>
/// <param name="Status">Status zwrotu, np. COMPLETED albo PENDING.</param>
public sealed record PayPalRefund(string RefundId, string Status);
