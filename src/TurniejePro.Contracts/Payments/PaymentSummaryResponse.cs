namespace TurniejePro.Contracts.Payments;

/// <summary>
/// Podsumowanie wpłat turnieju dla organizatora (<c>GET /api/v1/tournaments/{id}/payments/summary</c>).
/// W modelu A pieniądze są na koncie aplikacji, a podsumowanie mówi, ile z nich należy się organizatorowi.
/// </summary>
/// <param name="EntryFee">Opłata za zgłoszenie w złotych (0 w bezpłatnym turnieju).</param>
/// <param name="PaidTeams">Drużyny z potwierdzoną płatnością.</param>
/// <param name="UnpaidTeams">Zgłoszenia oczekujące lub zaakceptowane bez płatności; odrzucone bez wpłaty się nie liczą.</param>
/// <param name="RefundedTeams">Zgłoszenia odrzucone, którym zwrócono wpłatę.</param>
/// <param name="CollectedAmount">Suma potwierdzonych wpłat bez zwróconych, w złotych.</param>
/// <param name="RefundedAmount">Suma zwrotów w złotych.</param>
/// <param name="Currency">Waluta, zawsze PLN.</param>
public sealed record PaymentSummaryResponse(
    decimal EntryFee,
    int PaidTeams,
    int UnpaidTeams,
    int RefundedTeams,
    decimal CollectedAmount,
    decimal RefundedAmount,
    string Currency);
