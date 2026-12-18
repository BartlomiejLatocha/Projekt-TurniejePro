using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Playwright;
using TurniejePro.Contracts.Auth;
using TurniejePro.Contracts.Payments;
using TurniejePro.Contracts.Teams;
using TurniejePro.Contracts.Tournaments;
using static Microsoft.Playwright.Assertions;

namespace TurniejePro.E2E;

/// <summary>
/// KAN-370: kapitan płaci wpisowe w trybie Fake (przycisk „Zapłać (tryb testowy)” zamiast okienka PayPal), a organizator
/// może zaakceptować zgłoszenie dopiero po wpłacie. Konta, turniej i zgłoszenie drużyny powstają przez API,
/// a w przeglądarce sprawdzamy płatność kapitana i panel organizatora.
/// </summary>
[Trait("Category", "E2E")]
public sealed class EntryFeePaymentTests : IClassFixture<TurniejeProAppFixture>
{
    private const string Password = "Password123";
    private const decimal EntryFee = 50m;

    private static readonly LocatorAssertionsToBeVisibleOptions Wait = new() { Timeout = 20_000 };
    private static readonly LocatorGetByTextOptions ExactText = new() { Exact = true };

    private readonly TurniejeProAppFixture _fixture;

    public EntryFeePaymentTests(TurniejeProAppFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Captain_PaysEntryFeeInFakeMode_AndOrganizerAcceptsOnlyPaidTeam()
    {
        using var organizer = await RegisterAccountAsync();
        using var captain = await RegisterAccountAsync();

        var tournament = await PostAsync<TournamentDetailsResponse>(organizer.Api, "api/v1/tournaments",
            new CreateTournamentRequest("E2E Płatny turniej", "football", TournamentFormat.League, DateTimeOffset.UtcNow.AddDays(1), 4, EntryFee: EntryFee));
        var team = await PostAsync<TeamResponse>(captain.Api, "api/v1/teams",
            new CreateTeamRequest(tournament.Id, "E2E Płatnicy", null, [new CreatePlayerRequest("Jan Kowalski", 9)]));
        Assert.Equal(TeamPaymentStatus.Unpaid, team.PaymentStatus);

        // Organizator widzi zgłoszenie jako nieopłacone i nie może go zaakceptować
        await using var organizerContext = await _fixture.Browser.NewContextAsync();
        var organizerPage = await organizerContext.NewPageAsync();
        organizerPage.SetDefaultTimeout(20_000);
        await LoginAsync(organizerPage, organizer.Email);
        await OpenTeamsPanelAsync(organizerPage, tournament.Id);

        var organizerRow = organizerPage.Locator("tbody tr", new() { HasText = team.Name });
        await Expect(organizerRow.GetByText("Nieopłacone", ExactText)).ToBeVisibleAsync(Wait);
        await organizerRow.GetByRole(AriaRole.Button, new() { Name = "Akceptuj" }).ClickAsync();
        await Expect(organizerPage.GetByText("dopóki kapitan nie opłaci wpisowego")).ToBeVisibleAsync(Wait);
        await Expect(organizerRow.GetByText("Oczekuje", ExactText)).ToBeVisibleAsync(Wait);

        // Kapitan płaci w „Moich drużynach” przyciskiem trybu testowego
        await using var captainContext = await _fixture.Browser.NewContextAsync();
        var captainPage = await captainContext.NewPageAsync();
        captainPage.SetDefaultTimeout(20_000);
        await LoginAsync(captainPage, captain.Email);
        await captainPage.GetByRole(AriaRole.Link, new() { Name = "Moje drużyny" }).ClickAsync();

        var captainRow = captainPage.Locator("tbody tr", new() { HasText = team.Name });
        var payButton = captainRow.GetByRole(AriaRole.Button, new() { Name = "Zapłać (tryb testowy)" });
        await Expect(payButton).ToBeVisibleAsync(Wait);
        await payButton.ClickAsync();

        await Expect(captainRow.GetByText("Płatność została potwierdzona. Dziękujemy!")).ToBeVisibleAsync(Wait);
        await Expect(captainRow.GetByText("Opłacone", ExactText)).ToBeVisibleAsync(Wait);
        await Expect(payButton).ToHaveCountAsync(0);

        // Organizator po ponownym otwarciu panelu widzi wpłatę i akceptuje zgłoszenie
        await OpenTeamsPanelAsync(organizerPage, tournament.Id);
        await Expect(organizerRow.GetByText("Opłacone", ExactText)).ToBeVisibleAsync(Wait);
        await organizerRow.GetByRole(AriaRole.Button, new() { Name = "Akceptuj" }).ClickAsync();

        await Expect(organizerPage.GetByText($"Drużyna „{team.Name}” została zaakceptowana.")).ToBeVisibleAsync(Wait);
        await Expect(organizerRow.GetByText("Zaakceptowana", ExactText)).ToBeVisibleAsync(Wait);

        // Pieniądze są u organizatora w podsumowaniu wpłat
        var summary = await organizer.Api.GetFromJsonAsync<PaymentSummaryResponse>($"api/v1/tournaments/{tournament.Id}/payments/summary");
        Assert.NotNull(summary);
        Assert.Equal((1, 0, 0, EntryFee, 0m), (summary.PaidTeams, summary.UnpaidTeams, summary.RefundedTeams, summary.CollectedAmount, summary.RefundedAmount));
    }

    private async Task<Account> RegisterAccountAsync()
    {
        var api = new HttpClient { BaseAddress = new Uri(_fixture.ApiBaseUrl) };
        var email = $"e2e-{Guid.NewGuid():N}@example.com";
        var auth = await PostAsync<AuthResponse>(api, "api/v1/auth/register", new RegisterRequest(email, Password));
        api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return new Account(api, email);
    }

    private static async Task<T> PostAsync<T>(HttpClient api, string url, object? body)
    {
        using var response = body is null ? await api.PostAsync(url, null) : await api.PostAsJsonAsync(url, body);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<T>())!;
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

    // Nowe wejście z „Moich turniejów” wczytuje zgłoszenia od nowa, więc panel pokazuje aktualny stan wpłat.
    private static async Task OpenTeamsPanelAsync(IPage page, Guid tournamentId)
    {
        await page.GetByRole(AriaRole.Link, new() { Name = "Moje turnieje" }).ClickAsync();
        await page.Locator($"a[href='/tournaments/{tournamentId}/teams']").ClickAsync();
    }

    private sealed record Account(HttpClient Api, string Email) : IDisposable
    {
        public void Dispose() => Api.Dispose();
    }
}
