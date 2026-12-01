using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using TurniejePro.Api.Auth;
using TurniejePro.Contracts.Teams;
using TurniejePro.Contracts.Tournaments;
using Xunit;

namespace TurniejePro.Tests;

public class TournamentPlayerLimitIntegrationTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly HttpClient _client;
    private readonly ITokenService _tokenService;

    public TournamentPlayerLimitIntegrationTests(CustomWebApplicationFactory factory)
    {
        _client = factory.CreateClient();

        var scope = factory.Services.CreateScope();
        _tokenService = scope.ServiceProvider.GetRequiredService<ITokenService>();
    }

    private readonly Guid _organizerId = Guid.NewGuid();
    private readonly Guid _captainId = Guid.NewGuid();

    private void AuthenticateAs(Guid userId)
    {
        var token = _tokenService.CreateToken(userId, "user@example.com", new[] { Roles.User }).AccessToken;
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    private sealed record PlayerDto(string FullName, int? JerseyNumber);

    private static List<PlayerDto> Players(int count) =>
        Enumerable.Range(1, count).Select(i => new PlayerDto($"Zawodnik {i}", null)).ToList();

    // Organizator ustawia zakres zawodników w turnieju (3–5)
    private async Task<Guid> CreateTournamentWithLimitsAsync()
    {
        AuthenticateAs(_organizerId);
        var response = await _client.PostAsJsonAsync("/api/v1/tournaments", new CreateTournamentRequest(
            Name: $"Limit {Guid.NewGuid():N}"[..16],
            Discipline: "volleyball",
            Format: TournamentFormat.Cup,
            StartsAt: DateTimeOffset.UtcNow.AddDays(7),
            MaxTeams: 8,
            ScoringRules: null,
            MinPlayersPerTeam: 3,
            MaxPlayersPerTeam: 5));
        var tournament = await response.Content.ReadFromJsonAsync<TournamentDetailsResponse>();
        Assert.Equal(3, tournament!.MinPlayersPerTeam);
        Assert.Equal(5, tournament.MaxPlayersPerTeam);
        return tournament.Id;
    }

    private async Task<HttpResponseMessage> RegisterAsync(Guid tournamentId, int playerCount)
    {
        AuthenticateAs(_captainId);
        return await _client.PostAsJsonAsync("/api/v1/teams", new CreateTeamRequest(
            TournamentId: tournamentId,
            Name: $"Druzyna {Guid.NewGuid():N}"[..16],
            ContactEmail: null,
            Players: Players(playerCount).Select(p => new CreatePlayerRequest(p.FullName, p.JerseyNumber)).ToList()));
    }

    [Fact]
    public async Task Register_BelowOrganizerMinimum_Returns400()
    {
        var tournamentId = await CreateTournamentWithLimitsAsync();

        var response = await RegisterAsync(tournamentId, 2);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Register_WithinOrganizerLimits_Returns201()
    {
        var tournamentId = await CreateTournamentWithLimitsAsync();

        var response = await RegisterAsync(tournamentId, 3);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task Register_AboveOrganizerMaximum_Returns400()
    {
        var tournamentId = await CreateTournamentWithLimitsAsync();

        var response = await RegisterAsync(tournamentId, 6);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Update_TeamToOrganizerLimits_EnforcesTheTournamentRange()
    {
        var tournamentId = await CreateTournamentWithLimitsAsync();
        var created = await RegisterAsync(tournamentId, 4);
        var team = await created.Content.ReadFromJsonAsync<TeamResponse>();

        AuthenticateAs(_captainId);
        var tooMany = await _client.PutAsJsonAsync($"/api/v1/teams/{team!.Id}", new
        {
            name = "Za duza",
            contactEmail = (string?)null,
            players = Players(6)
        });

        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
    }
}
