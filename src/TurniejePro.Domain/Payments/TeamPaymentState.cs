using TurniejePro.Domain.Enums;

namespace TurniejePro.Domain.Payments;

/// <summary>Stan opłaty wpisowej drużyny widoczny w API i UI (docs/payments.md, „Status płatności drużyny”).</summary>
public enum TeamPaymentStatus
{
    /// <summary>Turniej bezpłatny.</summary>
    NotRequired = 1,

    /// <summary>Opłata wymagana, brak potwierdzonej płatności.</summary>
    Unpaid = 2,

    /// <summary>Płatność potwierdzona w PayPalu.</summary>
    Paid = 3,

    /// <summary>Zgłoszenie odrzucone, pieniądze zwrócone.</summary>
    Refunded = 4
}

/// <summary>
/// Stan opłaty wpisowej drużyny wyliczany z jej płatności i opłaty turnieju (nie jest zapisywany osobno).
/// Kwota w groszach: zapłacona albo, gdy jeszcze nie zapłacono, aktualna opłata turnieju.
/// </summary>
public sealed record TeamPaymentState(
    TeamPaymentStatus Status,
    int Amount,
    string Currency,
    DateTimeOffset? PaidAt,
    DateTimeOffset? RefundedAt)
{
    /// <summary>
    /// Potwierdzona płatność ma pierwszeństwo, potem zwrot (tylko dopóki zgłoszenie jest odrzucone: przywrócone
    /// zgłoszenie znów jest do opłacenia); bez nich o stanie decyduje opłata turnieju.
    /// Wymaga wczytanych <see cref="Team.Payments"/>.
    /// </summary>
    public static TeamPaymentState For(Team team, Tournament tournament)
    {
        ArgumentNullException.ThrowIfNull(team);
        ArgumentNullException.ThrowIfNull(tournament);

        var paid = team.Payments
            .Where(p => p.Status == PaymentStatus.Completed)
            .OrderByDescending(p => p.CompletedAt)
            .FirstOrDefault();
        if (paid is not null)
        {
            return new TeamPaymentState(TeamPaymentStatus.Paid, paid.Amount, paid.Currency, paid.CompletedAt, null);
        }

        var refunded = team.Status == TeamRegistrationStatus.Rejected
            ? team.Payments
                .Where(p => p.Status == PaymentStatus.Refunded)
                .OrderByDescending(p => p.RefundedAt)
                .FirstOrDefault()
            : null;
        if (refunded is not null)
        {
            return new TeamPaymentState(TeamPaymentStatus.Refunded, refunded.Amount, refunded.Currency, refunded.CompletedAt, refunded.RefundedAt);
        }

        return tournament.HasEntryFee
            ? new TeamPaymentState(TeamPaymentStatus.Unpaid, TeamPaymentService.ToMinorUnits(tournament.EntryFee), tournament.EntryFeeCurrency, null, null)
            : new TeamPaymentState(TeamPaymentStatus.NotRequired, 0, tournament.EntryFeeCurrency, null, null);
    }
}
