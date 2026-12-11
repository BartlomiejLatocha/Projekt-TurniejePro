using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using TurniejePro.Contracts.Payments;
using TurniejePro.Contracts.Profile;
using TurniejePro.Contracts.Teams;
using PaymentStatus = TurniejePro.Domain.Enums.PaymentStatus;

namespace TurniejePro.Tests;

/// <summary>
/// KAN-366: wycofanie zgłoszenia a płatności (tryb <c>Fake</c>): podsumowanie wpłat organizatora, płatność rozpoczęta
/// przed wycofaniem, widok kapitana i zwolnienie miejsca. Podstawowe przypadki endpointu: <see cref="TeamWithdrawalIntegrationTests"/>.
/// </summary>
public class TeamWithdrawalPaymentsIntegrationTests(CustomWebApplicationFactory factory) : PaymentIntegrationTestsBase(factory)
{
    [Fact]
    public async Task Summary_CountsWithdrawnPaidTeamAsRefunded_AndIgnoresWithdrawnUnpaid()
    {
        var (tournamentId, withdrawnPaid) = await SetupAsync(entryFee: 40m);
        await CaptureAsync(withdrawnPaid, await CreateOrderAsync(withdrawnPaid));
        var (stillPaid, stillPaidCaptain) = await AddTeamAsync(tournamentId);
        await PayAsync(stillPaid, stillPaidCaptain);
        var (withdrawnUnpaid, withdrawnUnpaidCaptain) = await AddTeamAsync(tournamentId);
        await AddTeamAsync(tournamentId); // nieopłacona, zostaje

        await WithdrawAsync(withdrawnPaid, CaptainId);
        await WithdrawAsync(withdrawnUnpaid, withdrawnUnpaidCaptain);

        var summary = await GetSummaryAsync(tournamentId);
        Assert.Equal(new PaymentSummaryResponse(40m, 1, 1, 1, 40m, 40m, "PLN"), summary);
    }

    [Fact]
    public async Task Summary_BeforeAndAfterWithdrawal_MovesMoneyFromCollectedToRefunded()
    {
        var (tournamentId, teamId) = await SetupAsync(entryFee: 25.5m);
        await CaptureAsync(teamId, await CreateOrderAsync(teamId));

        var before = await GetSummaryAsync(tournamentId);
        await WithdrawAsync(teamId, CaptainId);
        var after = await GetSummaryAsync(tournamentId);

        Assert.Equal((1, 0, 25.5m, 0m), (before.PaidTeams, before.RefundedTeams, before.CollectedAmount, before.RefundedAmount));
        Assert.Equal((0, 1, 0m, 25.5m), (after.PaidTeams, after.RefundedTeams, after.CollectedAmount, after.RefundedAmount));
    }

    [Fact]
    public async Task OrderCreatedBeforeWithdrawal_CannotBeCapturedAfterwards()
    {
        // Kapitan otworzył okno PayPal, a potem wycofał zgłoszenie: pobranie pieniędzy jest już zablokowane
        var (tournamentId, teamId) = await SetupAsync(entryFee: 50m);
        var orderId = await CreateOrderAsync(teamId);
        await WithdrawAsync(teamId, CaptainId);

        var capture = await CaptureAsync(teamId, orderId);

        Assert.Equal(HttpStatusCode.BadRequest, capture.StatusCode);
        Assert.Equal(0, await QueryAsync(db => db.Payments.CountAsync(p => p.TeamId == teamId && p.Status == PaymentStatus.Completed)));
        var summary = await GetSummaryAsync(tournamentId);
        Assert.Equal((0, 0, 0m), (summary.PaidTeams, summary.UnpaidTeams, summary.CollectedAmount));
    }

    [Fact]
    public async Task WithdrawnTeam_CannotStartNewPayment()
    {
        var (_, teamId) = await SetupAsync(entryFee: 50m);
        await WithdrawAsync(teamId, CaptainId);
        AuthenticateAs(CaptainId);

        var order = await Client.PostAsync(OrderUrl(teamId), null);

        Assert.Equal(HttpStatusCode.BadRequest, order.StatusCode);
        Assert.Equal(0, await CountPaymentsAsync(teamId));
    }

    [Fact]
    public async Task Captain_SeesWithdrawnTeamAsRefunded_InMyTeams()
    {
        var (_, teamId) = await SetupAsync(entryFee: 50m);
        await CaptureAsync(teamId, await CreateOrderAsync(teamId));
        await WithdrawAsync(teamId, CaptainId);
        AuthenticateAs(CaptainId);

        var myTeams = await Client.GetFromJsonAsync<List<MyTeamResponse>>("/api/v1/me/teams");

        var team = Assert.Single(myTeams!, t => t.Id == teamId);
        Assert.Equal((TeamRegistrationStatus.Withdrawn, TeamPaymentStatus.Refunded), (team.Status, team.PaymentStatus));
    }

