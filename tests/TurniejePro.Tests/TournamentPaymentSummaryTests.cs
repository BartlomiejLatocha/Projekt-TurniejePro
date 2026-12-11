using TurniejePro.Domain;
using TurniejePro.Domain.Enums;
using TurniejePro.Domain.Payments;

namespace TurniejePro.Tests;

/// <summary>Podsumowanie wpłat turnieju (docs/payments.md) liczone z drużyn i ich płatności, bez bazy.</summary>
public class TournamentPaymentSummaryTests
{
    [Fact]
    public void NoTeams_GivesZeros_AndCurrentFee()
    {
        var tournament = Paid(50m);

        var summary = TournamentPaymentSummary.For(tournament, []);

        Assert.Equal(new TournamentPaymentSummary(5000, 0, 0, 0, 0, 0, "PLN"), summary);
    }

    [Fact]
    public void FreeTournament_CountsNobodyAsUnpaid()
    {
        var tournament = new Tournament("Bezpłatny");
        Team[] teams = [new("A", tournament.Id), Accepted(new Team("B", tournament.Id))];

        var summary = TournamentPaymentSummary.For(tournament, teams);

        Assert.Equal(new TournamentPaymentSummary(0, 0, 0, 0, 0, 0, "PLN"), summary);
    }

    [Fact]
    public void PaidTeams_PendingAndAccepted_AreCountedAndSummed()
    {
        var tournament = Paid(50m);
        Team[] teams = [WithPaidPayment(new Team("A", tournament.Id)), Accepted(WithPaidPayment(new Team("B", tournament.Id)))];

        var summary = TournamentPaymentSummary.For(tournament, teams);

        Assert.Equal((2, 0, 0, 10000, 0), (summary.PaidTeams, summary.UnpaidTeams, summary.RefundedTeams, summary.CollectedAmount, summary.RefundedAmount));
    }

    [Fact]
    public void UnpaidTeams_IncludePendingAndAccepted_ButNotRejected()
    {
        var tournament = Paid(50m);
        var rejected = new Team("C", tournament.Id);
        rejected.Reject();
        Team[] teams = [new("A", tournament.Id), Accepted(new Team("B", tournament.Id)), rejected];

        var summary = TournamentPaymentSummary.For(tournament, teams);

        Assert.Equal((0, 2, 0), (summary.PaidTeams, summary.UnpaidTeams, summary.RefundedTeams));
    }

    [Fact]
    public void RejectedAfterPayment_IsRefunded_AndNotCollected()
    {
        var tournament = Paid(50m);
        var team = WithRefundedPayment(new Team("A", tournament.Id));
        team.Reject();

        var summary = TournamentPaymentSummary.For(tournament, [team]);

        Assert.Equal((0, 0, 1, 0, 5000), (summary.PaidTeams, summary.UnpaidTeams, summary.RefundedTeams, summary.CollectedAmount, summary.RefundedAmount));
    }

    [Fact]
    public void RestoredAfterRefund_IsUnpaidAgain_ButRefundStaysInSum()
    {
        var tournament = Paid(50m);
        var team = WithRefundedPayment(new Team("A", tournament.Id));
        team.Reject();
        team.ResetToPending();

        var summary = TournamentPaymentSummary.For(tournament, [team]);

        Assert.Equal((0, 1, 0, 0, 5000), (summary.PaidTeams, summary.UnpaidTeams, summary.RefundedTeams, summary.CollectedAmount, summary.RefundedAmount));
    }

    [Fact]
    public void RestoredAndPaidAgain_CountsOnceAsPaid_WithBothAmounts()
    {
        var tournament = Paid(50m);
        var team = WithRefundedPayment(new Team("A", tournament.Id));
        team.Reject();
        team.ResetToPending();
        WithPaidPayment(team);

        var summary = TournamentPaymentSummary.For(tournament, [team]);

        Assert.Equal((1, 0, 0, 5000, 5000), (summary.PaidTeams, summary.UnpaidTeams, summary.RefundedTeams, summary.CollectedAmount, summary.RefundedAmount));
    }

