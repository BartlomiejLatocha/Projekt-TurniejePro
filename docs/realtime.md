# Powiadomienia na żywo (SignalR)

> KAN-324. Klient widzi zapisany wynik meczu bez odświeżania strony.

## Jak to działa

1. Organizator zapisuje wynik: `PUT /api/v1/tournaments/{id}/matches/{matchId}/result`.
2. API zapisuje wynik w bazie i dopiero wtedy wysyła zdarzenie `MatchResultUpdated` przez hub SignalR.
3. Zdarzenie dostają tylko klienci, którzy zapisali się na ten turniej metodą `JoinTournament`.

Odrzucone żądanie (np. 400 za remis w pucharze, 403, 404, 409) nie wysyła nic. Każda zmiana wyniku wysyła zdarzenie ponownie.

Jeśli wysłanie powiadomienia się nie uda, API zapisuje ostrzeżenie w logu i i tak zwraca 200, bo wynik jest już w bazie. Klienci zobaczą go po odświeżeniu strony.

## Kontrakt

Stałe i typy: `src/TurniejePro.Contracts/Realtime/TournamentHubContract.cs`. Używaj stałych zamiast wpisywać nazwy ręcznie.

| Co | Wartość | Kierunek | Argument |
|---|---|---|---|
| Adres hubu | `/hubs/tournaments` (np. `https://localhost:7081/hubs/tournaments`) | — | — |
| `JoinTournament` | zapis na powiadomienia o turnieju | klient → serwer | `Guid tournamentId` |
| `LeaveTournament` | wypisanie z powiadomień | klient → serwer | `Guid tournamentId` |
| `MatchResultUpdated` | zapisano wynik meczu | serwer → klient | `MatchResultUpdatedNotification` |

```csharp
public sealed record MatchResultUpdatedNotification(Guid TournamentId, MatchResponse Match, DateTimeOffset UpdatedAt);
```

- `Match` ma ten sam kształt co odpowiedź `PUT .../result` (`MatchResponse`).
- `UpdatedAt` to chwila wysłania (UTC). Przydaje się do pomiaru czasu propagacji (KAN-326).

Ten sam obiekt w JSON (camelCase, status jako tekst):

```json
{
  "tournamentId": "7ea937e4-92e1-46d0-88ae-6f2eaa4e6b43",
  "match": { "id": "…", "round": 1, "position": 1, "homeTeam": { … }, "awayTeam": { … },
             "homeScore": 2, "awayScore": 1, "status": "Finished", "isBye": false,
             "scheduledAt": null, "group": null },
  "updatedAt": "2026-12-03T18:30:00+00:00"
}
```

**Zapis jednego wyniku może zmienić więcej niż ten mecz:** tabelę ligi, a w pucharze także drużynę w następnej rundzie. Powiadomienie niesie tylko zapisany mecz. Klient po jego otrzymaniu pobiera ponownie z API to, co wyświetla: `GET .../standings` albo `GET .../schedule`.

## Uprawnienia

- Hub działa bez logowania (`[AllowAnonymous]`), tak jak publiczny podgląd terminarza i tabeli. Token nie jest potrzebny.
- Klient może tylko słuchać. Wynik zapisuje się wyłącznie przez REST, a ten wymaga polityki `EnterResults`.
- `JoinTournament` z nieznanym id kończy się po stronie klienta wyjątkiem `HubException`. SignalR dokleja przed treścią swój prefiks, więc komunikat to „An unexpected error occurred invoking 'JoinTournament' on the server. HubException: Nie znaleziono turnieju.”. Połączenie zostaje otwarte.

## Klient w Blazor Server (KAN-325)

Blazor Server łączy się z API po stronie serwera, z kodu C#. Potrzebny jest pakiet `Microsoft.AspNetCore.SignalR.Client` (ta sama wersja co reszta pakietów ASP.NET Core). Adres API bierz z `Api:BaseUrl`.

