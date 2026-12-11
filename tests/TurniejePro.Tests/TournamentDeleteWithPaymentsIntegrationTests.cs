using System.Net;
using Microsoft.EntityFrameworkCore;
using TurniejePro.Domain;
using PaymentStatus = TurniejePro.Domain.Enums.PaymentStatus;

namespace TurniejePro.Tests;

// KAN-343: usunięcie turnieju kasuje drużyny i płatności kaskadowo, więc opłacone drużyny są najpierw zwracane w PayPalu.
public class TournamentDeleteWithPaymentsIntegrationTests(CustomWebApplicationFactory factory) : PaymentIntegrationTestsBase(factory)
{
    private async Task PayAsCaptainAsync(Guid teamId)
    {
        AuthenticateAs(CaptainId);
        var orderId = await CreateOrderAsync(teamId);
        var captured = await CaptureAsync(teamId, orderId);
        Assert.Equal(HttpStatusCode.OK, captured.StatusCode);
    }

    [Fact]
    public async Task Delete_WithPaidTeam_RefundsThroughPayPalAndDeletesTournament()
    {
        var (tournamentId, teamId) = await SetupAsync(entryFee: 50m);
        await PayAsCaptainAsync(teamId);

        AuthenticateAs(OrganizerId);
        var response = await Client.DeleteAsync($"/api/v1/tournaments/{tournamentId}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var gone = await Client.GetAsync($"/api/v1/tournaments/{tournamentId}");
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
    }

    [Fact]
    public async Task Delete_WhenPayPalRefundFails_Returns502AndKeepsTournamentAndPayment()
    {
        var (tournamentId, teamId) = await SetupAsync(entryFee: 50m);

        // Płatność, której atrapa PayPala nie zna: zwrot się nie powiedzie
        await ChangeAsync(db =>
        {
            var payment = new Payment(teamId, 5000, Payment.DefaultCurrency, "ORDER-UNKNOWN");
            payment.MarkAsCompleted("CAPTURE-UNKNOWN");
            db.Payments.Add(payment);
        });

        AuthenticateAs(OrganizerId);
        var response = await Client.DeleteAsync($"/api/v1/tournaments/{tournamentId}");

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        var stillThere = await Client.GetAsync($"/api/v1/tournaments/{tournamentId}");
        Assert.Equal(HttpStatusCode.OK, stillThere.StatusCode);
        var payment = await QueryAsync(db => db.Payments.SingleAsync(p => p.TeamId == teamId));
        Assert.Equal(PaymentStatus.Completed, payment.Status);
    }

    [Fact]
    public async Task Delete_WhenPaymentAlreadyRefunded_Returns204WithoutPayPalCall()
    {
        var (tournamentId, teamId) = await SetupAsync(entryFee: 50m);

        await ChangeAsync(db =>
        {
            var payment = new Payment(teamId, 5000, Payment.DefaultCurrency, "ORDER-OLD");
            payment.MarkAsCompleted("CAPTURE-OLD");
            payment.MarkAsRefunded("REFUND-OLD");
            db.Payments.Add(payment);
        });

        AuthenticateAs(OrganizerId);
        var response = await Client.DeleteAsync($"/api/v1/tournaments/{tournamentId}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task Delete_WithOnlyUnpaidTeam_Returns204WithoutRefund()
    {
        var (tournamentId, teamId) = await SetupAsync(entryFee: 50m);

        AuthenticateAs(OrganizerId);
        var response = await Client.DeleteAsync($"/api/v1/tournaments/{tournamentId}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.False(await QueryAsync(db => db.Teams.AnyAsync(t => t.Id == teamId)));
    }

    [Fact]
    public async Task Delete_WithStartedButUncapturedOrder_Returns204_AndOrderCannotBeCapturedLater()
    {
        var (tournamentId, teamId) = await SetupAsync(entryFee: 50m);
        AuthenticateAs(CaptainId);
        var orderId = await CreateOrderAsync(teamId);

        AuthenticateAs(OrganizerId);
        Assert.Equal(HttpStatusCode.NoContent, (await Client.DeleteAsync($"/api/v1/tournaments/{tournamentId}")).StatusCode);

        // Drużyny już nie ma, więc zamówienie rozpoczęte przed usunięciem nie pobierze pieniędzy
        AuthenticateAs(CaptainId);
        Assert.Equal(HttpStatusCode.NotFound, (await CaptureAsync(teamId, orderId)).StatusCode);
    }

    [Fact]
    public async Task Delete_WithPaidUnpaidRefundedAndRejectedTeams_RefundsOnlyPaidOnesAndDeletes()
    {
        var (tournamentId, paidTeam) = await SetupAsync(entryFee: 30m);
        await PayAsync(paidTeam, CaptainId);
        var (secondPaid, secondCaptain) = await AddTeamAsync(tournamentId);
        await PayAsync(secondPaid, secondCaptain);
        await AddTeamAsync(tournamentId); // nieopłacona
        var (rejected, rejectedCaptain) = await AddTeamAsync(tournamentId);
        await PayAsync(rejected, rejectedCaptain);
        AuthenticateAs(OrganizerId);
        Assert.Equal(HttpStatusCode.OK, (await Client.PatchAsync($"/api/v1/teams/{rejected}/reject", null)).StatusCode);

        var response = await Client.DeleteAsync($"/api/v1/tournaments/{tournamentId}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.False(await QueryAsync(db => db.Tournaments.AnyAsync(t => t.Id == tournamentId)));
        Assert.False(await QueryAsync(db => db.Teams.AnyAsync(t => t.TournamentId == tournamentId)));
    }

    [Fact]
    public async Task Delete_WhenSecondRefundFails_KeepsFirstRefund_AndRetryFinishes()
    {
        var (tournamentId, _) = await SetupAsync(entryFee: 50m);
        // Drużyny idą w kolejności nazw: najpierw „A…” (prawdziwa płatność), potem „Z…” (płatność nieznana PayPalowi)
        var (first, firstCaptain) = await AddTeamAsync(tournamentId, "A pierwsza");
        await PayAsync(first, firstCaptain);
        var (broken, _) = await AddTeamAsync(tournamentId, "Z zepsuta");
        await ChangeAsync(db =>
        {
            var payment = new Payment(broken, 5000, Payment.DefaultCurrency, "ORDER-UNKNOWN-2");
            payment.MarkAsCompleted("CAPTURE-UNKNOWN-2");
            db.Payments.Add(payment);
        });

        AuthenticateAs(OrganizerId);
        var failed = await Client.DeleteAsync($"/api/v1/tournaments/{tournamentId}");

        Assert.Equal(HttpStatusCode.BadGateway, failed.StatusCode);
        Assert.True(await QueryAsync(db => db.Tournaments.AnyAsync(t => t.Id == tournamentId)));
        var firstPayment = await QueryAsync(db => db.Payments.SingleAsync(p => p.TeamId == first && p.Status != PaymentStatus.Created));
        Assert.Equal(PaymentStatus.Refunded, firstPayment.Status);
        Assert.NotNull(firstPayment.PayPalRefundId);
        Assert.Equal(PaymentStatus.Completed, (await QueryAsync(db => db.Payments.SingleAsync(p => p.TeamId == broken))).Status);

        // Gdy problem z drugą wpłatą zostanie rozwiązany, ponowne usunięcie kończy sprawę bez drugiego zwrotu pierwszej
        await ChangeAsync(db => db.Payments.Single(p => p.TeamId == broken).MarkAsRefunded("REFUND-MANUAL"));
        var retried = await Client.DeleteAsync($"/api/v1/tournaments/{tournamentId}");

        Assert.Equal(HttpStatusCode.NoContent, retried.StatusCode);
    }

    [Fact]
    public async Task Delete_ByStranger_Returns403_AndNothingIsRefunded()
    {
        var (tournamentId, teamId) = await SetupAsync(entryFee: 50m);
        await PayAsync(teamId, CaptainId);

        AuthenticateAs(Guid.NewGuid());
        var response = await Client.DeleteAsync($"/api/v1/tournaments/{tournamentId}");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(PaymentStatus.Completed,
            (await QueryAsync(db => db.Payments.SingleAsync(p => p.TeamId == teamId && p.Status != PaymentStatus.Created))).Status);
    }
}