    [Fact]
    public async Task PaymentEndpoint_ShowsRefundAfterWithdrawal()
    {
        var (_, teamId) = await SetupAsync(entryFee: 50m);
        await CaptureAsync(teamId, await CreateOrderAsync(teamId));
        await WithdrawAsync(teamId, CaptainId);
        AuthenticateAs(CaptainId);

        var payment = await Client.GetFromJsonAsync<TeamPaymentResponse>(PaymentUrl(teamId));

        Assert.Equal(TeamPaymentStatus.Refunded, payment!.Status);
        Assert.NotNull(payment.RefundedAt);
    }

    [Fact]
    public async Task Withdrawal_FreesNameAndPlace_ForNewRegistration()
    {
        var (tournamentId, teamId) = await SetupAsync(entryFee: 0m);
        AuthenticateAs(CaptainId);
        var name = (await Client.GetFromJsonAsync<TeamResponse>($"/api/v1/teams/{teamId}"))!.Name;
        await WithdrawAsync(teamId, CaptainId);

        AuthenticateAs(CaptainId);
        var again = await Client.PostAsJsonAsync("/api/v1/teams", new CreateTeamRequest(tournamentId, name, null, TeamTestData.OnePlayer()));

        Assert.Equal(HttpStatusCode.Created, again.StatusCode);
    }

    [Fact]
    public async Task RejectedTeam_StillHoldsItsName()
    {
        // Odrzucone zgłoszenie organizator może przywrócić, więc nazwa zostaje zajęta
        var (tournamentId, teamId) = await SetupAsync(entryFee: 0m);
        AuthenticateAs(CaptainId);
        var name = (await Client.GetFromJsonAsync<TeamResponse>($"/api/v1/teams/{teamId}"))!.Name;
        AuthenticateAs(OrganizerId);
        Assert.Equal(HttpStatusCode.OK, (await Client.PatchAsync($"/api/v1/teams/{teamId}/reject", null)).StatusCode);

        AuthenticateAs(Guid.NewGuid());
        var again = await Client.PostAsJsonAsync("/api/v1/teams", new CreateTeamRequest(tournamentId, name, null, TeamTestData.OnePlayer()));

        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
    }

    [Fact]
    public async Task AdminWhoIsNotCaptain_CannotWithdraw()
    {
        var (_, teamId) = await SetupAsync(entryFee: 0m);
        UseToken(AdminToken());

        var response = await Client.PatchAsync($"/api/v1/teams/{teamId}/withdraw", null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Anonymous_Gets401()
    {
        var (_, teamId) = await SetupAsync(entryFee: 0m);
        UseToken(null);

        var response = await Client.PatchAsync($"/api/v1/teams/{teamId}/withdraw", null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task RejectedTeam_CannotBeWithdrawn_AndKeepsItsRefund()
    {
        var (tournamentId, teamId) = await SetupAsync(entryFee: 50m);
        await CaptureAsync(teamId, await CreateOrderAsync(teamId));
        AuthenticateAs(OrganizerId);
        Assert.Equal(HttpStatusCode.OK, (await Client.PatchAsync($"/api/v1/teams/{teamId}/reject", null)).StatusCode);
        AuthenticateAs(CaptainId);

        var response = await Client.PatchAsync($"/api/v1/teams/{teamId}/withdraw", null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(1, await QueryAsync(db => db.Payments.CountAsync(p => p.TeamId == teamId && p.Status == PaymentStatus.Refunded)));
        Assert.Equal(1, (await GetSummaryAsync(tournamentId)).RefundedTeams);
    }

    private async Task WithdrawAsync(Guid teamId, Guid captainId)
    {
        AuthenticateAs(captainId);
        var response = await Client.PatchAsync($"/api/v1/teams/{teamId}/withdraw", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task<PaymentSummaryResponse> GetSummaryAsync(Guid tournamentId)
    {
        AuthenticateAs(OrganizerId);
        return (await Client.GetFromJsonAsync<PaymentSummaryResponse>($"/api/v1/tournaments/{tournamentId}/payments/summary"))!;
    }

    private async Task<(Guid TeamId, Guid CaptainId)> AddTeamAsync(Guid tournamentId)
    {
        var captainId = Guid.NewGuid();
        AuthenticateAs(captainId);
        var response = await Client.PostAsJsonAsync("/api/v1/teams", new CreateTeamRequest(
            TournamentId: tournamentId,
            Name: $"Drużyna {Guid.NewGuid():N}"[..16],
            ContactEmail: null,
            Players: TeamTestData.OnePlayer()));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return ((await response.Content.ReadFromJsonAsync<TeamResponse>())!.Id, captainId);
    }

    private async Task PayAsync(Guid teamId, Guid captainId)
    {
        AuthenticateAs(captainId);
        var order = await (await Client.PostAsync(OrderUrl(teamId), null)).Content.ReadFromJsonAsync<PaymentOrderResponse>();
        var capture = await Client.PostAsJsonAsync(CaptureUrl(teamId), new CapturePaymentRequest(order!.OrderId));
        Assert.Equal(HttpStatusCode.OK, capture.StatusCode);
    }
}
