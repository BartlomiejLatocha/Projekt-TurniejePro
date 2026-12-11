# Terminarz i wyniki: ustalenia

> Status: **propozycja, obowiązuje po zatwierdzeniu PR z tym dokumentem.**
> Zakres: KAN-83 (generowanie i pobieranie terminarza), KAN-86 (wpis i edycja wyniku).
> Poza zakresem: tabela ligowa i statystyki (epik KAN-10), widoki w Blazorze (KAN-84, KAN-87).

Dokument opisuje, jak API zamienia wynik algorytmów z `Domain/Scheduling` na mecze w bazie i jak obsługuje wyniki. Ma dawać wszystkim (backend, frontend, testy) te same założenia.

## Elementy, na których bazujemy

- **Algorytmy ligi:** `RoundRobinScheduler`, `RoundRobinRound`, `RoundRobinPairing`.
- **Algorytmy pucharu:** `KnockoutBracketGenerator`, `KnockoutBracketAdvancer`, `BracketRound`, `BracketMatch`.
- **Encja `Match`:** turniej, numer rundy, drużyny (opcjonalne), wynik (opcjonalny), status, termin (opcjonalny).
- **Polityki:** `ManageTournament` (generowanie i usuwanie terminarza), `EnterResults` (wyniki). Obie są zasobowe: przepuszczają tylko organizatora danego turnieju i administratora (szczegóły w [authorization.md](authorization.md)).

`BracketMatch` opisuje mecz drabinki polami: `Position` (od 1, od góry drabinki), `HomeTeamId`, `AwayTeamId`, `IsBye` i `WinnerId`. Encja `Match` nie ma dziś `Position` ani `IsBye`, więc bez ich dodania nie da się zapisać drabinki w sposób, który pozwala awansować zwycięzców.

## Zmiany w modelu danych

| Zmiana | Po co |
|---|---|
| `Match.Position` (`int`, od 1) | Miejsce meczu w rundzie. Konieczne do awansu w pucharze i stałej kolejności wyświetlania. |
| `Match.IsBye` (`bool`) | Odróżnia wolny los od meczu, w którym rywal jest jeszcze nieznany. |
| Metoda `Match.MarkAsBye()` | Ustawia `IsBye` i status `Finished`, wymaga braku drużyny gości. |
| Unikalny indeks `(TournamentId, Round, Position)` | Chroni przed podwójnym wygenerowaniem terminarza przy równoległych żądaniach. |
| `IMatchRepository` rozszerzające `IRepository<Match>` | Pobranie meczów turnieju z drużynami (bez dodatkowych zapytań) i sprawdzenie, czy terminarz istnieje. |

Zasady wdrożenia:

- **Jedna migracja** na te zmiany, przygotowana razem z Adamem, żeby uniknąć konfliktów w `Migrations/`.
- `IUnitOfWork.Matches` zmienia typ z `IRepository<Match>` na `IMatchRepository`. Ponieważ nowy interfejs rozszerza stary, istniejący kod nadal się kompiluje.
- Repozytorium tworzy `UnitOfWork` (tak jak `Teams` i `Tournaments`), więc osobny wpis w `DependencyInjection.cs` jest potrzebny tylko wtedy, gdy repozytoria są tam rejestrowane.

## Generowanie terminarza

**Endpoint:** `POST /api/v1/tournaments/{tournamentId}/schedule` (polityka `ManageTournaments`).

Warunki:

- turniej istnieje (`404`),
- są co najmniej **2 zaakceptowane zgłoszenia** (inaczej `409`),
- terminarz nie został jeszcze wygenerowany (inaczej `409`),
- zapis wszystkich meczów odbywa się **w jednej transakcji** (`UnitOfWork`). Naruszenie unikalnego indeksu przy równoległym żądaniu kończy się `409`.

