using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using TurniejePro.Api.Auth;
using TurniejePro.Contracts.Tournaments;
using Xunit;

namespace TurniejePro.Tests;

public class TournamentEntryFeeIntegrationTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly HttpClient _client;
    private readonly ITokenService _tokenService;

    public TournamentEntryFeeIntegrationTests(CustomWebApplicationFactory factory)
    {
        _client = factory.CreateClient();

        var scope = factory.Services.CreateScope();
        _tokenService = scope.ServiceProvider.GetRequiredService<ITokenService>();
    }

    private void AuthenticateAs(Guid userId)
    {
        var token = _tokenService.CreateToken(userId, "user@example.com", new[] { Roles.User }).AccessToken;
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    private Task<HttpResponseMessage> CreateAsync(decimal entryFee, string currency = "PLN")
    {
        AuthenticateAs(Guid.NewGuid());
        return _client.PostAsJsonAsync("/api/v1/tournaments", new CreateTournamentRequest(
            Name: $"Platny {Guid.NewGuid():N}"[..16],
            Discipline: "chess",
            Format: TournamentFormat.Cup,
            StartsAt: DateTimeOffset.UtcNow.AddDays(7),
            MaxTeams: 8,
            ScoringRules: null,
            MinPlayersPerTeam: 1,
            MaxPlayersPerTeam: 30,
            EntryFee: entryFee,
            EntryFeeCurrency: currency));
    }

    [Fact]
    public async Task Create_WithEntryFee_Returns201()
    {
        var response = await CreateAsync(25.50m);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task Create_WithoutEntryFee_Returns201()
    {
        var response = await CreateAsync(0m);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task Create_WithNegativeEntryFee_Returns400()
    {
        var response = await CreateAsync(-5m);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Create_WithUnsupportedCurrency_Returns400()
    {
        var response = await CreateAsync(10m, "EUR");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
