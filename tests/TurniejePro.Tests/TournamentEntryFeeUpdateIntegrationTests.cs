using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using TurniejePro.Api.Auth;
using TurniejePro.Contracts.Tournaments;
using Xunit;

namespace TurniejePro.Tests;

public class TournamentEntryFeeUpdateIntegrationTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly HttpClient _client;
    private readonly ITokenService _tokenService;

    public TournamentEntryFeeUpdateIntegrationTests(CustomWebApplicationFactory factory)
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

    private async Task<TournamentDetailsResponse> CreateFreeTournamentAsync()
    {
        AuthenticateAs(_organizerId);
        var response = await _client.PostAsJsonAsync("/api/v1/tournaments", new CreateTournamentRequest(
            Name: $"Wpisowe {Guid.NewGuid():N}"[..16],
            Discipline: "chess",
            Format: TournamentFormat.Cup,
            StartsAt: DateTimeOffset.UtcNow.AddDays(7),
            MaxTeams: 8));
        return (await response.Content.ReadFromJsonAsync<TournamentDetailsResponse>())!;
    }

    [Fact]
    public async Task Update_EntryFeeInDraft_IsSavedAndShownInDetails()
    {
        var tournament = await CreateFreeTournamentAsync();

        var update = await _client.PutAsJsonAsync($"/api/v1/tournaments/{tournament.Id}", new
        {
            name = tournament.Name,
            discipline = tournament.Discipline,
            format = "Cup",
            startsAt = tournament.StartsAt,
            maxTeams = tournament.MaxTeams,
            entryFee = 12.5m,
            entryFeeCurrency = "PLN"
        });

        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        var details = await _client.GetFromJsonAsync<TournamentDetailsResponse>($"/api/v1/tournaments/{tournament.Id}");
        Assert.Equal(12.5m, details!.EntryFee);
        Assert.Equal("PLN", details.EntryFeeCurrency);
    }

    [Fact]
    public async Task Update_EntryFeeAfterRegistrationOpened_Returns400()
    {
        var tournament = await CreateFreeTournamentAsync();
        await _client.PatchAsync($"/api/v1/tournaments/{tournament.Id}/open-registration", null);

        var update = await _client.PutAsJsonAsync($"/api/v1/tournaments/{tournament.Id}", new
        {
            name = tournament.Name,
            discipline = tournament.Discipline,
            format = "Cup",
            startsAt = tournament.StartsAt,
            maxTeams = tournament.MaxTeams,
            entryFee = 5m,
            entryFeeCurrency = "PLN"
        });

        Assert.Equal(HttpStatusCode.BadRequest, update.StatusCode);
    }
}
