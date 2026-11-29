namespace TurniejePro.Contracts.Payments;

/// <summary>
/// Opłata wpisowa drużyny (<c>GET /api/v1/teams/{id}/payment</c> i odpowiedź <c>capture</c>).
/// </summary>
/// <param name="Status">Stan opłaty.</param>
/// <param name="Amount">Kwota w złotych: zapłacona, a przed zapłatą aktualna opłata turnieju (0 w bezpłatnym).</param>
/// <param name="Currency">Waluta, zawsze PLN.</param>
/// <param name="PaidAt">Chwila potwierdzenia płatności (UTC).</param>
/// <param name="RefundedAt">Chwila zwrotu (UTC).</param>
public sealed record TeamPaymentResponse(
    TeamPaymentStatus Status,
    decimal Amount,
    string Currency,
    DateTimeOffset? PaidAt,
    DateTimeOffset? RefundedAt);
