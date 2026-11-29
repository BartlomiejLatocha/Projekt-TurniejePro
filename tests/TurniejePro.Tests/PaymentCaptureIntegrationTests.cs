using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using TurniejePro.Contracts.Payments;
using TurniejePro.Contracts.Profile;
using TurniejePro.Contracts.Teams;
using PaymentStatus = TurniejePro.Domain.Enums.PaymentStatus;

namespace TurniejePro.Tests;

/// <summary>
/// KAN-306 w trybie <c>Fake</c>: potwierdzenie płatności (<c>capture</c>), stan opłaty
/// (<c>GET …/payment</c>, <c>PaymentStatus</c> w odpowiedziach drużyny) i akceptacja tylko opłaconych zgłoszeń.
/// </summary>
public class PaymentCaptureIntegrationTests(CustomWebApplicationFactory factory) : PaymentIntegrationTestsBase(factory)
{
    // --- Capture ---

    [Fact]
    public async Task Capture_MarksTeamAsPaid()
    {
        var (_, teamId) = await SetupAsync(entryFee: 50m);
        var orderId = await CreateOrderAsync(teamId);

        var response = await CaptureAsync(teamId, orderId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var payment = await response.Content.ReadFromJsonAsync<TeamPaymentResponse>();
        Assert.Equal((TeamPaymentStatus.Paid, 50m, "PLN"), (payment!.Status, payment.Amount, payment.Currency));
        Assert.NotNull(payment.PaidAt);
        Assert.Null(payment.RefundedAt);

        var saved = await QueryAsync(db => db.Payments.SingleAsync(p => p.TeamId == teamId));
        Assert.Equal(PaymentStatus.Completed, saved.Status);
        Assert.StartsWith("FAKE-CAPTURE-", saved.PayPalCaptureId, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Capture_Repeated_ReturnsSameState()
    {
        var (_, teamId) = await SetupAsync(entryFee: 50m);
        var orderId = await CreateOrderAsync(teamId);

        var first = await (await CaptureAsync(teamId, orderId)).Content.ReadFromJsonAsync<TeamPaymentResponse>();
        var second = await CaptureAsync(teamId, orderId);

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(first, await second.Content.ReadFromJsonAsync<TeamPaymentResponse>());
    }

    [Fact]
    public async Task Capture_SecondOrderAfterPayment_Gets409_AndIsNotCharged()
    {
        var (_, teamId) = await SetupAsync(entryFee: 50m);
        var firstOrder = await CreateOrderAsync(teamId);
        var secondOrder = await CreateOrderAsync(teamId);
        await CaptureAsync(teamId, firstOrder);

        var response = await CaptureAsync(teamId, secondOrder);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var second = await QueryAsync(db => db.Payments.SingleAsync(p => p.PayPalOrderId == secondOrder));
        Assert.Equal((PaymentStatus.Created, (string?)null), (second.Status, second.PayPalCaptureId));
    }

    [Fact]
    public async Task Capture_OrderOfAnotherTeam_Gets409()
    {
        var (_, teamId) = await SetupAsync(entryFee: 50m);
        var (_, otherTeamId) = await SetupAsync(entryFee: 50m);
        var otherOrder = await CreateOrderAsync(otherTeamId);

        var problem = await PostExpectingAsync(CaptureUrl(teamId), new CapturePaymentRequest(otherOrder), HttpStatusCode.Conflict);

        Assert.Equal("To zamówienie PayPal nie należy do tej drużyny.", problem.Detail);
    }

    [Fact]
    public async Task Capture_UnknownOrderAtPayPal_Gets502_AndPaymentStaysUnpaid()
    {
        var (_, teamId) = await SetupAsync(entryFee: 50m);
        // Płatność z zamówieniem, którego atrapa PayPala nie zna (np. wygasłe zamówienie)
        await ChangeAsync(db => db.Teams.Include(t => t.Payments).Single(t => t.Id == teamId).CreatePayment(5000, payPalOrderId: "WYGASLE"));
        AuthenticateAs(CaptainId);

        var problem = await PostExpectingAsync(CaptureUrl(teamId), new CapturePaymentRequest("WYGASLE"), HttpStatusCode.BadGateway);

        Assert.Equal("Płatność chwilowo niedostępna", problem.Title);
        Assert.Equal(PaymentStatus.Created, (await QueryAsync(db => db.Payments.SingleAsync(p => p.TeamId == teamId))).Status);
    }

    [Fact]
    public async Task Capture_FailedAttempt_Gets400()
    {
        var (_, teamId) = await SetupAsync(entryFee: 50m);
        await ChangeAsync(db => db.Teams.Include(t => t.Payments).Single(t => t.Id == teamId)
            .CreatePayment(5000, payPalOrderId: "NIEUDANE").MarkAsFailed());
        AuthenticateAs(CaptainId);

        var problem = await PostExpectingAsync(CaptureUrl(teamId), new CapturePaymentRequest("NIEUDANE"), HttpStatusCode.BadRequest);

        Assert.Contains("nie powiodła", problem.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Capture_AfterRejection_Gets400_AndIsNotCharged()
    {
        var (_, teamId) = await SetupAsync(entryFee: 50m);
        var orderId = await CreateOrderAsync(teamId);
        await ChangeAsync(db => db.Teams.Single(t => t.Id == teamId).Reject());

        var response = await CaptureAsync(teamId, orderId);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(PaymentStatus.Created, (await QueryAsync(db => db.Payments.SingleAsync(p => p.TeamId == teamId))).Status);
    }

    [Fact]
    public async Task Capture_OnlyCaptain()
    {
        var (_, teamId) = await SetupAsync(entryFee: 50m);
        var orderId = await CreateOrderAsync(teamId);

        foreach (var token in new[] { Token(OrganizerId), Token(Guid.NewGuid()), AdminToken() })
        {
            UseToken(token);
            var response = await Client.PostAsJsonAsync(CaptureUrl(teamId), new CapturePaymentRequest(orderId));
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        UseToken(null);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client.PostAsJsonAsync(CaptureUrl(teamId), new CapturePaymentRequest(orderId))).StatusCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public async Task Capture_WithoutOrderId_Gets400(string? orderId)
    {
        var (_, teamId) = await SetupAsync(entryFee: 50m);
        AuthenticateAs(CaptainId);

        var response = await Client.PostAsJsonAsync(CaptureUrl(teamId), new { orderId });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // --- Stan opłaty ---

    [Fact]
    public async Task PaymentState_VisibleToCaptainOrganizerAndAdmin_NotToOthers()
    {
        var (_, teamId) = await SetupAsync(entryFee: 50m);

        foreach (var token in new[] { Token(CaptainId), Token(OrganizerId), AdminToken() })
        {
            UseToken(token);
            var state = await Client.GetFromJsonAsync<TeamPaymentResponse>(PaymentUrl(teamId));
            Assert.Equal(new TeamPaymentResponse(TeamPaymentStatus.Unpaid, 50m, "PLN", null, null), state);
        }

        UseToken(Token(Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.Forbidden, (await Client.GetAsync(PaymentUrl(teamId))).StatusCode);
        UseToken(null);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client.GetAsync(PaymentUrl(teamId))).StatusCode);
        AuthenticateAs(CaptainId);
        Assert.Equal(HttpStatusCode.NotFound, (await Client.GetAsync(PaymentUrl(Guid.NewGuid()))).StatusCode);
    }

    [Fact]
    public async Task TeamResponses_ShowPaymentStatus()
    {
        var (tournamentId, teamId) = await SetupAsync(entryFee: 50m);
        var (freeTournamentId, freeTeamId) = await SetupAsync(entryFee: 0m);

        Assert.Equal(TeamPaymentStatus.Unpaid, (await GetTeamAsync(teamId)).PaymentStatus);
        Assert.Equal(TeamPaymentStatus.NotRequired, (await GetTeamAsync(freeTeamId)).PaymentStatus);

        await CaptureAsync(teamId, await CreateOrderAsync(teamId));

        Assert.Equal(TeamPaymentStatus.Paid, (await GetTeamAsync(teamId)).PaymentStatus);
        var list = await Client.GetFromJsonAsync<List<TeamResponse>>($"/api/v1/teams/tournament/{tournamentId}");
        Assert.Equal(TeamPaymentStatus.Paid, Assert.Single(list!).PaymentStatus);

        AuthenticateAs(CaptainId);
        var mine = await Client.GetFromJsonAsync<List<MyTeamResponse>>("/api/v1/me/teams");
        Assert.Equal(TeamPaymentStatus.Paid, mine!.Single(t => t.Id == teamId).PaymentStatus);
        Assert.Equal(TeamPaymentStatus.NotRequired, mine!.Single(t => t.Id == freeTeamId).PaymentStatus);
        Assert.NotEqual(tournamentId, freeTournamentId);
    }

    [Fact]
    public async Task TeamsOfUnknownTournament_ReturnsEmptyList()
    {
        var teams = await Client.GetFromJsonAsync<List<TeamResponse>>($"/api/v1/teams/tournament/{Guid.NewGuid()}");

        Assert.Empty(teams!);
    }

    // --- Akceptacja tylko opłaconych ---

    [Fact]
    public async Task Accept_UnpaidTeamInPaidTournament_Gets409()
    {
        var (_, teamId) = await SetupAsync(entryFee: 50m);
        AuthenticateAs(OrganizerId);

        var response = await Client.PatchAsync($"/api/v1/teams/{teamId}/accept", null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(TeamRegistrationStatus.Pending, (await GetTeamAsync(teamId)).Status);
    }

    [Fact]
    public async Task Accept_PaidTeam_Succeeds()
    {
        var (_, teamId) = await SetupAsync(entryFee: 50m);
        await CaptureAsync(teamId, await CreateOrderAsync(teamId));
        AuthenticateAs(OrganizerId);

        var response = await Client.PatchAsync($"/api/v1/teams/{teamId}/accept", null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var team = await response.Content.ReadFromJsonAsync<TeamResponse>();
        Assert.Equal((TeamRegistrationStatus.Accepted, TeamPaymentStatus.Paid), (team!.Status, team.PaymentStatus));
    }

    [Fact]
    public async Task Accept_InFreeTournament_StillWorksWithoutPayment()
    {
        var (_, teamId) = await SetupAsync(entryFee: 0m);
        AuthenticateAs(OrganizerId);

        var response = await Client.PatchAsync($"/api/v1/teams/{teamId}/accept", null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0, await CountPaymentsAsync(teamId));
    }

    private async Task<TeamResponse> GetTeamAsync(Guid teamId) =>
        (await Client.GetFromJsonAsync<TeamResponse>($"/api/v1/teams/{teamId}"))!;
}
