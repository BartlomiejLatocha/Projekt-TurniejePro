using System.Net;
using Microsoft.EntityFrameworkCore;
using TurniejePro.Domain;
using PaymentStatus = TurniejePro.Domain.Enums.PaymentStatus;

namespace TurniejePro.Tests;

// Usunięcie turnieju kasuje drużyny i płatności kaskadowo, więc opłacone drużyny są najpierw zwracane w PayPalu.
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
}
