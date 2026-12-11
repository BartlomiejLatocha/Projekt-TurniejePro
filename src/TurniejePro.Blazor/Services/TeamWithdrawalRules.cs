using TurniejePro.Contracts.Payments;
using TurniejePro.Contracts.Teams;
using TurniejePro.Contracts.Tournaments;

namespace TurniejePro.Blazor.Services;

/// <summary>
/// Reguły przycisku „Wycofaj zgłoszenie” (KAN-367) wyciągnięte z komponentu, żeby dało się je przetestować.
/// Lustrzane do sprawdzeń w API: wycofać można oczekujące albo zaakceptowane zgłoszenie przed startem turnieju.
/// </summary>
public static class TeamWithdrawalRules
{
    public static bool CanWithdraw(TeamRegistrationStatus status, TournamentStatus tournamentStatus) =>
        status is TeamRegistrationStatus.Pending or TeamRegistrationStatus.Accepted
        && tournamentStatus is TournamentStatus.Draft or TournamentStatus.RegistrationOpen;

    /// <summary>Tekst okna potwierdzenia: informacja, czy i ile wraca z opłaty wpisowej.</summary>
    public static string RefundNotice(TeamPaymentStatus paymentStatus, decimal entryFee) =>
        paymentStatus == TeamPaymentStatus.Paid
            ? $"Opłacone wpisowe ({entryFee:0.00} zł) zostanie zwrócone przez PayPal."
            : "Wpisowe nie zostało opłacone, więc nic nie zostanie zwrócone.";
}