    [Fact]
    public void CreatedAndFailedPayments_AreNotMoney()
    {
        var tournament = Paid(50m);
        var team = new Team("A", tournament.Id);
        team.CreatePayment(5000, payPalOrderId: "PORZUCONE");
        team.CreatePayment(5000, payPalOrderId: "ODRZUCONE").MarkAsFailed();

        var summary = TournamentPaymentSummary.For(tournament, [team]);

        Assert.Equal((0, 1, 0, 0, 0), (summary.PaidTeams, summary.UnpaidTeams, summary.RefundedTeams, summary.CollectedAmount, summary.RefundedAmount));
    }

    [Fact]
    public void Amounts_ComeFromPayments_NotFromCurrentFee()
    {
        // Administrator zmienił opłatę po wpłacie: zebrana kwota to faktycznie zapłacone pieniądze
        var tournament = Paid(50m);
        var team = WithPaidPayment(new Team("A", tournament.Id));
        tournament.UpdateEntryFee(80m, asAdmin: true);

        var summary = TournamentPaymentSummary.For(tournament, [team]);

        Assert.Equal((8000, 5000), (summary.EntryFee, summary.CollectedAmount));
    }

    [Fact]
    public void FullMix_AddsUp()
    {
        var tournament = Paid(30m);
        var refunded = WithRefundedPayment(new Team("Zwrot", tournament.Id), 3000);
        refunded.Reject();
        var rejectedUnpaid = new Team("Odrzucona", tournament.Id);
        rejectedUnpaid.Reject();
        Team[] teams =
        [
            WithPaidPayment(new Team("Opłacona", tournament.Id), 3000),
            Accepted(WithPaidPayment(new Team("Zaakceptowana", tournament.Id), 3000)),
            new("Nieopłacona", tournament.Id),
            refunded,
            rejectedUnpaid,
        ];

        var summary = TournamentPaymentSummary.For(tournament, teams);

        Assert.Equal(new TournamentPaymentSummary(3000, 2, 1, 1, 6000, 3000, "PLN"), summary);
    }

    [Fact]
    public void WithdrawnAfterPayment_IsRefunded_AndWithdrawnUnpaid_IsNotCounted()
    {
        // KAN-366: wycofane zgłoszenie liczy się jak odrzucone
        var tournament = Paid(50m);
        var paidThenWithdrawn = WithRefundedPayment(new Team("A", tournament.Id));
        paidThenWithdrawn.Withdraw();
        var unpaidWithdrawn = Accepted(new Team("B", tournament.Id));
        unpaidWithdrawn.Withdraw();

        var summary = TournamentPaymentSummary.For(tournament, [paidThenWithdrawn, unpaidWithdrawn]);

        Assert.Equal(new TournamentPaymentSummary(5000, 0, 0, 1, 0, 5000, "PLN"), summary);
    }

    [Fact]
    public void TeamFromAnotherTournament_IsRejected()
    {
        var tournament = Paid(50m);

        Assert.Throws<ArgumentException>(() => TournamentPaymentSummary.For(tournament, [new Team("Obca", Guid.NewGuid())]));
    }

    [Fact]
    public void NullArguments_Throw()
    {
        Assert.Throws<ArgumentNullException>(() => TournamentPaymentSummary.For(null!, []));
        Assert.Throws<ArgumentNullException>(() => TournamentPaymentSummary.For(Paid(50m), null!));
    }

    private static Tournament Paid(decimal fee)
    {
        var tournament = new Tournament("Płatny");
        tournament.UpdateEntryFee(fee);
        return tournament;
    }

    private static Team Accepted(Team team)
    {
        team.Accept();
        return team;
    }

    private static Team WithPaidPayment(Team team, int amount = 5000)
    {
        team.CreatePayment(amount, payPalOrderId: $"ZAM-{Guid.NewGuid():N}").MarkAsCompleted($"POB-{Guid.NewGuid():N}");
        return team;
    }

    private static Team WithRefundedPayment(Team team, int amount = 5000)
    {
        var payment = team.CreatePayment(amount, payPalOrderId: $"ZAM-{Guid.NewGuid():N}");
        payment.MarkAsCompleted($"POB-{Guid.NewGuid():N}");
        payment.MarkAsRefunded($"ZWR-{Guid.NewGuid():N}");
        return team;
    }
}
