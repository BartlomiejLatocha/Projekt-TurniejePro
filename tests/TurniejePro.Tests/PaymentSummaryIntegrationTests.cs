using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using TurniejePro.Contracts.Payments;
using TurniejePro.Contracts.Teams;

namespace TurniejePro.Tests;

/// <summary>
/// <c>GET /api/v1/tournaments/{id}/payments/summary</c> w trybie <c>Fake</c>: prawdziwe zamówienia, pobrania i zwroty
/// przez API, a potem podsumowanie widziane przez organizatora.
/// </summary>
public class PaymentSummaryIntegrationTests(CustomWebApplicationFactory factory) : PaymentIntegrationTestsBase(factory)
{
    [Fact]
    public async Task Organizer_SeesPaidUnpaidAndRefunded()
    {
        var (tournamentId, paidTeam) = await SetupAsync(entryFee: 50m);
        await CaptureAsync(paidTeam, await CreateOrderAsync(paidTeam));
        await AddTeamAsync(tournamentId); // nieopłacona
        var (refundedTeam, refundedCaptain) = await AddTeamAsync(tournamentId);
        await PayAsync(refundedTeam, refundedCaptain);
        await ChangeStatusAsync(refundedTeam, "reject");
        await ChangeStatusAsync((await AddTeamAsync(tournamentId)).TeamId, "reject"); // odrzucona bez wpłaty: nie liczy się
        await ChangeStatusAsync(paidTeam, "accept");

        var summary = await GetSummaryAsync(tournamentId);

        Assert.Equal(new PaymentSummaryResponse(50m, 1, 1, 1, 50m, 50m, "PLN"), summary);
    }

    [Fact]
    public async Task RestoredTeamPaidAgain_IsPaid_AndRefundStaysInSum()
    {
        var (tournamentId, teamId) = await SetupAsync(entryFee: 40m);
        await CaptureAsync(teamId, await CreateOrderAsync(teamId));
        await ChangeStatusAsync(teamId, "reject");
        await ChangeStatusAsync(teamId, "accept"); // przywrócenie do oczekujących

        var restored = await GetSummaryAsync(tournamentId);
        await CaptureAsync(teamId, await CreateOrderAsync(teamId));
        var paidAgain = await GetSummaryAsync(tournamentId);

        Assert.Equal((0, 1, 0, 0m, 40m), (restored.PaidTeams, restored.UnpaidTeams, restored.RefundedTeams, restored.CollectedAmount, restored.RefundedAmount));
        Assert.Equal((1, 0, 0, 40m, 40m), (paidAgain.PaidTeams, paidAgain.UnpaidTeams, paidAgain.RefundedTeams, paidAgain.CollectedAmount, paidAgain.RefundedAmount));
    }

    [Fact]
    public async Task OrderWithoutCapture_IsNotCollected()
    {
        var (tournamentId, teamId) = await SetupAsync(entryFee: 50m);
        await CreateOrderAsync(teamId);

        var summary = await GetSummaryAsync(tournamentId);

        Assert.Equal((0, 1, 0m), (summary.PaidTeams, summary.UnpaidTeams, summary.CollectedAmount));
    }

    [Fact]
    public async Task FreeTournament_ReturnsZeros()
    {
        var (tournamentId, _) = await SetupAsync(entryFee: 0m);

        var summary = await GetSummaryAsync(tournamentId);

        Assert.Equal(new PaymentSummaryResponse(0m, 0, 0, 0, 0m, 0m, "PLN"), summary);
    }

    [Fact]
    public async Task Admin_CanReadSummary()
    {
        var (tournamentId, _) = await SetupAsync(entryFee: 50m);
        UseToken(AdminToken());

        var response = await Client.GetAsync(SummaryUrl(tournamentId));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Captain_AndOtherUser_Get403()
    {
        var (tournamentId, _) = await SetupAsync(entryFee: 50m);

        AuthenticateAs(CaptainId);
        var captain = await Client.GetAsync(SummaryUrl(tournamentId));
        AuthenticateAs(Guid.NewGuid());
        var stranger = await Client.GetAsync(SummaryUrl(tournamentId));

        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden), (captain.StatusCode, stranger.StatusCode));
    }

    [Fact]
    public async Task Anonymous_Gets401()
    {
        var (tournamentId, _) = await SetupAsync(entryFee: 50m);
        UseToken(null);

        var response = await Client.GetAsync(SummaryUrl(tournamentId));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task UnknownTournament_Gets404()
    {
        UseToken(AdminToken());

        var response = await Client.GetAsync(SummaryUrl(Guid.NewGuid()));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Json_HasCamelCaseFields_AndAmountsInZloty()
    {
        var (tournamentId, teamId) = await SetupAsync(entryFee: 12.5m);
        await CaptureAsync(teamId, await CreateOrderAsync(teamId));
        AuthenticateAs(OrganizerId);

        using var json = JsonDocument.Parse(await Client.GetStringAsync(SummaryUrl(tournamentId)));

        var root = json.RootElement;
        Assert.Equal(12.5m, root.GetProperty("entryFee").GetDecimal());
        Assert.Equal(12.5m, root.GetProperty("collectedAmount").GetDecimal());
        Assert.Equal(1, root.GetProperty("paidTeams").GetInt32());
        Assert.Equal("PLN", root.GetProperty("currency").GetString());
    }

    private static string SummaryUrl(Guid tournamentId) => $"/api/v1/tournaments/{tournamentId}/payments/summary";

    private async Task<PaymentSummaryResponse> GetSummaryAsync(Guid tournamentId)
    {
        AuthenticateAs(OrganizerId);
        var response = await Client.GetAsync(SummaryUrl(tournamentId));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<PaymentSummaryResponse>())!;
    }

    private async Task ChangeStatusAsync(Guid teamId, string action)
    {
        AuthenticateAs(OrganizerId);
        var response = await Client.PatchAsync($"/api/v1/teams/{teamId}/{action}", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // Kolejna drużyna z własnym kapitanem (CreateOrderAsync i CaptureAsync z klasy bazowej płacą jako CaptainId)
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
