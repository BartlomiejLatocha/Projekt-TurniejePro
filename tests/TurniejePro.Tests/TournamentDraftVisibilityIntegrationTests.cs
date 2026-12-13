using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using TurniejePro.Api.Auth;
using TurniejePro.Contracts.Common;
using TurniejePro.Contracts.Tournaments;
using TurniejePro.Data;
using TurniejePro.Domain;
using DomainFormat = TurniejePro.Domain.Enums.TournamentFormat;

namespace TurniejePro.Tests;

/// <summary>
/// Szkice turniejów są widoczne tylko dla organizatora i administratora (KAN-349):
/// nie trafiają na publiczną listę ani do wyszukiwarki, a szczegóły po ID zwracają 404 osobom postronnym.
/// </summary>
public class TournamentDraftVisibilityIntegrationTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory;
    private readonly HttpClient _client;
    private readonly ITokenService _tokenService;
    private readonly string _tag = Guid.NewGuid().ToString("N")[..6];

    public TournamentDraftVisibilityIntegrationTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        _tokenService = scope.ServiceProvider.GetRequiredService<ITokenService>();
    }

    [Fact]
    public async Task GetAll_Anonymous_ExcludesDraftTournaments_AndShowsPublished()
    {
        var organizerId = Guid.NewGuid();
        var draftId = await SeedTournamentAsync($"Szkic {_tag}", organizerId, openRegistration: false);
        var openId = await SeedTournamentAsync($"Otwarty {_tag}", organizerId, openRegistration: true);

        _client.DefaultRequestHeaders.Authorization = null;
        var page = await _client.GetFromJsonAsync<PagedResponse<TournamentResponse>>(
            $"/api/v1/tournaments?pageSize=100&search={_tag}");

        Assert.NotNull(page);
        Assert.DoesNotContain(page.Items, t => t.Id == draftId);
        Assert.Contains(page.Items, t => t.Id == openId);
    }

    [Fact]
    public async Task GetAll_EvenAsOrganizerOrAdmin_ExcludesDraftTournamentsFromPublicCatalog()
    {
        var organizerId = Guid.NewGuid();
        var draftId = await SeedTournamentAsync($"PrywatnySzkic {_tag}", organizerId, openRegistration: false);

        foreach (var token in new[] { TokenFor(organizerId, Roles.User), TokenFor(Guid.NewGuid(), Roles.Admin) })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/tournaments?pageSize=100&search={_tag}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            using var response = await _client.SendAsync(request);
            response.EnsureSuccessStatusCode();
            var page = await response.Content.ReadFromJsonAsync<PagedResponse<TournamentResponse>>();
            Assert.NotNull(page);
            Assert.DoesNotContain(page.Items, t => t.Id == draftId);
        }
    }

    [Fact]
    public async Task GetById_Draft_Anonymous_Returns404()
    {
        var draftId = await SeedTournamentAsync($"TajnySzkic {_tag}", Guid.NewGuid(), openRegistration: false);

        _client.DefaultRequestHeaders.Authorization = null;
        using var response = await _client.GetAsync($"/api/v1/tournaments/{draftId}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task GetById_Draft_LoggedInStranger_Returns404()
    {
        var draftId = await SeedTournamentAsync($"CudzySzkic {_tag}", Guid.NewGuid(), openRegistration: false);

        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/tournaments/{draftId}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TokenFor(Guid.NewGuid(), Roles.User));
        using var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task GetById_Draft_Organizer_Returns200()
    {
        var organizerId = Guid.NewGuid();
        var draftId = await SeedTournamentAsync($"MojSzkic {_tag}", organizerId, openRegistration: false);

        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/tournaments/{draftId}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TokenFor(organizerId, Roles.User));
        using var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var details = await response.Content.ReadFromJsonAsync<TournamentDetailsResponse>();
        Assert.NotNull(details);
        Assert.Equal(draftId, details.Id);
        Assert.Equal(TournamentStatus.Draft, details.Status);
    }

    [Fact]
    public async Task GetById_Draft_Admin_Returns200()
    {
        var draftId = await SeedTournamentAsync($"AdminSzkic {_tag}", Guid.NewGuid(), openRegistration: false);

        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/tournaments/{draftId}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TokenFor(Guid.NewGuid(), Roles.Admin));
        using var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task GetById_AfterOpenRegistration_Anonymous_Returns200()
    {
        var organizerId = Guid.NewGuid();
        var tournamentId = await SeedTournamentAsync($"Opublikowany {_tag}", organizerId, openRegistration: false);

        using (var openRequest = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/tournaments/{tournamentId}/open-registration"))
        {
            openRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TokenFor(organizerId, Roles.User));
            using var openResponse = await _client.SendAsync(openRequest);
            Assert.Equal(HttpStatusCode.OK, openResponse.StatusCode);
        }

        _client.DefaultRequestHeaders.Authorization = null;
        using var getResponse = await _client.GetAsync($"/api/v1/tournaments/{tournamentId}");

        Assert.Equal(HttpStatusCode.OK, getResponse.StatusCode);
    }

    private string TokenFor(Guid userId, string role) =>
        _tokenService.CreateToken(userId, $"{userId}@example.com", [role]).AccessToken;

    private async Task<Guid> SeedTournamentAsync(string name, Guid organizerId, bool openRegistration)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TurniejeProDbContext>();

        var tournament = new Tournament(
            name,
            "football",
            DomainFormat.League,
            DateTimeOffset.UtcNow.AddDays(10),
            8,
            organizerId);

        if (openRegistration)
        {
            tournament.OpenRegistration();
        }

        db.Tournaments.Add(tournament);
        await db.SaveChangesAsync();
        return tournament.Id;
    }
}
