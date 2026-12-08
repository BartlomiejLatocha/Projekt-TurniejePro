using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Playwright;
using TurniejePro.Contracts.Auth;
using TurniejePro.Contracts.Matches;
using TurniejePro.Contracts.Teams;
using TurniejePro.Contracts.Tournaments;
using Xunit.Abstractions;
using static Microsoft.Playwright.Assertions;

namespace TurniejePro.E2E;

/// <summary>
/// KAN-326: zapisany wynik meczu pojawia się w otwartej tabeli widza najpóźniej po 2 s, bez przeładowania strony.
/// Mierzony jest cały łańcuch: wysłanie wyniku do API → SignalR → serwer Blazora → przeglądarka widza.
/// </summary>
[Trait("Category", "E2E")]
public sealed class RealtimePropagationTests : IClassFixture<TurniejeProAppFixture>
{
    private const int Measurements = 5;
    private const int MaxWarmUpResults = 10;

    private static readonly TimeSpan MaxPropagationTime = TimeSpan.FromSeconds(2);

    private readonly TurniejeProAppFixture _fixture;
    private readonly ITestOutputHelper _output;

    public RealtimePropagationTests(TurniejeProAppFixture fixture, ITestOutputHelper output)
    {
        _fixture = fixture;
        _output = output;
    }

    [Fact]
    public async Task SavedResult_ShowsUpInViewersStandings_WithinTwoSeconds()
    {
        using var organizer = new HttpClient { BaseAddress = new Uri(_fixture.ApiBaseUrl) };
        var (tournamentId, matchId, homeTeam) = await CreateLeagueWithMatchAsync(organizer);

        // Widz bez logowania ma otwartą tabelę
        await using var context = await _fixture.Browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{_fixture.BlazorBaseUrl}/tournaments/{tournamentId}/standings", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await Expect(page.Locator("tbody tr")).ToHaveCountAsync(2);
        await page.EvaluateAsync("() => { window.loadedOnce = true; }"); // znacznik znika po przeładowaniu strony

        // Rozgrzewka bez pomiaru. Strona zapisuje się na hub dopiero po pierwszym renderze, czego przeglądarka
        // nie widzi, więc zapisujemy kolejne wyniki, aż dwa z rzędu pojawią się w tabeli.
        var goals = 0;
        for (var shownInRow = 0; shownInRow < 2;)
        {
            Assert.True(++goals <= MaxWarmUpResults, "Tabela widza nie odświeża się po zapisaniu wyniku.");
            await SaveResultAsync(organizer, tournamentId, matchId, goals);
            shownInRow = await IsShownAsync(page, homeTeam, goals) ? shownInRow + 1 : 0;
        }

        var times = new List<TimeSpan>();
        for (var measurement = 1; measurement <= Measurements; measurement++)
        {
            goals++;
            var stopwatch = Stopwatch.StartNew();
            await SaveResultAsync(organizer, tournamentId, matchId, goals);
            await WaitForGoalsAsync(page, homeTeam, goals, timeoutMs: 10_000);
            times.Add(stopwatch.Elapsed);

            _output.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"Pomiar {measurement}: {stopwatch.Elapsed.TotalMilliseconds:F0} ms"));
        }

        Assert.All(times, time => Assert.InRange(time, TimeSpan.Zero, MaxPropagationTime));
        Assert.True(await page.EvaluateAsync<bool>("() => window.loadedOnce === true"), "Strona widza została przeładowana.");
    }

    private static async Task<(Guid TournamentId, Guid MatchId, string HomeTeam)> CreateLeagueWithMatchAsync(HttpClient api)
    {
        var account = await PostAsync<AuthResponse>(api, "api/v1/auth/register",
            new RegisterRequest($"e2e-{Guid.NewGuid():N}@example.com", "Password123"));
        api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", account.AccessToken);

        var tournament = await PostAsync<TournamentDetailsResponse>(api, "api/v1/tournaments",
            new CreateTournamentRequest("E2E Liga na żywo", "football", TournamentFormat.League, DateTimeOffset.UtcNow.AddDays(1), 2));

        foreach (var name in (string[])["E2E Orły", "E2E Sokoły"])
        {
            var team = await PostAsync<TeamResponse>(api, "api/v1/teams",
                new CreateTeamRequest(tournament.Id, name, null, [new CreatePlayerRequest("Jan Kowalski", 9)]));
            using var accepted = await api.PatchAsync($"api/v1/teams/{team.Id}/accept", null);
            accepted.EnsureSuccessStatusCode();
        }

        var schedule = await PostAsync<ScheduleResponse>(api, $"api/v1/tournaments/{tournament.Id}/schedule", null);
        var match = schedule.Rounds[0].Matches[0];
        return (tournament.Id, match.Id, match.HomeTeam!.Name);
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

    // Czeka na bramki drużyny w tabeli. WaitForFunction sprawdza warunek co klatkę, więc nie dolicza opóźnień do pomiaru.
    private static Task<IJSHandle> WaitForGoalsAsync(IPage page, string team, int goals, float timeoutMs) =>
        page.WaitForFunctionAsync(
            """
            ([team, score]) => [...document.querySelectorAll('tbody tr')].some(row =>
                row.cells[1].innerText.includes(team) && row.cells[6].innerText.trim() === score)
            """,
            new object[] { team, string.Create(CultureInfo.InvariantCulture, $"{goals}:0") },
            new PageWaitForFunctionOptions { Timeout = timeoutMs });

    private static async Task<bool> IsShownAsync(IPage page, string team, int goals)
    {
        try
        {
            await WaitForGoalsAsync(page, team, goals, timeoutMs: 3_000);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }
}
