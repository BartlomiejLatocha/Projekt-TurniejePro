using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Playwright;
using TurniejePro.Contracts.Auth;
using TurniejePro.Contracts.Matches;
using TurniejePro.Contracts.Teams;
using TurniejePro.Contracts.Tournaments;
using static Microsoft.Playwright.Assertions;

namespace TurniejePro.E2E;

/// <summary>
/// KAN-372: tabela ligi otwarta w drugiej karcie przeglądarki odświeża się na żywo, gdy organizator zapisze wynik
/// w pierwszej karcie (wpisuje go w panelu wyników w interfejsie, bez API). Druga karta nie jest przeładowywana.
/// Czas propagacji mierzy osobny test (KAN-326).
/// </summary>
[Trait("Category", "E2E")]
public sealed class LiveStandingsSecondTabTests : IClassFixture<TurniejeProAppFixture>
{
    private const string Password = "Password123";
    private const string TournamentName = "E2E Liga w dwóch kartach";
    private const int MaxWarmUpResults = 10;

    private static readonly LocatorAssertionsToBeVisibleOptions Wait = new() { Timeout = 20_000 };

    private readonly TurniejeProAppFixture _fixture;

    public LiveStandingsSecondTabTests(TurniejeProAppFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task ResultSavedInFirstTab_UpdatesStandingsInSecondTab_WithoutReload()
    {
        using var organizer = await RegisterAccountAsync();
        var (tournamentId, matchId, homeTeam, awayTeam) = await CreateLeagueWithMatchAsync(organizer.Api);

        await using var context = await _fixture.Browser.NewContextAsync();

        // Druga karta: tabela ligi otwarta jak u widza
        var standingsTab = await context.NewPageAsync();
        standingsTab.SetDefaultTimeout(20_000);
        await standingsTab.GotoInteractiveAsync($"{_fixture.BlazorBaseUrl}/tournaments/{tournamentId}/standings");
        await Expect(standingsTab.Locator("tbody tr")).ToHaveCountAsync(2);
        await standingsTab.EvaluateAsync("() => { window.loadedOnce = true; }"); // znacznik znika po przeładowaniu strony

        // Rozgrzewka przez API. Strona zapisuje się na hub dopiero po pierwszym renderze, czego przeglądarka nie widzi,
        // więc zapisujemy kolejne wyniki, aż dwa z rzędu pojawią się w tabeli. Dopiero wtedy wpisujemy wynik w interfejsie.
        var goals = 0;
        for (var shownInRow = 0; shownInRow < 2;)
        {
            Assert.True(++goals <= MaxWarmUpResults, "Tabela w drugiej karcie nie odświeża się po zapisaniu wyniku.");
            await SaveResultAsync(organizer.Api, tournamentId, matchId, goals);
            shownInRow = await IsShownAsync(standingsTab, homeTeam, goals) ? shownInRow + 1 : 0;
        }

        // Pierwsza karta: organizator loguje się i wpisuje wynik w panelu wyników
        var resultsTab = await context.NewPageAsync();
        resultsTab.SetDefaultTimeout(20_000);
        await LoginAsync(resultsTab, organizer.Email);
        await resultsTab.GetByRole(AriaRole.Link, new() { Name = "Moje turnieje" }).ClickAsync();
        await resultsTab.GetByRole(AriaRole.Link, new() { Name = TournamentName }).ClickAsync();
        await resultsTab.GetByRole(AriaRole.Tab, new() { Name = "Terminarz" }).ClickAsync();
        await resultsTab.GetByRole(AriaRole.Link, new() { Name = "Wpisz wyniki (panel organizatora)" }).ClickAsync();

        var matchRow = resultsTab.Locator("tbody tr").First;
        await Expect(matchRow).ToBeVisibleAsync(Wait);
        await matchRow.GetByLabel("Wynik gospodarza").FillAsync("7");
        await matchRow.GetByLabel("Wynik gościa").FillAsync("2");
        await matchRow.GetByRole(AriaRole.Button, new() { Name = "Zapisz" }).ClickAsync();
        await Expect(resultsTab.GetByText("Zapisano wynik:")).ToBeVisibleAsync(Wait);

        // Druga karta pokazuje nowy wynik bez przeładowania
        var homeRow = standingsTab.Locator("tbody tr", new() { HasText = homeTeam });
        await Expect(homeRow).ToContainTextAsync("7:2", new() { Timeout = 5_000 });
        await Expect(homeRow).ToContainTextAsync("+5");

        var awayRow = standingsTab.Locator("tbody tr", new() { HasText = awayTeam });
        await Expect(awayRow).ToContainTextAsync("2:7");
        await Expect(awayRow).ToContainTextAsync("-5");

        Assert.True(await standingsTab.EvaluateAsync<bool>("() => window.loadedOnce === true"), "Druga karta została przeładowana.");
    }

    private async Task<Account> RegisterAccountAsync()
    {
        var api = new HttpClient { BaseAddress = new Uri(_fixture.ApiBaseUrl) };
        var email = $"e2e-{Guid.NewGuid():N}@example.com";
        var auth = await PostAsync<AuthResponse>(api, "api/v1/auth/register", new RegisterRequest(email, Password));
        api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return new Account(api, email);
    }

    private static async Task<(Guid TournamentId, Guid MatchId, string HomeTeam, string AwayTeam)> CreateLeagueWithMatchAsync(HttpClient api)
    {
        var tournament = await PostAsync<TournamentDetailsResponse>(api, "api/v1/tournaments",
            new CreateTournamentRequest(TournamentName, "football", TournamentFormat.League, DateTimeOffset.UtcNow.AddDays(1), 2));

        foreach (var name in (string[])["E2E Orły", "E2E Sokoły"])
        {
            var team = await PostAsync<TeamResponse>(api, "api/v1/teams",
                new CreateTeamRequest(tournament.Id, name, null, [new CreatePlayerRequest("Jan Kowalski", 9)]));
            using var accepted = await api.PatchAsync($"api/v1/teams/{team.Id}/accept", null);
            accepted.EnsureSuccessStatusCode();
        }

        var schedule = await PostAsync<ScheduleResponse>(api, $"api/v1/tournaments/{tournament.Id}/schedule", null);
        var match = schedule.Rounds[0].Matches[0];
        return (tournament.Id, match.Id, match.HomeTeam!.Name, match.AwayTeam!.Name);
    }

    private static async Task<T> PostAsync<T>(HttpClient api, string url, object? body)
    {
        using var response = body is null ? await api.PostAsync(url, null) : await api.PostAsJsonAsync(url, body);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private static async Task SaveResultAsync(HttpClient api, Guid tournamentId, Guid matchId, int homeGoals)
    {
        using var response = await api.PutAsJsonAsync(
            $"api/v1/tournaments/{tournamentId}/matches/{matchId}/result",
            new UpdateMatchResultRequest(homeGoals, 0));
        response.EnsureSuccessStatusCode();
    }

    private async Task LoginAsync(IPage page, string email)
    {
        await page.GotoInteractiveAsync($"{_fixture.BlazorBaseUrl}/login");
        await page.Locator("#login-email").FillAsync(email);
        await page.Locator("#login-password").FillAsync(Password);
        // Blazor aktualizuje pola przy zdarzeniu change (utrata fokusu), a FillAsync go nie wywołuje
        await page.Locator("#login-password").BlurAsync();
        await page.Locator("#login-email").BlurAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Zaloguj", Exact = true }).ClickAsync();

        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Wyloguj" })).ToBeVisibleAsync(Wait);
    }

    private static async Task<bool> IsShownAsync(IPage page, string team, int goals)
    {
        try
        {
            await page.WaitForFunctionAsync(
                """
                ([team, score]) => [...document.querySelectorAll('tbody tr')].some(row =>
                    row.cells[1].innerText.includes(team) && row.cells[6].innerText.trim() === score)
                """,
                new object[] { team, string.Create(CultureInfo.InvariantCulture, $"{goals}:0") },
                new PageWaitForFunctionOptions { Timeout = 3_000 });
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    private sealed record Account(HttpClient Api, string Email) : IDisposable
    {
        public void Dispose() => Api.Dispose();
    }
}