Sukces: `201 Created` z `ScheduleResponse`. **Wygenerowanie terminarza rozpoczyna turniej** (status „W trakcie”, patrz [Cykl życia turnieju](#cykl-życia-turnieju)).

### Liga (round-robin)

- Każda para gra **raz** (bez rewanżów).
- Wolny los (pauza przy nieparzystej liczbie drużyn) **nie jest zapisywany jako mecz**: zapisujemy tylko pary, w których obie drużyny są znane.
- `Round` to numer rundy z algorytmu, `Position` to kolejność meczu w rundzie od 1.
- `ScheduledAt` to data rundy (patrz [Daty rund](#daty-rund)); bez podanej daty zostaje puste.

### Puchar (drabinka)

- Zapisujemy **od razu wszystkie rundy**. W rundach późniejszych drużyny są `null`, dopóki nie awansują zwycięzcy.
- Wolne losy w pierwszej rundzie zapisujemy jako mecz z `IsBye = true` i statusem `Finished` (bez wyniku). Drużyna z wolnym losem jest już wpisana do odpowiedniego meczu następnej rundy.
- Kolejność drużyn w drabince jest losowana przy generowaniu. Losowanie nie jest zapisywane, więc ponowne generowanie daje inną drabinkę.
- Awans do następnej rundy: pozycja w następnej rundzie to `(Position + 1) / 2` (dzielenie całkowite). Zwycięzca meczu o nieparzystej `Position` trafia na miejsce gospodarza, o parzystej na miejsce gościa.

### Daty rund

Ustalenia z KAN-332. Data rundy to `ScheduledAt` wszystkich jej meczów (także wolnych losów), bez osobnej tabeli. Daty są opcjonalne: runda bez daty ma w UI „termin do ustalenia”. API przyjmuje i zwraca czas w UTC.

- **Przy generowaniu:** body `POST …/schedule` może zawierać `firstRoundDate` i `daysBetweenRounds` (1–60, domyślnie 7). Runda *n* dostaje datę `firstRoundDate + (n − 1) × daysBetweenRounds` dni. Bez `firstRoundDate` terminarz nie ma dat. Dni dodajemy w czasie polskim (`PolishTime`), więc runda jest zawsze o tej samej godzinie na zegarze, także po zmianie czasu letniego i zimowego (sobota 10:00 zostaje 10:00, choć w UTC to raz 09:00, a raz 08:00).
- **Liga i puchar:** daty dostają od razu wszystkie rundy, także mecze z drużynami „do ustalenia”.
- **Grupy + puchar:** daty dostają rundy fazy grupowej. Mecze play-off powstają po fazie grupowej bez daty, a organizator ustawia ją endpointem poniżej.
- **Zmiana daty rundy:** `PUT /api/v1/tournaments/{id}/rounds/{round}/date` z `SetRoundDateRequest` (`date: null` usuwa datę). Zwraca `ScheduleRoundResponse` rundy.
- `ScheduleRoundResponse.Date` to wspólna data meczów rundy (null, gdy brak).

| Sytuacja | Odpowiedź |
|---|---|
| Data 1. rundy lub nowa data rundy wcześniejsza niż `StartsAt` (koniec zapisów) | `400` |
| `daysBetweenRounds` spoza 1–60 | `400` (walidacja modelu) |
| Runda o tym numerze nie istnieje | `404` |
| Turniej zakończony (organizator; admin może) | `400` |
| W rundzie jest wpisany wynik (wolne losy się nie liczą) | `409` |
| Obcy organizator / brak logowania | `403` / `401` |

Kolejności dat między rundami nie wymuszamy: przełożona kolejka może wypaść po następnej.

### Pobranie i usunięcie

- `GET /api/v1/tournaments/{tournamentId}/schedule` jest **publiczny** (`[AllowAnonymous]`), bo terminarz ma być udostępniony. Zwraca `200` z `ScheduleResponse`, a `404`, gdy turniej lub terminarz nie istnieje. Mecze są pogrupowane w rundy i posortowane po `Round`, `Position`.
- `DELETE /api/v1/tournaments/{tournamentId}/schedule` (polityka `ManageTournament`) usuwa terminarz, żeby można go było wygenerować ponownie, i **cofa turniej do zapisów**. Zwraca `204`, `404` albo `409`, gdy którykolwiek mecz ma już wpisany wynik (wolne losy się nie liczą).

### Skutek dla zgłoszeń

Wygenerowanie terminarza rozpoczyna turniej, więc **nie można** przyjmować nowych zgłoszeń (`RegistrationBlockReason.TournamentStarted`) ani akceptować i odrzucać oczekujących (`400`). Żeby zmienić skład drużyn, organizator usuwa terminarz (dopóki nie ma wyników) i generuje go ponownie.

Dlatego terminarza **nie da się wygenerować**, dopóki w turnieju są zgłoszenia oczekujące (`400` z liczbą oczekujących i opłaconych). Tak samo działa ręczny start. Inaczej opłacona drużyna czekająca na decyzję zostałaby bez miejsca i bez zwrotu. Organizator najpierw akceptuje albo odrzuca każde zgłoszenie (odrzucenie opłaconego zwraca wpisowe), szczegóły: [payments.md](payments.md#oczekujące-zgłoszenia-a-start-turnieju-kan-346).

## Cykl życia turnieju

Ustalenia z KAN-290. Statusy: Szkic → Zapisy → W trakcie → Zakończony.

| Zdarzenie | Skutek |
|---|---|
| Otwarcie zapisów (`PATCH …/open-registration`) | Szkic → Zapisy |
| Wygenerowanie terminarza (`POST …/schedule`) | Szkic lub Zapisy → **W trakcie**. Zapisy się zamykają, format, limit drużyn i punktacja zostają zablokowane |
| Ręczny start (`PATCH …/start`) | tylko gdy terminarz już istnieje (np. wygenerowany przed tą zmianą) i nie ma zgłoszeń oczekujących, inaczej `400`. Zwykle niepotrzebny |
| Usunięcie terminarza bez wyników (`DELETE …/schedule`) | W trakcie → **Zapisy** |
| Wpisanie ostatniego brakującego wyniku | W trakcie → **Zakończony** (automatycznie) |

### Edycja turnieju zależnie od statusu

`PUT /api/v1/tournaments/{id}` przyjmuje cały formularz. Pole przesłane bez zmian nie jest traktowane jako zmiana (termin porównujemy z dokładnością do minuty, dyscyplinę bez rozróżniania wielkości liter). Zmiana pola zablokowanego w danym statusie kończy się `400` z komunikatem, które pola wolno zmienić, a które zostały zablokowane.

| Pole | Szkic | Zapisy | W trakcie | Zakończony |
|---|---|---|---|---|
| Nazwa | tak | tak | tak | nie |
| Opis | tak | tak | tak | nie |
| Termin rozpoczęcia | tak | tak | nie | nie |
| Limit drużyn | tak | tak | nie | nie |
| Dyscyplina | tak | nie | nie | nie |
| Format | tak | nie | nie | nie |
| Punktacja | tak | nie | nie | nie |

- W zapisach format, dyscyplina i punktacja są zablokowane, bo drużyny zgłosiły się na konkretne zasady.
- **Administrator** pomija ograniczenia statusu. Reguł spójności danych nie pomija nikt: formatu nie można zmienić, gdy istnieje terminarz, a limit drużyn nie może spaść poniżej liczby zgłoszeń.
- **Opis** to zwykły tekst od organizatora (do 2000 znaków, bez HTML), widoczny w zakładce „Informacje” szczegółów turnieju. Można go zmieniać także w trakcie turnieju (np. zmiana godziny finału), a po zakończeniu tylko administrator. W `PUT` opis `null` (brak pola) zostawia obecny, a pusty tekst go usuwa. API ujednolica końce linii i obcina białe znaki z początku i końca, więc odesłanie tego samego opisu nie jest zmianą.
- Termin rozpoczęcia musi być w przyszłości tylko wtedy, gdy się zmienia. Dzięki temu rozpoczęty turniej z terminem w przeszłości można przemianować. Dlatego `UpdateTournamentRequest` nie ma atrybutu `[FutureDate]` (ma go tylko `CreateTournamentRequest`).

### Wyniki i zakończenie

- **Wyniki można wpisywać tylko w rozpoczętym turnieju** (W trakcie lub Zakończony). W szkicu i w zapisach serwis odrzuca wynik z `400`. Poprawka wyniku w zakończonym turnieju jest dozwolona.
- Turniej zakończony nie wraca do zapisów.
- Dla UI (KAN-293): przycisk „Rozpocznij turniej” bez terminarza zwróci błąd, więc w panelu organizatora jego miejsce zajmuje „Generuj terminarz”.

## Wpisywanie wyniku

**Endpoint:** `PUT /api/v1/tournaments/{tournamentId}/matches/{matchId}/result` (polityka `EnterResults`), ciało: `UpdateMatchResultRequest`. Sukces: `200` z `MatchResponse`.

Reguły:

| Sytuacja | Odpowiedź |
|---|---|
| Turniej nie jest rozpoczęty (szkic lub zapisy) | `400` |
| Wynik ujemny lub poza zakresem 0-999 | `400` |
| Mecz nie istnieje lub należy do innego turnieju | `404` |
| Mecz nie ma jeszcze obu drużyn | `409` |
| Wolny los (`IsBye`) lub mecz anulowany | `409` |
| Remis w pucharze | `400` (w lidze remis jest dozwolony) |
| Edycja wyniku w pucharze, gdy mecz następnej rundy ma już wynik | `409` |

Dodatkowo:

- Wynik ustawia `Match.SetResult`, który zmienia status na `Finished`. Edycja istniejącego wyniku nadpisuje poprzedni.
- W pucharze po zapisie wyniku zwycięzca trafia do właściwego miejsca w następnej rundzie (`KnockoutBracketAdvancer`). Zmiana zwycięzcy przy edycji podmienia drużynę w następnym meczu.
- Walidacje biznesowe są w serwisie, bo `Match.SetResult` sprawdza tylko ujemne wartości.
- Tabela ligowa **nie jest** zapisywana. Liczymy ją na odczyt z meczów (`StandingsCalculator`), w osobnym zadaniu.

## Endpointy

| Metoda i ścieżka | Polityka | Sukces | Błędy |
|---|---|---|---|
| `POST /api/v1/tournaments/{id}/schedule` | `ManageTournament` | `201` | `400`, `401`, `403`, `404`, `409` |
| `GET /api/v1/tournaments/{id}/schedule` | publiczny | `200` | `404` |
| `DELETE /api/v1/tournaments/{id}/schedule` | `ManageTournament` | `204` | `401`, `403`, `404`, `409` |
| `PUT /api/v1/tournaments/{id}/matches/{matchId}/result` | `EnterResults` | `200` | `400`, `401`, `403`, `404`, `409` |
| `PUT /api/v1/tournaments/{id}/rounds/{round}/date` | `ManageTournament` | `200` | `400`, `401`, `403`, `404`, `409` |

Kontrakty: `TurniejePro.Contracts.Matches` (`ScheduleResponse`, `ScheduleRoundResponse`, `MatchResponse`, `MatchTeamResponse`, `MatchStatus`, `UpdateMatchResultRequest`).

## Podział pracy

| Obszar | Kto |
|---|---|
| Algorytmy i ich testy | zrobione (algorytmy zrecenzowane) |
| Zmiany w `Match`, migracja, `IMatchRepository` | do uzgodnienia |
| Serwis generowania, kontrolery, testy API | KAN-83, KAN-86 |
| Widok terminarza i formularz wyniku | KAN-84, KAN-87 |
| Blokada zgłoszeń po wygenerowaniu terminarza | uzgodnienie z KAN-76 |

## Historia decyzji

| Data | Decyzja | Uczestnicy |
|---|---|---|
| `TODO` | Zasady generowania terminarza i wyników z tego dokumentu | `TODO` |
| 21.11.2026 | Terminarz rozpoczyna turniej; ręczny start wymaga terminarza; wyniki tylko w rozpoczętym turnieju; usunięcie terminarza tylko bez wyników i z powrotem do zapisów | KAN-290 |
| 21.11.2026 | Edycja turnieju według statusu: Szkic – wszystko, Zapisy – nazwa, termin, limit, W trakcie – nazwa, Zakończony – nic; admin pomija ograniczenia statusu, ale nie reguły spójności | KAN-290 |
| 28.11.2026 | Daty rund: data rundy = ScheduledAt jej meczów; automat przy generowaniu (data 1. rundy + odstęp) i zmiana daty jednej rundy; nie wcześniej niż koniec zapisów, nie dla rund z wynikami | KAN-332 |
| 11.12.2026 | Opis turnieju: zwykły tekst do 2000 znaków; organizator zmienia go w szkicu, zapisach i w trakcie, po zakończeniu tylko admin; `null` w edycji = bez zmian, pusty tekst usuwa opis | opis turnieju |
| 11.12.2026 | Generowanie terminarza i ręczny start wymagają rozpatrzenia wszystkich zgłoszeń oczekujących (wariant b: blokada `400`, bez automatycznego odrzucania) | KAN-346 |
| 11.12.2026 | Punktacja może być ułamkowa (najwyżej 2 cyfry po przecinku, 0–99), np. szachy 1 / 0,5 / 0 | FIX-4 |
