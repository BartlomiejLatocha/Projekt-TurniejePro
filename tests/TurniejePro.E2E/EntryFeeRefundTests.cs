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
/// KAN-371: organizator odrzuca opłaconą drużynę, a wpisowe wraca do kapitana (zwrot w trybie Fake).
/// Konta, turniej, zgłoszenie i wpłatę kapitana ustawiamy przez API, a w przeglądarce sprawdzamy odrzucenie
/// (z potwierdzeniem) w panelu organizatora oraz stan zgłoszenia w „Moich drużynach” kapitana.
/// </summary>
[Trait("Category", "E2E")]
public sealed class EntryFeeRefundTests : IClassFixture<TurniejeProAppFixture>
{
    private const string Password = "Password123";
    private const decimal EntryFee = 50m;

    private static readonly LocatorAssertionsToBeVisibleOptions Wait = new() { Timeout = 20_000 };
    private static readonly LocatorGetByTextOptions ExactText = new() { Exact = true };

    private readonly TurniejeProAppFixture _fixture;

    public EntryFeeRefundTests(TurniejeProAppFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Organizer_RejectsPaidTeam_AndEntryFeeIsRefunded()
    {
        using var organizer = await RegisterAccountAsync();
        using var captain = await RegisterAccountAsync();

        var tournament = await PostAsync<TournamentDetailsResponse>(organizer.Api, "api/v1/tournaments",
            new CreateTournamentRequest("E2E Zwrot wpisowego", "football", TournamentFormat.League, DateTimeOffset.UtcNow.AddDays(1), 4, EntryFee: EntryFee));
        var team = await PostAsync<TeamResponse>(captain.Api, "api/v1/teams",
            new CreateTeamRequest(tournament.Id, "E2E Zwrotni", null, [new CreatePlayerRequest("Jan Kowalski", 9)]));

        // Kapitan opłaca wpisowe: zamówienie i potwierdzenie (tryb Fake kończy płatność od razu)
        var order = await PostAsync<PaymentOrderResponse>(captain.Api, $"api/v1/teams/{team.Id}/payment/order", null);
        var paid = await PostAsync<TeamPaymentResponse>(captain.Api, $"api/v1/teams/{team.Id}/payment/capture", new CapturePaymentRequest(order.OrderId));
        Assert.Equal(TeamPaymentStatus.Paid, paid.Status);

        // Organizator odrzuca opłaconą drużynę; przeglądarka pyta o potwierdzenie, bo pieniądze wrócą kapitanowi
        await using var organizerContext = await _fixture.Browser.NewContextAsync();
        var organizerPage = await organizerContext.NewPageAsync();
        organizerPage.SetDefaultTimeout(20_000);

        // Bez obsługi okno confirm() jest odrzucane przez Playwright i odrzucenie zgłoszenia by się nie wykonało
        string? confirmQuestion = null;
        organizerPage.Dialog += (_, dialog) =>
        {
            confirmQuestion = dialog.Message;
            _ = dialog.AcceptAsync();
        };

        await LoginAsync(organizerPage, organizer.Email);
        await organizerPage.GetByRole(AriaRole.Link, new() { Name = "Moje turnieje" }).ClickAsync();
        await organizerPage.Locator($"a[href='/tournaments/{tournament.Id}/teams']").ClickAsync();

        var organizerRow = organizerPage.Locator("tbody tr", new() { HasText = team.Name });
        await Expect(organizerRow.GetByText("Opłacone", ExactText)).ToBeVisibleAsync(Wait);
        await organizerRow.GetByRole(AriaRole.Button, new() { Name = "Odrzuć" }).ClickAsync();

        await Expect(organizerPage.GetByText($"Drużyna „{team.Name}” została odrzucona. Wpisowe wróciło do kapitana.")).ToBeVisibleAsync(Wait);
        await Expect(organizerRow.GetByText("Odrzucona", ExactText)).ToBeVisibleAsync(Wait);
        await Expect(organizerRow.GetByText("Zwrócono", ExactText)).ToBeVisibleAsync(Wait);
        Assert.NotNull(confirmQuestion);
        Assert.Contains($"Drużyna „{team.Name}” opłaciła wpisowe", confirmQuestion, StringComparison.Ordinal);

        // Zwrot widać w API: płatność drużyny i podsumowanie wpłat organizatora
        var payment = await captain.Api.GetFromJsonAsync<TeamPaymentResponse>($"api/v1/teams/{team.Id}/payment");
        Assert.NotNull(payment);
        Assert.Equal(TeamPaymentStatus.Refunded, payment.Status);
        Assert.NotNull(payment.RefundedAt);

        var summary = await organizer.Api.GetFromJsonAsync<PaymentSummaryResponse>($"api/v1/tournaments/{tournament.Id}/payments/summary");
        Assert.NotNull(summary);
        Assert.Equal((0, 0, 1, 0m, EntryFee), (summary.PaidTeams, summary.UnpaidTeams, summary.RefundedTeams, summary.CollectedAmount, summary.RefundedAmount));

        // Kapitan widzi w „Moich drużynach” odrzucone zgłoszenie i zwrócone wpisowe
        await using var captainContext = await _fixture.Browser.NewContextAsync();
        var captainPage = await captainContext.NewPageAsync();
        captainPage.SetDefaultTimeout(20_000);
        await LoginAsync(captainPage, captain.Email);
        await captainPage.GetByRole(AriaRole.Link, new() { Name = "Moje drużyny" }).ClickAsync();

        var captainRow = captainPage.Locator("tbody tr", new() { HasText = team.Name });
        await Expect(captainRow.GetByText("Odrzucona", ExactText)).ToBeVisibleAsync(Wait);
        await Expect(captainRow.GetByText("Zwrócono", ExactText)).ToBeVisibleAsync(Wait);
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

    private sealed record Account(HttpClient Api, string Email) : IDisposable
    {
        public void Dispose() => Api.Dispose();
    }
}
