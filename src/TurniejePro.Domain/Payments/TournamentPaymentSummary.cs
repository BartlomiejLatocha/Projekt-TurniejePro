using TurniejePro.Domain.Enums;

namespace TurniejePro.Domain.Payments;

/// <summary>
/// Podsumowanie wpłat turnieju dla organizatora (docs/payments.md, „Podsumowanie wpłat dla organizatora”).
/// Kwoty w groszach. Liczby drużyn wynikają ze stanu opłaty każdej drużyny (<see cref="TeamPaymentState"/>),
/// a kwoty z samych płatności, więc zwrot sprzed przywrócenia zgłoszenia nadal liczy się do zwróconej sumy.
/// </summary>
/// <param name="EntryFee">Aktualna opłata turnieju.</param>
/// <param name="PaidTeams">Drużyny z potwierdzoną płatnością.</param>
/// <param name="UnpaidTeams">Zgłoszenia oczekujące lub zaakceptowane bez płatności; odrzucone bez wpłaty się nie liczą.</param>
/// <param name="RefundedTeams">Zgłoszenia odrzucone, którym zwrócono wpłatę.</param>
/// <param name="CollectedAmount">Suma potwierdzonych wpłat, które nie zostały zwrócone.</param>
/// <param name="RefundedAmount">Suma zwróconych wpłat.</param>
/// <param name="Currency">Waluta turnieju.</param>
public sealed record TournamentPaymentSummary(
    int EntryFee,
    int PaidTeams,
    int UnpaidTeams,
    int RefundedTeams,
    int CollectedAmount,
    int RefundedAmount,
    string Currency)
{
    /// <summary>Liczy podsumowanie z drużyn turnieju. Wymaga wczytanych <see cref="Team.Payments"/>.</summary>
    public static TournamentPaymentSummary For(Tournament tournament, IEnumerable<Team> teams)
    {
        ArgumentNullException.ThrowIfNull(tournament);
        ArgumentNullException.ThrowIfNull(teams);

        int paid = 0, unpaid = 0, refunded = 0, collected = 0, returned = 0;
        foreach (var team in teams)
        {
            if (team.TournamentId != tournament.Id)
            {
                throw new ArgumentException("Drużyna nie należy do tego turnieju.", nameof(teams));
            }

            switch (TeamPaymentState.For(team, tournament).Status)
            {
                case TeamPaymentStatus.Paid:
                    paid++;
                    break;
                case TeamPaymentStatus.Refunded:
                    refunded++;
                    break;
                case TeamPaymentStatus.Unpaid when team.Status != TeamRegistrationStatus.Rejected:
                    unpaid++;
                    break;
            }

            collected += team.Payments.Where(p => p.Status == PaymentStatus.Completed).Sum(p => p.Amount);
            returned += team.Payments.Where(p => p.Status == PaymentStatus.Refunded).Sum(p => p.Amount);
        }

        return new TournamentPaymentSummary(
            TeamPaymentService.ToMinorUnits(tournament.EntryFee),
            paid,
            unpaid,
            refunded,
            collected,
            returned,
            tournament.EntryFeeCurrency);
    }
}
