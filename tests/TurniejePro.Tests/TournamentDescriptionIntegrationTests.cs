using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using TurniejePro.Api.Auth;
using TurniejePro.Contracts.Tournaments;
using TurniejePro.Data;
using DomainFormat = TurniejePro.Domain.Enums.TournamentFormat;
using Tournament = TurniejePro.Domain.Tournament;
using Team = TurniejePro.Domain.Team;
using Match = TurniejePro.Domain.Match;

namespace TurniejePro.Tests;

/// <summary>
/// Opis turnieju przez API: podanie przy tworzeniu, zmiana i usunięcie przy edycji, zasady statusów i walidacja długości.
/// </summary>
public class TournamentDescriptionIntegrationTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory;
    private readonly HttpClient _client;
    private readonly ITokenService _tokenService;
    private readonly Guid _ownerId = Guid.NewGuid();

    public TournamentDescriptionIntegrationTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        _tokenService = scope.ServiceProvider.GetRequiredService<ITokenService>();
    }

    [Fact]
    public async Task Create_WithDescription_ReturnsItInDetails()
    {
        var created = await CreateAsync("Hala MOSiR, start o 10:00.\r\nNagrody: puchary.");

        Assert.Equal("Hala MOSiR, start o 10:00.\nNagrody: puchary.", created.Description);

        using var get = Authorized(HttpMethod.Get, $"/api/v1/tournaments/{created.Id}", Owner);
        using var getResponse = await _client.SendAsync(get);
        getResponse.EnsureSuccessStatusCode();
        var details = await getResponse.Content.ReadFromJsonAsync<TournamentDetailsResponse>();
        Assert.Equal(created.Description, details!.Description);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \n  ")]
    public async Task Create_WithoutDescription_ReturnsNull(string? description)
    {
        var created = await CreateAsync(description);

        Assert.Null(created.Description);
    }

    [Fact]
    public async Task Create_WithTooLongDescription_Returns400()
    {
        using var message = Authorized(HttpMethod.Post, "/api/v1/tournaments", Owner);
        message.Content = JsonContent.Create(NewTournament(new string('a', 2001)));

        var response = await _client.SendAsync(message);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Update_InRegistration_ChangesDescription_AndNullKeepsIt()
    {
        var created = await CreateAsync("Stary opis");
        await SendAsync(HttpMethod.Patch, $"/api/v1/tournaments/{created.Id}/open-registration", Owner);

        var changed = await PutAsync(created, Owner, "Nowy opis");
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Equal("Nowy opis", Load(created.Id).Description);

        // Klient bez pola opisu (null) nie kasuje opisu
        var withoutField = await PutAsync(created, Owner, null);
        Assert.Equal(HttpStatusCode.OK, withoutField.StatusCode);
        Assert.Equal("Nowy opis", Load(created.Id).Description);
    }

    [Fact]
    public async Task Update_WithEmptyDescription_RemovesIt()
    {
        var created = await CreateAsync("Opis do usunięcia");

        var response = await PutAsync(created, Owner, "");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<TournamentDetailsResponse>();
        Assert.Null(body!.Description);
        Assert.Null(Load(created.Id).Description);
    }

    [Fact]
    public async Task Update_InProgress_OwnerCanChangeDescription()
    {
        var (id, startsAt) = await SeedStartedAsync(finished: false);

        var response = await PutAsync(id, startsAt, Owner, "Zmiana godziny finału na 18:00");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Zmiana godziny finału na 18:00", Load(id).Description);
    }

    [Fact]
    public async Task Update_Finished_OwnerGets400_AdminCanChange()
    {
        var (id, startsAt) = await SeedStartedAsync(finished: true);

        var asOwner = await PutAsync(id, startsAt, Owner, "Podsumowanie turnieju");
        Assert.Equal(HttpStatusCode.BadRequest, asOwner.StatusCode);
        Assert.Null(Load(id).Description);

        var asAdmin = await PutAsync(id, startsAt, Admin, "Podsumowanie turnieju");
        Assert.Equal(HttpStatusCode.OK, asAdmin.StatusCode);
        Assert.Equal("Podsumowanie turnieju", Load(id).Description);
    }

    [Fact]
    public async Task Update_ByOtherUser_Returns403()
    {
        var created = await CreateAsync("Opis");
        var stranger = _tokenService.CreateToken(Guid.NewGuid(), "obcy@example.com", [Roles.User]).AccessToken;

        var response = await PutAsync(created, stranger, "Podmieniony opis");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("Opis", Load(created.Id).Description);
    }

    [Fact]
    public async Task Update_WithTooLongDescription_Returns400()
    {
        var created = await CreateAsync("Opis");

        var response = await PutAsync(created, Owner, new string('a', 2001));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("Opis", Load(created.Id).Description);
    }

    [Fact]
    public async Task Description_IsReturnedAsPlainText_WithoutChanges()
    {
        const string html = "<script>alert('x')</script> & <b>pogrubienie</b>";
        var created = await CreateAsync(html);

        Assert.Equal(html, created.Description);
    }

    // --- Pomocnicze ---

    private string Owner => _tokenService.CreateToken(_ownerId, "owner@example.com", [Roles.User]).AccessToken;

    private string Admin => _tokenService.CreateToken(Guid.NewGuid(), "admin@example.com", [Roles.Admin]).AccessToken;

    private static CreateTournamentRequest NewTournament(string? description) =>
        new("Turniej z opisem", "football", TournamentFormat.League, DateTimeOffset.UtcNow.AddDays(14), 8, Description: description);

    private async Task<TournamentDetailsResponse> CreateAsync(string? description)
    {
        using var message = Authorized(HttpMethod.Post, "/api/v1/tournaments", Owner);
        message.Content = JsonContent.Create(NewTournament(description));
        var response = await _client.SendAsync(message);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TournamentDetailsResponse>())!;
    }

    private Task<HttpResponseMessage> PutAsync(TournamentDetailsResponse t, string token, string? description) =>
        PutAsync(t.Id, t.StartsAt, token, description, t.Name, t.MaxTeams);

    private async Task<HttpResponseMessage> PutAsync(Guid id, DateTimeOffset startsAt, string token, string? description,
        string name = "Turniej", int maxTeams = 8)
    {
        using var message = Authorized(HttpMethod.Put, $"/api/v1/tournaments/{id}", token);
        message.Content = JsonContent.Create(
            new UpdateTournamentRequest(name, "football", TournamentFormat.League, startsAt, maxTeams, Description: description));
        return await _client.SendAsync(message);
    }

    private async Task SendAsync(HttpMethod method, string url, string token)
    {
        using var message = Authorized(method, url, token);
        var response = await _client.SendAsync(message);
        response.EnsureSuccessStatusCode();
    }

    private static HttpRequestMessage Authorized(HttpMethod method, string url, string token)
    {
        var message = new HttpRequestMessage(method, url);
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return message;
    }

    private async Task<(Guid Id, DateTimeOffset StartsAt)> SeedStartedAsync(bool finished)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TurniejeProDbContext>();

        var tournament = new Tournament("Turniej", "football", DomainFormat.League, DateTimeOffset.UtcNow.AddDays(14), 8, _ownerId);
        var home = new Team("Gospodarze", tournament.Id);
        var away = new Team("Goście", tournament.Id);
        home.Accept();
        away.Accept();
        tournament.Teams.Add(home);
        tournament.Teams.Add(away);
        db.Tournaments.Add(tournament);

        var match = new Match(tournament.Id, 1, 1, home.Id, away.Id);
        db.Matches.Add(match);
        tournament.Start();

        if (finished)
        {
            match.SetResult(2, 1);
            tournament.CompleteIfAllMatchesFinished([match]);
        }

        await db.SaveChangesAsync();
        return (tournament.Id, tournament.StartsAt);
    }

    private Tournament Load(Guid id)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TurniejeProDbContext>();
        return db.Tournaments.Find(id)!;
    }
}
