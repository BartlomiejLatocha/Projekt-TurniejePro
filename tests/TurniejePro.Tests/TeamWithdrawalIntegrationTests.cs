using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TurniejePro.Contracts.Payments;
using TurniejePro.Contracts.Teams;
using TurniejePro.Contracts.Tournaments;
using PaymentStatus = TurniejePro.Domain.Enums.PaymentStatus;

namespace TurniejePro.Tests;

/// <summary>
/// KAN-367: kapitan wycofuje zgłoszenie przed startem; opłacone wpisowe wraca przez PayPal (atrapa w trybie <c>Fake</c>).
/// </summary>
public class TeamWithdrawalIntegrationTests(CustomWebApplicationFactory factory) : PaymentIntegrationTestsBase(factory)
{
    [Fact]
    public async Task Withdraw_UnpaidPendingTeam_BecomesWithdrawn()
    {
        var (_, teamId) = await SetupAsync(entryFee: 0m);
        AuthenticateAs(CaptainId);

        var response = await Client.PatchAsync($"/api/v1/teams/{teamId}/withdraw", null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var team = await response.Content.ReadFromJsonAsync<TeamResponse>();
        Assert.Equal(TeamRegistrationStatus.Withdrawn, team!.Status);
    }

    [Fact]
    public async Task Withdraw_AcceptedTeam_IsAllowed()
    {
        var (_, teamId) = await SetupAsync(entryFee: 0m);
        AuthenticateAs(OrganizerId);
        Assert.Equal(HttpStatusCode.OK, (await Client.PatchAsync($"/api/v1/teams/{teamId}/accept", null)).StatusCode);
        AuthenticateAs(CaptainId);

        var response = await Client.PatchAsync($"/api/v1/teams/{teamId}/withdraw", null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(TeamRegistrationStatus.Withdrawn, (await response.Content.ReadFromJsonAsync<TeamResponse>())!.Status);
    }

    [Fact]
    public async Task Withdraw_PaidTeam_RefundsEntryFeeAndMarksRefunded()
    {
        var (_, teamId) = await SetupAsync(entryFee: 50m);
        await CaptureAsync(teamId, await CreateOrderAsync(teamId));
        AuthenticateAs(CaptainId);

        var response = await Client.PatchAsync($"/api/v1/teams/{teamId}/withdraw", null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var team = await response.Content.ReadFromJsonAsync<TeamResponse>();
        Assert.Equal((TeamRegistrationStatus.Withdrawn, TeamPaymentStatus.Refunded), (team!.Status, team.PaymentStatus));

        var payment = await QueryAsync(db => db.Payments.SingleAsync(p => p.TeamId == teamId));
        Assert.Equal(PaymentStatus.Refunded, payment.Status);
        Assert.StartsWith("FAKE-REFUND-", payment.PayPalRefundId, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Withdraw_RefundFailure_Gets502_AndTeamStaysPending()
    {
        var (_, teamId) = await SetupAsync(entryFee: 50m);
        // Opłacona płatność, której atrapa PayPala nie zna: zwrot się nie uda
        await ChangeAsync(db => db.Teams.Include(t => t.Payments).Single(t => t.Id == teamId)
            .CreatePayment(5000, payPalOrderId: "ZAMOWIENIE").MarkAsCompleted("NIEZNANE-POBRANIE"));
        AuthenticateAs(CaptainId);

        var response = await Client.PatchAsync($"/api/v1/teams/{teamId}/withdraw", null);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        var team = await Client.GetFromJsonAsync<TeamResponse>($"/api/v1/teams/{teamId}");
        Assert.Equal((TeamRegistrationStatus.Pending, TeamPaymentStatus.Paid), (team!.Status, team.PaymentStatus));
    }

    [Fact]
    public async Task Withdraw_AfterTournamentStart_IsRejected()
    {
        var (tournamentId, teamId) = await SetupAsync(entryFee: 0m);
        await ChangeAsync(db => db.Tournaments.Single(t => t.Id == tournamentId).Start());
        AuthenticateAs(CaptainId);

        var response = await Client.PatchAsync($"/api/v1/teams/{teamId}/withdraw", null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.Equal("Nie można wycofać zgłoszenia w rozpoczętym turnieju.", problem!.Detail);

        var team = await Client.GetFromJsonAsync<TeamResponse>($"/api/v1/teams/{teamId}");
        Assert.Equal(TeamRegistrationStatus.Pending, team!.Status);
    }

    [Fact]
    public async Task Withdraw_Twice_IsRejected()
    {
        var (_, teamId) = await SetupAsync(entryFee: 0m);
        AuthenticateAs(CaptainId);
        Assert.Equal(HttpStatusCode.OK, (await Client.PatchAsync($"/api/v1/teams/{teamId}/withdraw", null)).StatusCode);

        var response = await Client.PatchAsync($"/api/v1/teams/{teamId}/withdraw", null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Withdraw_ByOrganizer_IsForbidden()
    {
        var (_, teamId) = await SetupAsync(entryFee: 0m);
        AuthenticateAs(OrganizerId);

        var response = await Client.PatchAsync($"/api/v1/teams/{teamId}/withdraw", null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Withdraw_ByStranger_IsForbidden()
    {
        var (_, teamId) = await SetupAsync(entryFee: 0m);
        AuthenticateAs(Guid.NewGuid());

        var response = await Client.PatchAsync($"/api/v1/teams/{teamId}/withdraw", null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Withdraw_UnknownTeam_IsNotFound()
    {
        AuthenticateAs(CaptainId);

        var response = await Client.PatchAsync($"/api/v1/teams/{Guid.NewGuid()}/withdraw", null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task WithdrawnTeam_CannotBeAcceptedOrRejected()
    {
        var (_, teamId) = await SetupAsync(entryFee: 0m);
        AuthenticateAs(CaptainId);
        Assert.Equal(HttpStatusCode.OK, (await Client.PatchAsync($"/api/v1/teams/{teamId}/withdraw", null)).StatusCode);

        AuthenticateAs(OrganizerId);
        Assert.Equal(HttpStatusCode.Conflict, (await Client.PatchAsync($"/api/v1/teams/{teamId}/accept", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Client.PatchAsync($"/api/v1/teams/{teamId}/reject", null)).StatusCode);
    }

    [Fact]
    public async Task WithdrawnTeam_DoesNotCountTowardsTournamentLimit()
    {
        var (tournamentId, teamId) = await SetupAsync(entryFee: 0m);
        AuthenticateAs(CaptainId);
        Assert.Equal(HttpStatusCode.OK, (await Client.PatchAsync($"/api/v1/teams/{teamId}/withdraw", null)).StatusCode);
        AuthenticateAs(OrganizerId);

        var tournament = await Client.GetFromJsonAsync<TournamentDetailsResponse>($"/api/v1/tournaments/{tournamentId}");

        Assert.Equal(0, tournament!.TeamsCount);
    }

    [Fact]
    public async Task WithdrawnTeam_IsHiddenFromTournamentParticipants()
    {
        var (tournamentId, teamId) = await SetupAsync(entryFee: 0m);
        AuthenticateAs(CaptainId);
        Assert.Equal(HttpStatusCode.OK, (await Client.PatchAsync($"/api/v1/teams/{teamId}/withdraw", null)).StatusCode);
        UseToken(null);

        var teams = await Client.GetFromJsonAsync<List<TeamResponse>>($"/api/v1/teams/tournament/{tournamentId}");

        Assert.DoesNotContain(teams!, t => t.Id == teamId);
    }
}
