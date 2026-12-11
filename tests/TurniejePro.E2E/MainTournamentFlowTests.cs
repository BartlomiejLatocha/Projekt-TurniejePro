using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace TurniejePro.E2E;

/// <summary>
/// Test E2E głównego scenariusza aplikacji w Playwright: rejestracja organizatora, utworzenie turnieju,
/// zgłoszenie i akceptacja dwóch drużyn, wygenerowanie terminarza, wpisanie wyniku meczu oraz weryfikacja tabeli (KAN-317).
/// </summary>
[Trait("Category", "E2E")]
public sealed class MainTournamentFlowTests : IClassFixture<TurniejeProAppFixture>
{
    private readonly TurniejeProAppFixture _fixture;

    public MainTournamentFlowTests(TurniejeProAppFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Organizer_CanRunFullLeagueTournamentLifecycle_FromRegistrationToStandings()
    {
        await using var context = await _fixture.Browser.NewContextAsync();
        var page = await context.NewPageAsync();
        page.SetDefaultTimeout(15_000);

        var uniqueTag = Guid.NewGuid().ToString("N")[..6];
        var organizerEmail = $"e2e-{uniqueTag}@example.com";
        var tournamentName = $"E2E Liga Piłkarska {uniqueTag}";

        // 1. Rejestracja konta (użytkownik automatycznie staje się zalogowanym organizatorem)
        await page.GotoInteractiveAsync($"{_fixture.BlazorBaseUrl}/register");
        await page.Locator("#register-email").FillAsync(organizerEmail);
        await page.Locator("#register-password").FillAsync("Password123");
        await page.Locator("#register-confirm").FillAsync("Password123");
        // Blazor aktualizuje pola przy zdarzeniu change (utrata fokusu), a FillAsync go nie wywołuje
        await page.Locator("#register-confirm").BlurAsync();
        await page.Locator("#register-password").BlurAsync();
        await page.Locator("#register-email").BlurAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Zarejestruj się" }).ClickAsync();

        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Wyloguj" })).ToBeVisibleAsync(new() { Timeout = 20000 });

        // 2. Utworzenie nowego turnieju ligowego
        await page.GetByRole(AriaRole.Link, new() { Name = "Nowy turniej" }).ClickAsync();
        await Expect(page.Locator("#tournament-name")).ToBeVisibleAsync(new() { Timeout = 20000 });
        await page.Locator("#tournament-name").FillAsync(tournamentName);
        await page.GetByRole(AriaRole.Button, new() { Name = "Utwórz turniej" }).ClickAsync();

        await Expect(page.GetByText($"Turniej „{tournamentName}” został utworzony.")).ToBeVisibleAsync(new() { Timeout = 20000 });

        var registerTeamLink = page.Locator("a[href^='teams/register?tournamentId=']");
        var registerHref = await registerTeamLink.GetAttributeAsync("href");
        Assert.False(string.IsNullOrWhiteSpace(registerHref));
        var tournamentId = registerHref.Split("tournamentId=")[1];

        // 3. Zgłoszenie dwóch drużyn do utworzonego turnieju
        await registerTeamLink.ClickAsync();
        await RegisterTeamAsync(page, "E2E Orły", "Jan Kowalski", "9");
        await RegisterTeamAsync(page, "E2E Sokoły", "Piotr Nowak", "10");

        // 4. Akceptacja obu zgłoszeń w panelu organizatora
        await page.GetByRole(AriaRole.Link, new() { Name = "Moje turnieje" }).ClickAsync();
        var pendingLink = page.Locator($"a[href='/tournaments/{tournamentId}/teams']");
        await Expect(pendingLink).ToBeVisibleAsync(new() { Timeout = 20000 });
        await pendingLink.ClickAsync();

        await AcceptTeamAsync(page, "E2E Orły");
        await AcceptTeamAsync(page, "E2E Sokoły");
        await Expect(page.GetByText("Zaakceptowane drużyny: 2")).ToBeVisibleAsync(new() { Timeout = 20000 });

        // 5. Wygenerowanie terminarza turnieju
        await page.GetByRole(AriaRole.Link, new() { Name = "Moje turnieje" }).ClickAsync();
        var tournamentLink = page.GetByRole(AriaRole.Link, new() { Name = tournamentName });
        await Expect(tournamentLink).ToBeVisibleAsync(new() { Timeout = 20000 });
        await tournamentLink.ClickAsync();

        await page.GetByRole(AriaRole.Button, new() { Name = "Generuj terminarz" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Potwierdź" }).ClickAsync();

        await Expect(page.GetByText("Terminarz został wygenerowany.")).ToBeVisibleAsync(new() { Timeout = 20000 });
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Kolejka 1" })).ToBeVisibleAsync(new() { Timeout = 20000 });

        // 6. Wpisanie wyniku pierwszego meczu
        await page.GetByRole(AriaRole.Link, new() { Name = "Wpisz wyniki (panel organizatora)" }).ClickAsync();
        var firstMatchRow = page.Locator("tbody tr").First;
        await Expect(firstMatchRow).ToBeVisibleAsync(new() { Timeout = 20000 });

        var homeTeamName = (await firstMatchRow.Locator("td").Nth(1).InnerTextAsync()).Trim();
        var awayTeamName = (await firstMatchRow.Locator("td").Nth(3).InnerTextAsync()).Trim();

        await firstMatchRow.GetByLabel("Wynik gospodarza").FillAsync("3");
        await firstMatchRow.GetByLabel("Wynik gościa").FillAsync("1");
        await firstMatchRow.GetByRole(AriaRole.Button, new() { Name = "Zapisz" }).ClickAsync();

        await Expect(page.GetByText("Zapisano wynik:")).ToBeVisibleAsync(new() { Timeout = 20000 });

        // 7. Sprawdzenie zaktualizowanej tabeli ligowej
        await page.GotoInteractiveAsync($"{_fixture.BlazorBaseUrl}/tournaments/{tournamentId}/standings");
        var rows = page.Locator("tbody tr");
        await Expect(rows).ToHaveCountAsync(2);

        var leaderRow = rows.Nth(0);
        await Expect(leaderRow).ToContainTextAsync(homeTeamName);
        await Expect(leaderRow).ToContainTextAsync("3:1");
        await Expect(leaderRow).ToContainTextAsync("+2");
        await Expect(leaderRow.Locator("td").Last).ToHaveTextAsync("3");

        var secondRow = rows.Nth(1);
        await Expect(secondRow).ToContainTextAsync(awayTeamName);
        await Expect(secondRow).ToContainTextAsync("1:3");
        await Expect(secondRow).ToContainTextAsync("-2");
        await Expect(secondRow.Locator("td").Last).ToHaveTextAsync("0");
    }

    private static async Task RegisterTeamAsync(IPage page, string teamName, string playerName, string jerseyNumber)
    {
        await Expect(page.Locator("#team-name")).ToBeVisibleAsync(new() { Timeout = 20000 });
        await Expect(page.GetByText("wymagane od")).ToBeVisibleAsync(new() { Timeout = 20000 });

        await page.Locator("#team-name").FillAsync(teamName);
        await page.GetByPlaceholder("Imię i nazwisko").FillAsync(playerName);
        await page.GetByPlaceholder("Nr koszulki").FillAsync(jerseyNumber);
        await page.GetByRole(AriaRole.Button, new() { Name = "Zgłoś drużynę" }).ClickAsync();

        await Expect(page.GetByText($"Drużyna „{teamName}” została zgłoszona.")).ToBeVisibleAsync(new() { Timeout = 20000 });
    }

    private static async Task AcceptTeamAsync(IPage page, string teamName)
    {
        var row = page.Locator("tbody tr", new() { HasText = teamName });
        await Expect(row).ToBeVisibleAsync(new() { Timeout = 20000 });
        await row.GetByRole(AriaRole.Button, new() { Name = "Akceptuj" }).ClickAsync();

        await Expect(page.GetByText($"Drużyna „{teamName}” została zaakceptowana.")).ToBeVisibleAsync(new() { Timeout = 20000 });
    }
}
