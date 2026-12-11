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

namespace TurniejePro.Tests;

/// <summary>
/// Wspólne przygotowanie testów płatności przez HTTP (tryb <c>Fake</c>): organizator z turniejem, kapitan
/// ze zgłoszoną drużyną, opłata wpisowa ustawiona w bazie i pomocnicze wywołania endpointów płatności.
/// </summary>
public abstract class PaymentIntegrationTestsBase : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory;

    protected PaymentIntegrationTestsBase(CustomWebApplicationFactory factory)
    {
        _factory = factory;
        Client = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        TokenService = scope.ServiceProvider.GetRequiredService<ITokenService>();
    }

    protected HttpClient Client { get; }

    protected ITokenService TokenService { get; }

    protected Guid OrganizerId { get; } = Guid.NewGuid();

    protected Guid CaptainId { get; } = Guid.NewGuid();

    protected static string OrderUrl(Guid teamId) => $"/api/v1/teams/{teamId}/payment/order";

    protected static string CaptureUrl(Guid teamId) => $"/api/v1/teams/{teamId}/payment/capture";

    protected static string PaymentUrl(Guid teamId) => $"/api/v1/teams/{teamId}/payment";

    protected string Token(Guid userId) => TokenService.CreateToken(userId, "user@example.com", [Roles.User]).AccessToken;

    protected string AdminToken() => TokenService.CreateToken(Guid.NewGuid(), "admin@example.com", [Roles.Admin]).AccessToken;

    protected void AuthenticateAs(Guid userId) => UseToken(Token(userId));

    protected void UseToken(string? token) =>
        Client.DefaultRequestHeaders.Authorization = token is null ? null : new AuthenticationHeaderValue("Bearer", token);

    protected Task<ProblemDetails> PostExpectingAsync(Guid teamId, HttpStatusCode expected) =>
        PostExpectingAsync(OrderUrl(teamId), body: null, expected);

    protected async Task<ProblemDetails> PostExpectingAsync(string url, object? body, HttpStatusCode expected)
    {
        var response = body is null ? await Client.PostAsync(url, null) : await Client.PostAsJsonAsync(url, body);
        Assert.Equal(expected, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ProblemDetails>())!;
    }

    /// <summary>Kapitan tworzy zamówienie (atrapa od razu je „zatwierdza”) i zwraca jego identyfikator.</summary>
    protected async Task<string> CreateOrderAsync(Guid teamId)
    {
        AuthenticateAs(CaptainId);
        var response = await Client.PostAsync(OrderUrl(teamId), null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<PaymentOrderResponse>())!.OrderId;
    }

    protected async Task<HttpResponseMessage> CaptureAsync(Guid teamId, string orderId)
    {
        AuthenticateAs(CaptainId);
        return await Client.PostAsJsonAsync(CaptureUrl(teamId), new CapturePaymentRequest(orderId));
    }

    // Organizator tworzy turniej przez API, opłatę ustawiamy w bazie (pole w API dochodzi w KAN-297), kapitan zgłasza drużynę
    protected async Task<(Guid TournamentId, Guid TeamId)> SetupAsync(decimal entryFee)
    {
        AuthenticateAs(OrganizerId);
        var tournamentResponse = await Client.PostAsJsonAsync("/api/v1/tournaments", new CreateTournamentRequest(
            Name: $"Płatny {Guid.NewGuid():N}"[..20],
            Discipline: "volleyball",
            Format: TournamentFormat.Cup,
            StartsAt: DateTimeOffset.UtcNow.AddDays(7),
            MaxTeams: 8));
        var tournament = await tournamentResponse.Content.ReadFromJsonAsync<TournamentDetailsResponse>();

        await ChangeAsync(db => db.Tournaments.Single(t => t.Id == tournament!.Id).UpdateEntryFee(entryFee, asAdmin: true));

        AuthenticateAs(CaptainId);
        var teamResponse = await Client.PostAsJsonAsync("/api/v1/teams", new CreateTeamRequest(
            TournamentId: tournament!.Id,
            Name: $"Orły {Guid.NewGuid():N}"[..12],
            ContactEmail: "kapitan@example.com",
            Players: TeamTestData.OnePlayer()));
        Assert.Equal(HttpStatusCode.Created, teamResponse.StatusCode);
        var team = await teamResponse.Content.ReadFromJsonAsync<TeamResponse>();

        return (tournament.Id, team!.Id);
    }

    /// <summary>Zgłasza kolejną drużynę z nowym kapitanem; nazwa domyślnie losowa.</summary>
    protected async Task<(Guid TeamId, Guid CaptainId)> AddTeamAsync(Guid tournamentId, string? name = null)
    {
        var captainId = Guid.NewGuid();
        AuthenticateAs(captainId);
        var response = await Client.PostAsJsonAsync("/api/v1/teams", new CreateTeamRequest(
            TournamentId: tournamentId,
            Name: name ?? $"Drużyna {Guid.NewGuid():N}"[..16],
            ContactEmail: null,
            Players: TeamTestData.OnePlayer()));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return ((await response.Content.ReadFromJsonAsync<TeamResponse>())!.Id, captainId);
    }

    /// <summary>Kapitan opłaca wpisowe przez atrapę PayPala (zamówienie i potwierdzenie).</summary>
    protected async Task PayAsync(Guid teamId, Guid captainId)
    {
        AuthenticateAs(captainId);
        var order = await (await Client.PostAsync(OrderUrl(teamId), null)).Content.ReadFromJsonAsync<PaymentOrderResponse>();
        var capture = await Client.PostAsJsonAsync(CaptureUrl(teamId), new CapturePaymentRequest(order!.OrderId));
        Assert.Equal(HttpStatusCode.OK, capture.StatusCode);
    }

    protected async Task ChangeAsync(Action<TurniejeProDbContext> change)
    {
        await using var db = Db(out var scope);
        using (scope)
        {
            change(db);
            await db.SaveChangesAsync();
        }
    }

    protected async Task<T> QueryAsync<T>(Func<TurniejeProDbContext, Task<T>> query)
    {
        await using var db = Db(out var scope);
        using (scope)
        {
            return await query(db);
        }
    }

    protected TurniejeProDbContext Db(out IServiceScope scope)
    {
        scope = _factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<TurniejeProDbContext>();
    }

    protected Task<int> CountPaymentsAsync(Guid teamId) => QueryAsync(db => db.Payments.CountAsync(p => p.TeamId == teamId));
}
