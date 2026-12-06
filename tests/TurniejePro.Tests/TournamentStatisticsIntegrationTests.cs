using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using TurniejePro.Api.Auth;
using TurniejePro.Contracts.Matches;
using TurniejePro.Contracts.Statistics;
using TurniejePro.Contracts.Teams;
using TurniejePro.Contracts.Tournaments;
using Xunit;

namespace TurniejePro.Tests;

public class TournamentStatisticsIntegrationTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly HttpClient _client;
    private readonly ITokenService _tokenService;

    public TournamentStatisticsIntegrationTests(CustomWebApplicationFactory factory)
    {
        _client = factory.CreateClient();

        var scope = factory.Services.CreateScope();
        _tokenService = scope.ServiceProvider.GetRequiredService<ITokenService>();
    }

    private readonly Guid _organizerId = Guid.NewGuid();

    private void AuthenticateAs(Guid userId)
    {
        var token = _tokenService.CreateToken(userId, "user@example.com", new[] { Roles.User }).AccessToken;
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    private async Task<TournamentDetailsResponse> CreateLeagueAsync()
    {
        AuthenticateAs(_organizerId);
        var response = await _client.PostAsJsonAsync("/api/v1/tournaments", new CreateTournamentRequest(
            Name: $"Statystyki {Guid.NewGuid():N}"[..20],
            Discipline: "football",
            Format: TournamentFormat.League,
            StartsAt: DateTimeOffset.UtcNow.AddDays(7),
            MaxTeams: 8));
        return (await response.Content.ReadFromJsonAsync<TournamentDetailsResponse>())!;
    }

    // Kapitan zgłasza drużynę, organizator ją akceptuje
    private async Task<TeamResponse> RegisterAndAcceptAsync(Guid tournamentId, string name)
    {
        AuthenticateAs(Guid.NewGuid());
        var registered = await _client.PostAsJsonAsync("/api/v1/teams", new CreateTeamRequest(
            TournamentId: tournamentId,
            Name: name,
            ContactEmail: null,
            Players: [new("Jan Testowy", null)]));
        var team = (await registered.Content.ReadFromJsonAsync<TeamResponse>())!;

        AuthenticateAs(_organizerId);
        await _client.PatchAsync($"/api/v1/teams/{team.Id}/accept", null);
        return team;
    }

    [Fact]
    public async Task GetStatistics_ForUnknownTournament_Returns404()
    {
        _client.DefaultRequestHeaders.Authorization = null;

        var response = await _client.GetAsync($"/api/v1/tournaments/{Guid.NewGuid()}/statistics");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task GetStatistics_WithoutAcceptedTeams_ReturnsEmptyList()
    {
        var tournament = await CreateLeagueAsync();
        _client.DefaultRequestHeaders.Authorization = null;

        var response = await _client.GetAsync($"/api/v1/tournaments/{tournament.Id}/statistics");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var statistics = await response.Content.ReadFromJsonAsync<List<TeamStatisticsResponse>>();
        Assert.Empty(statistics!);
    }

    [Fact]
    public async Task GetStatistics_AfterResult_CountsWinAndLossAndLeavesUnplayedAtZero()
    {
        var tournament = await CreateLeagueAsync();
        await RegisterAndAcceptAsync(tournament.Id, "Statystyki Alfa");
        await RegisterAndAcceptAsync(tournament.Id, "Statystyki Beta");
        var third = await RegisterAndAcceptAsync(tournament.Id, "Statystyki Gamma");

        AuthenticateAs(_organizerId);
        var generated = await _client.PostAsJsonAsync($"/api/v1/tournaments/{tournament.Id}/schedule", (object?)null);
        var schedule = (await generated.Content.ReadFromJsonAsync<ScheduleResponse>())!;
        var match = schedule.Rounds.SelectMany(r => r.Matches).First(m => m.HomeTeam is not null && m.AwayTeam is not null);

        var resultResponse = await _client.PutAsJsonAsync(
            $"/api/v1/tournaments/{tournament.Id}/matches/{match.Id}/result",
            new UpdateMatchResultRequest(2, 1));
        Assert.Equal(HttpStatusCode.OK, resultResponse.StatusCode);

        _client.DefaultRequestHeaders.Authorization = null;
        var response = await _client.GetAsync($"/api/v1/tournaments/{tournament.Id}/statistics");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var statistics = (await response.Content.ReadFromJsonAsync<List<TeamStatisticsResponse>>())!;
        Assert.Equal(3, statistics.Count);

        var winner = statistics.Single(s => s.TeamId == match.HomeTeam!.Id);
        Assert.Equal(1, winner.Played);
        Assert.Equal(1, winner.Won);
        Assert.Equal(2, winner.GoalsFor);
        Assert.Equal(1, winner.GoalsAgainst);
        Assert.Equal(1, winner.GoalDifference);
        Assert.Equal(3, winner.Points);
        Assert.Equal(100.0, winner.WinPercentage);
        Assert.Equal(new[] { MatchOutcome.Win }, winner.Form);

        var loser = statistics.Single(s => s.TeamId == match.AwayTeam!.Id);
        Assert.Equal(1, loser.Lost);
        Assert.Equal(0, loser.Points);
        Assert.Equal(new[] { MatchOutcome.Loss }, loser.Form);

        // Drużyna bez rozegranego meczu ma zera i brak procentów, nie „0%”
        var unplayed = statistics.Single(s => s.TeamId == third.Id);
        Assert.Equal(0, unplayed.Played);
        Assert.Null(unplayed.WinPercentage);
        Assert.Null(unplayed.AverageGoalsFor);
        Assert.Empty(unplayed.Form);
    }
}