```csharp
@implements IAsyncDisposable
@inject IConfiguration Configuration

@code {
    private HubConnection? hub;

    protected override async Task OnInitializedAsync()
    {
        hub = new HubConnectionBuilder()
            .WithUrl(new Uri(new Uri(Configuration["Api:BaseUrl"]!), TournamentHubContract.Path))
            .WithAutomaticReconnect()
            .Build();

        hub.On<MatchResultUpdatedNotification>(TournamentHubContract.MatchResultUpdated, async _ =>
        {
            await LoadStandingsAsync();          // pobierz tabelę z API od nowa
            await InvokeAsync(StateHasChanged);  // zdarzenie przychodzi spoza wątku komponentu
        });

        // Po ponownym połączeniu serwer nie pamięta zapisów, więc zapisz się jeszcze raz
        hub.Reconnected += _ => hub.InvokeAsync(TournamentHubContract.JoinTournament, TournamentId);

        await hub.StartAsync();
        await hub.InvokeAsync(TournamentHubContract.JoinTournament, TournamentId);
    }

    public async ValueTask DisposeAsync()
    {
        if (hub is not null)
        {
            await hub.DisposeAsync(); // rozłączenie wypisuje ze wszystkich turniejów
        }
    }
}
```

Gdy API nie działa, `StartAsync` rzuca wyjątek. Strona powinna wtedy działać dalej bez odświeżania na żywo, a nie kończyć się błędem.

## Klient w JavaScript (dla porównania)

```js
const hub = new signalR.HubConnectionBuilder().withUrl("https://localhost:7081/hubs/tournaments").withAutomaticReconnect().build();
hub.on("MatchResultUpdated", n => console.log(n.match.homeScore, n.match.awayScore));
await hub.start();
await hub.invoke("JoinTournament", tournamentId);
```

Przeglądarka łączy się z innym adresem niż API, więc taki klient wymagałby CORS w API. Blazor Server go nie potrzebuje i CORS nie jest włączony.

## Testy

- `tests/TurniejePro.Tests/MatchResultRealtimeIntegrationTests.cs`: prawdziwy klient SignalR (long polling przez serwer testowy). Sprawdza, że:
  - zdarzenie dociera do widza bez tokenu i do każdego widza turnieju;
  - nie dociera do widzów innego turnieju ani do tych, którzy się wypisali;
  - nie ma go po odrzuconym zapisie (400, 403);
  - zmiana wyniku wysyła je ponownie;
  - JSON ma camelCase i status jako tekst.
- `tests/TurniejePro.Tests/MatchResultNotifierTests.cs`: wysyłka do właściwej grupy oraz to, że błąd wysyłki jest logowany i nie psuje zapisu wyniku.

### Czas propagacji ≤ 2 s (KAN-326)

Test `tests/TurniejePro.E2E/RealtimePropagationTests.cs` uruchamia API, Blazor i przeglądarkę. Widz bez logowania ma otwartą tabelę ligi, a organizator zapisuje wynik przez API.

- **Mierzony czas:** od wysłania `PUT .../result` do zmiany w tabeli w przeglądarce widza (API → SignalR → serwer Blazora → przeglądarka).
- **Wymaganie:** każdy z 5 kolejnych pomiarów ≤ 2 s, a strona widza nie jest przy tym przeładowywana.
- **Rozgrzewka:** pierwsze zapisy nie są mierzone. Strona zapisuje się na powiadomienia dopiero po pierwszym renderze, więc test czeka, aż dwa wyniki z rzędu pojawią się w tabeli.

Zmierzone czasy są w wyjściu testu (w CI: log joba `e2e`). Uruchomienie jak dla pozostałych testów E2E (README, „Testy E2E”).

Test działa lokalnie, na jednej maszynie, więc nie obejmuje opóźnień sieci między serwerem a widzem.

### Tabela w drugiej karcie (KAN-372)

`tests/TurniejePro.E2E/LiveStandingsSecondTabTests.cs` sprawdza ten sam mechanizm tak, jak widzi go użytkownik. W jednej karcie organizator wpisuje wynik w panelu wyników (w interfejsie, nie przez API), a tabela otwarta w drugiej karcie zmienia się bez przeładowania strony. Test nie mierzy czasu, robi to test z KAN-326. Rozgrzewka działa tak samo jak tam: zanim organizator wpisze wynik, test czeka, aż druga karta pokaże dwa wyniki zapisane przez API.
