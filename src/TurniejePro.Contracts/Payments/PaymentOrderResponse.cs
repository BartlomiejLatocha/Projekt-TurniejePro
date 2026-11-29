namespace TurniejePro.Contracts.Payments;

/// <summary>
/// Zamówienie PayPal utworzone dla opłaty wpisowej (<c>POST /api/v1/teams/{id}/payment/order</c>).
/// Przycisk PayPal w Blazorze przekazuje <paramref name="OrderId"/> do JS SDK (<c>createOrder</c>).
/// </summary>
/// <param name="OrderId">Identyfikator zamówienia w PayPalu (w trybie <c>Fake</c> zaczyna się od <c>FAKE-ORDER-</c>).</param>
/// <param name="Amount">Kwota do zapłaty w złotych, np. 50.00.</param>
/// <param name="Currency">Waluta, zawsze PLN.</param>
public sealed record PaymentOrderResponse(string OrderId, decimal Amount, string Currency);
