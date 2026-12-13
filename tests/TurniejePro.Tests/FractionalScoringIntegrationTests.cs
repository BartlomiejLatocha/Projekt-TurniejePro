using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using TurniejePro.Api.Auth;
using TurniejePro.Contracts.Standings;
using TurniejePro.Contracts.Statistics;
using TurniejePro.Contracts.Tournaments;
using TurniejePro.Data;
using DomainFormat = TurniejePro.Domain.Enums.TournamentFormat;
using Match = TurniejePro.Domain.Match;
using ScoringRules = TurniejePro.Domain.ScoringRules;
using Team = TurniejePro.Domain.Team;
using Tournament = TurniejePro.Domain.Tournament;

namespace TurniejePro.Tests;

/// <summary>Punktacja ułamkowa przez API: zapis zasad, tabela, statystyki i eksport CSV z połówkami punktów.</summary>
public class FractionalScoringIntegrationTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory;
    private readonly HttpClient _client;
    private readonly ITokenService _tokenService;

    public FractionalScoringIntegrationTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        _tokenService = scope.ServiceProvider.GetRequiredService<ITokenService>();
    }

    [Fact]
    public async Task Create_WithHalfPointForDraw_SavesAndReturnsIt()
    {
        var (response, token) = await CreateWithTokenAsync(new ScoringRulesRequest(1, 0.5m, 0, true));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await response.Content.ReadFromJsonAsync<TournamentDetailsResponse>();
        Assert.Equal(new ScoringRulesRequest(1, 0.5m, 0, true), created!.ScoringRules);

        using var get = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/tournaments/{created.Id}");
        get.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var reloadedResponse = await _client.SendAsync(get);
        reloadedResponse.EnsureSuccessStatusCode();
        var reloaded = await reloadedResponse.Content.ReadFromJsonAsync<TournamentDetailsResponse>();
        Assert.Equal(0.5m, reloaded!.ScoringRules.PointsForDraw);
    }

    [Theory]
    [InlineData("0.555")]
    [InlineData("-0.5")]
    [InlineData("100")]
    public async Task Create_WithInvalidPoints_Returns400(string draw)
    {
        var response = await CreateAsync(new ScoringRulesRequest(1, decimal.Parse(draw, System.Globalization.CultureInfo.InvariantCulture), 0, true));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Standings_Statistics_AndCsv_ShowHalfPoints()
    {
        var tournamentId = await SeedChessTournamentWithDrawAsync();

        var standings = await _client.GetFromJsonAsync<StandingsResponse>($"/api/v1/tournaments/{tournamentId}/standings");
        Assert.All(standings!.Rows, row => Assert.Equal(0.5m, row.Points));

        var statistics = await _client.GetFromJsonAsync<List<TeamStatisticsResponse>>($"/api/v1/tournaments/{tournamentId}/statistics");
        Assert.All(statistics!, row => Assert.Equal(0.5m, row.Points));

        var csv = await _client.GetStringAsync($"/api/v1/tournaments/{tournamentId}/export/csv");
        Assert.Contains("0.5", csv, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Json_SendsPointsAsNumbers()
    {
        var tournamentId = await SeedChessTournamentWithDrawAsync();

        var json = await _client.GetStringAsync($"/api/v1/tournaments/{tournamentId}");

        Assert.Contains("\"pointsForDraw\":0.5", json, StringComparison.Ordinal);
    }

    private async Task<HttpResponseMessage> CreateAsync(ScoringRulesRequest scoring)
    {
        var (response, _) = await CreateWithTokenAsync(scoring);
        return response;
    }

    private async Task<(HttpResponseMessage Response, string Token)> CreateWithTokenAsync(ScoringRulesRequest scoring)
    {
        var token = _tokenService.CreateToken(Guid.NewGuid(), "org@example.com", [Roles.User]).AccessToken;
        using var message = new HttpRequestMessage(HttpMethod.Post, "/api/v1/tournaments")
        {
            Content = JsonContent.Create(new CreateTournamentRequest(
                "Turniej szachowy", "chess", TournamentFormat.League, DateTimeOffset.UtcNow.AddDays(7), 8, scoring))
        };
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return (await _client.SendAsync(message), token);
    }

    private async Task<Guid> SeedChessTournamentWithDrawAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TurniejeProDbContext>();

        var tournament = new Tournament("Szachy", "chess", DomainFormat.League, DateTimeOffset.UtcNow.AddDays(7), 8, Guid.NewGuid(),
            new ScoringRules(1, 0.5m, 0));
        var white = new Team("Białe", tournament.Id);
        var black = new Team("Czarne", tournament.Id);
        white.Accept();
        black.Accept();
        tournament.Teams.Add(white);
        tournament.Teams.Add(black);
        tournament.Start();
        db.Tournaments.Add(tournament);

        var match = new Match(tournament.Id, 1, 1, white.Id, black.Id);
        match.SetResult(1, 1);
        db.Matches.Add(match);
        await db.SaveChangesAsync();
        return tournament.Id;
    }
}
