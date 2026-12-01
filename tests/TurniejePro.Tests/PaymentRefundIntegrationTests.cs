using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using TurniejePro.Contracts.Payments;
using TurniejePro.Contracts.Teams;
using PaymentStatus = TurniejePro.Domain.Enums.PaymentStatus;

namespace TurniejePro.Tests;

/// <summary>
/// KAN-308 w trybie <c>Fake</c>: odrzucenie opłaconego zgłoszenia zwraca wpisowe przez PayPal.
/// </summary>
public class PaymentRefundIntegrationTests(CustomWebApplicationFactory factory) : PaymentIntegrationTestsBase(factory)
{
    [Fact]
    public async Task RejectPaidTeam_RefundsEntryFee()
    {
        var (_, teamId) = await SetupAsync(entryFee: 50m);
        await CaptureAsync(teamId, await CreateOrderAsync(teamId));

        var response = await RejectAsync(teamId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var team = await response.Content.ReadFromJsonAsync<TeamResponse>();
        Assert.Equal((TeamRegistrationStatus.Rejected, TeamPaymentStatus.Refunded), (team!.Status, team.PaymentStatus));

        var payment = await QueryAsync(db => db.Payments.SingleAsync(p => p.TeamId == teamId));
        Assert.Equal(PaymentStatus.Refunded, payment.Status);
        Assert.StartsWith("FAKE-REFUND-", payment.PayPalRefundId, StringComparison.Ordinal);
        Assert.NotNull(payment.RefundedAt);

        AuthenticateAs(CaptainId);
        var state = await Client.GetFromJsonAsync<TeamPaymentResponse>(PaymentUrl(teamId));
        Assert.Equal((TeamPaymentStatus.Refunded, 50m), (state!.Status, state.Amount));
        Assert.NotNull(state.PaidAt);
        Assert.NotNull(state.RefundedAt);
    }

    [Fact]
    public async Task RejectAcceptedPaidTeam_AlsoRefunds()
    {
        var (_, teamId) = await SetupAsync(entryFee: 50m);
        await CaptureAsync(teamId, await CreateOrderAsync(teamId));
        AuthenticateAs(OrganizerId);
        Assert.Equal(HttpStatusCode.OK, (await Client.PatchAsync($"/api/v1/teams/{teamId}/accept", null)).StatusCode);

        var team = await (await RejectAsync(teamId)).Content.ReadFromJsonAsync<TeamResponse>();

        Assert.Equal(TeamPaymentStatus.Refunded, team!.PaymentStatus);
    }

    [Fact]
    public async Task RejectTwice_RefundsOnlyOnce()
    {
        var (_, teamId) = await SetupAsync(entryFee: 50m);
        await CaptureAsync(teamId, await CreateOrderAsync(teamId));
        await RejectAsync(teamId);
        var refundId = (await QueryAsync(db => db.Payments.SingleAsync(p => p.TeamId == teamId))).PayPalRefundId;

        var second = await RejectAsync(teamId);

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(refundId, (await QueryAsync(db => db.Payments.SingleAsync(p => p.TeamId == teamId))).PayPalRefundId);
    }

    [Fact]
    public async Task RejectUnpaidTeam_DoesNotTouchPayments()
    {
        var (_, teamId) = await SetupAsync(entryFee: 50m);
        await CreateOrderAsync(teamId);

        var team = await (await RejectAsync(teamId)).Content.ReadFromJsonAsync<TeamResponse>();

        Assert.Equal((TeamRegistrationStatus.Rejected, TeamPaymentStatus.Unpaid), (team!.Status, team.PaymentStatus));
        Assert.Equal(PaymentStatus.Created, (await QueryAsync(db => db.Payments.SingleAsync(p => p.TeamId == teamId))).Status);
    }

    [Fact]
    public async Task RefundFailure_Gets502_AndTeamStaysPaidAndPending()
    {
        var (_, teamId) = await SetupAsync(entryFee: 50m);
        // Opłacona płatność, której atrapa PayPala nie zna: zwrot się nie uda
        await ChangeAsync(db => db.Teams.Include(t => t.Payments).Single(t => t.Id == teamId)
            .CreatePayment(5000, payPalOrderId: "ZAMOWIENIE").MarkAsCompleted("NIEZNANE-POBRANIE"));

        var response = await RejectAsync(teamId);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        var team = await Client.GetFromJsonAsync<TeamResponse>($"/api/v1/teams/{teamId}");
        Assert.Equal((TeamRegistrationStatus.Pending, TeamPaymentStatus.Paid), (team!.Status, team.PaymentStatus));
    }

    [Fact]
    public async Task AfterRefund_TeamCannotPayAgain()
    {
        var (_, teamId) = await SetupAsync(entryFee: 50m);
        await CaptureAsync(teamId, await CreateOrderAsync(teamId));
        await RejectAsync(teamId);
        AuthenticateAs(CaptainId);

        var problem = await PostExpectingAsync(teamId, HttpStatusCode.BadRequest);

        Assert.Contains("odrzucone", problem.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AcceptAfterRefund_RestoresApplication_CaptainPaysAgain_ThenAccepted()
    {
        var (_, teamId) = await SetupAsync(entryFee: 50m);
        await CaptureAsync(teamId, await CreateOrderAsync(teamId));
        await RejectAsync(teamId);

        AuthenticateAs(OrganizerId);
        var restoredResponse = await Client.PatchAsync($"/api/v1/teams/{teamId}/accept", null);

        Assert.Equal(HttpStatusCode.OK, restoredResponse.StatusCode);
        var restored = await restoredResponse.Content.ReadFromJsonAsync<TeamResponse>();
        Assert.Equal((TeamRegistrationStatus.Pending, TeamPaymentStatus.Unpaid), (restored!.Status, restored.PaymentStatus));

        // Kapitan płaci drugi raz (nowa płatność), organizator akceptuje
        var paid = await (await CaptureAsync(teamId, await CreateOrderAsync(teamId))).Content.ReadFromJsonAsync<TeamPaymentResponse>();
        Assert.Equal(TeamPaymentStatus.Paid, paid!.Status);

        AuthenticateAs(OrganizerId);
        var accepted = await (await Client.PatchAsync($"/api/v1/teams/{teamId}/accept", null)).Content.ReadFromJsonAsync<TeamResponse>();
        Assert.Equal((TeamRegistrationStatus.Accepted, TeamPaymentStatus.Paid), (accepted!.Status, accepted.PaymentStatus));

        var statuses = await QueryAsync(db => db.Payments.Where(p => p.TeamId == teamId).Select(p => p.Status).ToListAsync());
        Assert.Equal([PaymentStatus.Completed, PaymentStatus.Refunded], statuses.Order());
    }

    [Fact]
    public async Task AcceptRejectedUnpaidTeam_RestoresToPending()
    {
        var (_, teamId) = await SetupAsync(entryFee: 50m);
        await RejectAsync(teamId);

        AuthenticateAs(OrganizerId);
        var team = await (await Client.PatchAsync($"/api/v1/teams/{teamId}/accept", null)).Content.ReadFromJsonAsync<TeamResponse>();

        Assert.Equal((TeamRegistrationStatus.Pending, TeamPaymentStatus.Unpaid), (team!.Status, team.PaymentStatus));
    }

    private async Task<HttpResponseMessage> RejectAsync(Guid teamId)
    {
        AuthenticateAs(OrganizerId);
        return await Client.PatchAsync($"/api/v1/teams/{teamId}/reject", null);
    }
}
