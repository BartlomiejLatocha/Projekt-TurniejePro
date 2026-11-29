using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using TurniejePro.Api.Auth;
using TurniejePro.Contracts.Payments;
using PaymentStatus = TurniejePro.Domain.Enums.PaymentStatus;

namespace TurniejePro.Tests;

/// <summary>
/// <c>POST /api/v1/teams/{id}/payment/order</c> (KAN-299) w trybie <c>Fake</c>: uprawnienia (tylko kapitan),
/// kwota z turnieju, reguły (bezpłatny, rozpoczęty, odrzucony, już opłacony) i zapis płatności w bazie.
/// </summary>
public class PaymentOrderIntegrationTests(CustomWebApplicationFactory factory) : PaymentIntegrationTestsBase(factory)
{
    [Fact]
    public async Task Captain_GetsOrderForEntryFeeFromTournament()
    {
        var (tournamentId, teamId) = await SetupAsync(entryFee: 49.99m);

        AuthenticateAs(CaptainId);
        var response = await Client.PostAsync(OrderUrl(teamId), content: null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var order = await response.Content.ReadFromJsonAsync<PaymentOrderResponse>();
        Assert.StartsWith("FAKE-ORDER-", order!.OrderId, StringComparison.Ordinal);
        Assert.Equal(49.99m, order.Amount);
        Assert.Equal("PLN", order.Currency);

        await using var db = Db(out var scope);
        using (scope)
        {
            var payment = await db.Payments.SingleAsync(p => p.TeamId == teamId);
            Assert.Equal((4999, "PLN", PaymentStatus.Created, order.OrderId), (payment.Amount, payment.Currency, payment.Status, payment.PayPalOrderId));
            Assert.NotEqual(Guid.Empty, tournamentId);
        }
    }

    [Fact]
    public async Task RepeatedCall_CreatesNewAttempt_WithItsOwnOrder()
    {
        var (_, teamId) = await SetupAsync(entryFee: 50m);
        AuthenticateAs(CaptainId);

        var first = await (await Client.PostAsync(OrderUrl(teamId), null)).Content.ReadFromJsonAsync<PaymentOrderResponse>();
        var second = await (await Client.PostAsync(OrderUrl(teamId), null)).Content.ReadFromJsonAsync<PaymentOrderResponse>();

        Assert.NotEqual(first!.OrderId, second!.OrderId);
        await using var db = Db(out var scope);
        using (scope)
        {
            Assert.Equal(2, await db.Payments.CountAsync(p => p.TeamId == teamId && p.Status == PaymentStatus.Created));
        }
    }

    [Fact]
    public async Task Anonymous_Gets401()
    {
        var (_, teamId) = await SetupAsync(entryFee: 50m);
        Client.DefaultRequestHeaders.Authorization = null;

        var response = await Client.PostAsync(OrderUrl(teamId), null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Organizer_Stranger_AndAdmin_Get403()
    {
        var (_, teamId) = await SetupAsync(entryFee: 50m);

        foreach (var token in new[]
        {
            Token(OrganizerId),
            Token(Guid.NewGuid()),
            TokenService.CreateToken(Guid.NewGuid(), "admin@example.com", [Roles.Admin]).AccessToken
        })
        {
            Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var response = await Client.PostAsync(OrderUrl(teamId), null);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        await using var db = Db(out var scope);
        using (scope)
        {
            Assert.False(await db.Payments.AnyAsync(p => p.TeamId == teamId));
        }
    }

    [Fact]
    public async Task UnknownTeam_Gets404()
    {
        AuthenticateAs(CaptainId);

        var response = await Client.PostAsync(OrderUrl(Guid.NewGuid()), null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task FreeTournament_Gets400()
    {
        var (_, teamId) = await SetupAsync(entryFee: 0m);
        AuthenticateAs(CaptainId);

        var problem = await PostExpectingAsync(teamId, HttpStatusCode.BadRequest);

        Assert.Contains("bezpłatny", problem.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StartedTournament_Gets400()
    {
        var (tournamentId, teamId) = await SetupAsync(entryFee: 50m);
        await ChangeAsync(db => db.Tournaments.Single(t => t.Id == tournamentId).Start());
        AuthenticateAs(CaptainId);

        var problem = await PostExpectingAsync(teamId, HttpStatusCode.BadRequest);

        Assert.Contains("rozpoczął", problem.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RejectedTeam_Gets400()
    {
        var (_, teamId) = await SetupAsync(entryFee: 50m);
        await ChangeAsync(db => db.Teams.Single(t => t.Id == teamId).Reject());
        AuthenticateAs(CaptainId);

        var problem = await PostExpectingAsync(teamId, HttpStatusCode.BadRequest);

        Assert.Contains("odrzucone", problem.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AlreadyPaidTeam_Gets409()
    {
        var (_, teamId) = await SetupAsync(entryFee: 50m);
        await ChangeAsync(db =>
        {
            var team = db.Teams.Include(t => t.Payments).Single(t => t.Id == teamId);
            team.CreatePayment(5000).MarkAsCompleted("CAPTURE-1");
        });
        AuthenticateAs(CaptainId);

        var problem = await PostExpectingAsync(teamId, HttpStatusCode.Conflict);

        Assert.Equal("Zgłoszenie jest już opłacone.", problem.Detail);
    }
}
