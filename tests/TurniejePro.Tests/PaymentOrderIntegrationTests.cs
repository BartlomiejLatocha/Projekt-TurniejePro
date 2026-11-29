using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TurniejePro.Api.Auth;
using TurniejePro.Contracts.Payments;
using TurniejePro.Contracts.Teams;
using TurniejePro.Contracts.Tournaments;
using TurniejePro.Data;
using PaymentStatus = TurniejePro.Domain.Enums.PaymentStatus;

namespace TurniejePro.Tests;

/// <summary>
/// <c>POST /api/v1/teams/{id}/payment/order</c> (KAN-299) w trybie <c>Fake</c>: uprawnienia (tylko kapitan),
/// kwota z turnieju, reguły (bezpłatny, rozpoczęty, odrzucony, już opłacony) i zapis płatności w bazie.
/// </summary>
public class PaymentOrderIntegrationTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory;
    private readonly HttpClient _client;
    private readonly ITokenService _tokenService;
    private readonly Guid _organizerId = Guid.NewGuid();
    private readonly Guid _captainId = Guid.NewGuid();

    public PaymentOrderIntegrationTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        _tokenService = scope.ServiceProvider.GetRequiredService<ITokenService>();
    }

    [Fact]
    public async Task Captain_GetsOrderForEntryFeeFromTournament()
    {
        var (tournamentId, teamId) = await SetupAsync(entryFee: 49.99m);

        AuthenticateAs(_captainId);
        var response = await _client.PostAsync(OrderUrl(teamId), content: null);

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
        AuthenticateAs(_captainId);

        var first = await (await _client.PostAsync(OrderUrl(teamId), null)).Content.ReadFromJsonAsync<PaymentOrderResponse>();
        var second = await (await _client.PostAsync(OrderUrl(teamId), null)).Content.ReadFromJsonAsync<PaymentOrderResponse>();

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
        _client.DefaultRequestHeaders.Authorization = null;

        var response = await _client.PostAsync(OrderUrl(teamId), null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Organizer_Stranger_AndAdmin_Get403()
    {
        var (_, teamId) = await SetupAsync(entryFee: 50m);

        foreach (var token in new[]
        {
            Token(_organizerId),
            Token(Guid.NewGuid()),
            _tokenService.CreateToken(Guid.NewGuid(), "admin@example.com", [Roles.Admin]).AccessToken
        })
        {
            _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var response = await _client.PostAsync(OrderUrl(teamId), null);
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
        AuthenticateAs(_captainId);

        var response = await _client.PostAsync(OrderUrl(Guid.NewGuid()), null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task FreeTournament_Gets400()
    {
        var (_, teamId) = await SetupAsync(entryFee: 0m);
        AuthenticateAs(_captainId);

        var problem = await PostExpectingAsync(teamId, HttpStatusCode.BadRequest);

        Assert.Contains("bezpłatny", problem.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StartedTournament_Gets400()
    {
        var (tournamentId, teamId) = await SetupAsync(entryFee: 50m);
        await ChangeAsync(db => db.Tournaments.Single(t => t.Id == tournamentId).Start());
        AuthenticateAs(_captainId);

        var problem = await PostExpectingAsync(teamId, HttpStatusCode.BadRequest);

        Assert.Contains("rozpoczął", problem.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RejectedTeam_Gets400()
    {
        var (_, teamId) = await SetupAsync(entryFee: 50m);
        await ChangeAsync(db => db.Teams.Single(t => t.Id == teamId).Reject());
        AuthenticateAs(_captainId);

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
        AuthenticateAs(_captainId);

        var problem = await PostExpectingAsync(teamId, HttpStatusCode.Conflict);

        Assert.Equal("Zgłoszenie jest już opłacone.", problem.Detail);
    }

    // --- Pomocnicze ---

    private static string OrderUrl(Guid teamId) => $"/api/v1/teams/{teamId}/payment/order";

    private string Token(Guid userId) => _tokenService.CreateToken(userId, "user@example.com", [Roles.User]).AccessToken;

    private void AuthenticateAs(Guid userId) =>
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(userId));

    private async Task<ProblemDetails> PostExpectingAsync(Guid teamId, HttpStatusCode expected)
    {
        var response = await _client.PostAsync(OrderUrl(teamId), null);
        Assert.Equal(expected, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ProblemDetails>())!;
    }

    // Organizator tworzy turniej przez API, opłatę ustawiamy w bazie (pole w API dochodzi w KAN-297), kapitan zgłasza drużynę
    private async Task<(Guid TournamentId, Guid TeamId)> SetupAsync(decimal entryFee)
    {
        AuthenticateAs(_organizerId);
        var tournamentResponse = await _client.PostAsJsonAsync("/api/v1/tournaments", new CreateTournamentRequest(
            Name: $"Płatny {Guid.NewGuid():N}"[..20],
            Discipline: "volleyball",
            Format: TournamentFormat.Cup,
            StartsAt: DateTimeOffset.UtcNow.AddDays(7),
            MaxTeams: 8));
        var tournament = await tournamentResponse.Content.ReadFromJsonAsync<TournamentDetailsResponse>();

        await ChangeAsync(db => db.Tournaments.Single(t => t.Id == tournament!.Id).UpdateEntryFee(entryFee, asAdmin: true));

        AuthenticateAs(_captainId);
        var teamResponse = await _client.PostAsJsonAsync("/api/v1/teams", new CreateTeamRequest(
            TournamentId: tournament!.Id,
            Name: $"Orły {Guid.NewGuid():N}"[..12],
            ContactEmail: "kapitan@example.com",
            Players: TeamTestData.OnePlayer()));
        Assert.Equal(HttpStatusCode.Created, teamResponse.StatusCode);
        var team = await teamResponse.Content.ReadFromJsonAsync<TeamResponse>();

        return (tournament.Id, team!.Id);
    }

    private async Task ChangeAsync(Action<TurniejeProDbContext> change)
    {
        await using var db = Db(out var scope);
        using (scope)
        {
            change(db);
            await db.SaveChangesAsync();
        }
    }

    private TurniejeProDbContext Db(out IServiceScope scope)
    {
        scope = _factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<TurniejeProDbContext>();
    }
}
