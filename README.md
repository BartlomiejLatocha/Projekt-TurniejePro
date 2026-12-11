# Projekt-TurniejePro

Projekt zespołowy aplikacji internetowych

Aplikacja webowa do organizacji turniejów sportowych: tworzenie turniejów, zgłaszanie drużyn, generowanie terminarza (liga i puchar), wprowadzanie wyników oraz automatyczna tabela.

> Status: projekt w trakcie realizacji (zajęcia projektowe).

## Główne funkcje

- Konta użytkowników: każdy zalogowany może założyć turniej (zostaje jego organizatorem) i zgłosić drużynę (zostaje jej kapitanem); podgląd turniejów jest publiczny. Szczegóły: [docs/authorization.md](docs/authorization.md)
- Tworzenie turniejów: nazwa, dyscyplina, system rozgrywek (liga/puchar), termin, limit drużyn
- Zgłaszanie drużyn i zawodników, akceptacja zgłoszeń przez organizatora
- Generowanie terminarza: round-robin (liga) i drabinka pucharowa
- Wyniki meczów, tabela ligowa, awans w pucharze
- Daty rund ustawiane przy generowaniu terminarza i widoczne w widokach
- Eksport wyników do PDF/CSV
- Opłata wpisowa przez PayPal (sandbox): kapitan płaci przy zgłoszeniu, organizator akceptuje tylko opłacone zgłoszenia, a odrzucenie zwraca pieniądze. Szczegóły: [docs/payments.md](docs/payments.md)
- Widoki „Moje turnieje” i „Moje drużyny” dla zalogowanego użytkownika
- Powiadomienia o wynikach w czasie rzeczywistym (SignalR): hub w API gotowy, odświeżanie widoków w Blazorze w przygotowaniu. Szczegóły: [docs/realtime.md](docs/realtime.md)
- Planowane (opcjonalnie): statystyki i ranking drużyn, tokeny dla kibiców

## Technologie

- .NET 10 / C#
- ASP.NET Core Web API (dokumentacja: Swagger/OpenAPI)
- Blazor Server (Blazor Web App z interaktywnym renderowaniem po stronie serwera, `InteractiveServer`)
- Entity Framework Core, ASP.NET Core Identity, uwierzytelnianie JWT
- Baza danych: SQLite (plik `turniejepro.db` w katalogu projektu API, tworzony automatycznie przy starcie)
- SignalR (powiadomienia na żywo), PayPal REST API w trybie sandbox (płatności), QuestPDF (eksport PDF)
- xUnit (testy), coverlet + ReportGenerator (pokrycie kodu), GitHub Actions (CI)

## Struktura repozytorium

```
Projekt-TurniejePro/           
├── docs/                      # dokumentacja ustaleń zespołu
│   ├── api-contracts.md       # konwencje i katalog kontraktów API
│   ├── authorization.md       # role, polityki i uprawnienia endpointów
│   ├── erd.md                 # diagram encji bazy danych
│   ├── scheduling.md          # terminarz i wyniki
│   ├── bracket.md             # drabinka pucharowa
│   ├── standings.md           # tabela ligowa
│   ├── statistics.md          # statystyki drużyn (definicje metryk)
│   ├── export-csv.md          # eksport do CSV
│   ├── export-pdf.md          # eksport do PDF
│   ├── export-pdf-choice.md   # wybór biblioteki PDF
│   ├── payments.md            # opłata wpisowa przez PayPal
│   └── realtime.md            # powiadomienia na żywo (SignalR)
├── src/
│   ├── TurniejePro.Domain/    # encje i logika domenowa
│   ├── TurniejePro.Data/      # EF Core, migracje, repozytoria
│   ├── TurniejePro.Contracts/ # wspólne DTO (API i Blazor)
│   ├── TurniejePro.API/       # REST API i hub SignalR
│   └── TurniejePro.Blazor/    # interfejs użytkownika
├── tests/
│   └── TurniejePro.Tests/     # testy jednostkowe i integracyjne
├── .config/                   # manifest narzędzi dotnet (ReportGenerator)
├── .github/
│   ├── workflows/             # pipeline CI (build, testy, pokrycie)
│   ├── CODEOWNERS             # właściciele kodu i wymagane review
│   └── pull_request_template.md
├── .editorconfig              # jednolity styl kodu w zespole
├── .gitignore                 # pliki wyłączone z repozytorium
├── CONTRIBUTING.md            # zasady pracy z repozytorium
├── Directory.Build.props      # wspólne ustawienia (nullable, analizatory)
├── coverage.runsettings       # konfiguracja pomiaru pokrycia kodu
├── TurniejePro.slnx           # solution
└── README.md
```

## Uruchomienie lokalne

### Wymagania

- [.NET SDK](https://dotnet.microsoft.com/download) 10
- Visual Studio w wersji obsługującej .NET 10 (albo VS Code / Rider)
- Git

### Kroki

```bash
git clone https://github.com/BartlomiejLatocha/Projekt-TurniejePro.git
cd Projekt-TurniejePro
dotnet restore
dotnet build
dotnet test
```

Przed pierwszym uruchomieniem ustaw klucz JWT (patrz [Konfiguracja](#konfiguracja-user-secrets)). Potem uruchom API i interfejs, każde w osobnym terminalu:

```bash
dotnet run --project src/TurniejePro.API --launch-profile https
dotnet run --project src/TurniejePro.Blazor --launch-profile https
```

| Co | Adres |
|---|---|
| Interfejs (Blazor) | `https://localhost:7131` |
| API | `https://localhost:7081` |
| Swagger UI | `https://localhost:7081/swagger` |
| Hub SignalR | `https://localhost:7081/hubs/tournaments` |

Interfejs łączy się z API pod adresem z `Api:BaseUrl` w `src/TurniejePro.Blazor/appsettings.json`.

### Testy E2E (Playwright)

Projekt `tests/TurniejePro.E2E` uruchamia lokalnie API i Blazor oraz sprawdza w przeglądarce Chromium główny scenariusz i czas aktualizacji tabeli na żywo ([≤ 2 s](docs/realtime.md)). Wymaga jednorazowej instalacji przeglądarki po zbudowaniu:

```bash
dotnet build TurniejePro.slnx --configuration Release
pwsh tests/TurniejePro.E2E/bin/Release/net10.0/playwright.ps1 install chromium
dotnet test tests/TurniejePro.E2E/TurniejePro.E2E.csproj --configuration Release --no-build
```

### Konfiguracja (User Secrets)

Sekretów (klucze, hasła) nie przechowujemy w repozytorium. Lokalnie używamy User Secrets projektu API.

| Ustawienie | Wymagane | Do czego |
|---|---|---|
| `Jwt:Key` | tak | podpisywanie tokenów logowania (min. 32 znaki) |
| `DevSeed:OrganizerPassword` | nie | konto testowego organizatora w Development (niżej) |
| `PayPal:ClientId`, `PayPal:Secret`, `PayPal:Mode` | nie | płatności w sandboxie PayPal; bez nich działa tryb `Fake` (bez PayPala), instrukcja: [docs/payments.md](docs/payments.md#jak-przygotować-sandbox-jedna-osoba-w-zespole) |

```bash
dotnet user-secrets set "Jwt:Key" "<twój-losowy-klucz-min-32-znaki>" --project src/TurniejePro.API
```

Baza SQLite nie wymaga konfiguracji. Domyślny connection string (`Data Source=turniejepro.db`) jest w `src/TurniejePro.API/appsettings.json`.

### Baza danych i konto testowe

Przy każdym starcie API (w każdym środowisku) stosuje migracje bazy i tworzy role. Nie trzeba ręcznie uruchamiać `dotnet ef database update`.

W środowisku **Development** API może dodatkowo utworzyć konto testowego organizatora. Adres e-mail jest w `appsettings.Development.json` (`organizer@example.com`), a hasło ustawiasz w User Secrets:

```bash
dotnet user-secrets set "DevSeed:OrganizerPassword" "<hasło: min. 8 znaków, wielka i mała litera, cyfra>" --project src/TurniejePro.API
```

Bez tego hasła konto nie powstaje, a w logach pojawia się ostrzeżenie. Hasło musi spełniać politykę haseł (zob. [docs/authorization.md](docs/authorization.md#polityka-haseł)); słabsze hasło też kończy się ostrzeżeniem w logach z listą brakujących wymagań. Poza środowiskiem Development konto testowe nigdy nie jest tworzone.

Dodatkowo w środowisku **Development** (gdy `DevSeed:SeedDemoData` ma wartość `true` w `appsettings.Development.json` i baza nie zawiera jeszcze turniejów) API zasila bazę przykładowymi danymi demo: jednym turniejem ligowym i jednym pucharowym z zaakceptowanymi drużynami, zawodnikami, terminarzem oraz częściowymi wynikami. Poza środowiskiem Development dane demo nie są tworzone.

Jeśli masz bazę z wcześniejszych wersji, konto `organizer@example.com` już w niej istnieje ze starym hasłem i nie zostanie nadpisane. Możesz dalej logować się starym hasłem albo usunąć plik `turniejepro.db` z katalogu projektu API (stracisz lokalne dane), a przy następnym starcie baza i konto powstaną od nowa.

## Zasady pracy zespołu

- Gałąź `main` jest chroniona: zmiany wyłącznie przez Pull Request z min. 1 zatwierdzeniem (code review).
- Nazwy gałęzi: klucz zadania z Jiry, np. `KAN-49`.
- Komunikaty commitów i tytuły PR zaczynają się od klucza zadania, np. `KAN-49: opis zmiany`.
- Scalanie metodą *Squash and merge*.
- Pull Request musi przejść w CI build, testy i próg pokrycia kodu (≥ 80%) przed scaleniem.

Szczegóły: [CONTRIBUTING.md](CONTRIBUTING.md).

## Zespół

| Osoba | Rola |
|---|---|
| Radosław Kawa | Backend i API: struktura solution, CI, Swagger, logowanie JWT i polityki autoryzacji, obsługa błędów, endpointy wyników, terminarza i „Moich” widoków, eksport, płatności PayPal, powiadomienia SignalR |
| Paweł Szczypior | Część backendu i testy: algorytmy terminarza (liga, drabinka, awans), tabela i punktacja, generatory CSV i PDF, testy jednostkowe i integracyjne |
| Adam Bednarski | Baza danych: model danych (turnieje, drużyny, zawodnicy, płatności), EF Core, Identity i role, migracje, diagram ERD |
| Bartłomiej Latocha | Frontend (Blazor): widoki i formularze turniejów, drużyn, terminarza, tabeli i drabinki, panel organizatora, przycisk PayPal |

## Dokumentacja

- Backlog i zadania: [Jira, projekt KAN](https://radkaw3.atlassian.net/jira/software/projects/KAN/list)
- API: [Swagger / OpenAPI](#dokumentacja-api-swagger--openapi) (po lokalnym uruchomieniu API)
- Autoryzacja i role: [docs/authorization.md](docs/authorization.md).
- Model danych: [docs/erd.md](docs/erd.md).
- Terminarz, drabinka i tabela: [docs/scheduling.md](docs/scheduling.md), [docs/bracket.md](docs/bracket.md), [docs/standings.md](docs/standings.md).
- Statystyki drużyn (definicje metryk): [docs/statistics.md](docs/statistics.md).
- Eksport: [docs/export-csv.md](docs/export-csv.md), [docs/export-pdf.md](docs/export-pdf.md).
- Kontrakty API: [docs/api-contracts.md](docs/api-contracts.md).
- Opłata wpisowa i PayPal (sandbox, testowanie bez prawdziwych pieniędzy): [docs/payments.md](docs/payments.md).
- Powiadomienia o wynikach na żywo (SignalR, kontrakt dla klienta Blazor): [docs/realtime.md](docs/realtime.md).

## Dokumentacja API (Swagger / OpenAPI)

API ma interaktywną dokumentację i maszynowo czytelną specyfikację. Obie są dostępne tylko w środowisku **Development**, czyli po lokalnym uruchomieniu API.

### Jak otworzyć

1. Uruchom API: F5 w Visual Studio (projekt startowy `TurniejePro.Api`, profil `https`) albo w terminalu:

   ```bash
   dotnet run --project src/TurniejePro.API --launch-profile https
   ```

2. Profil `https` używa portu 7081. Inny port odczytasz z konsoli (linia `Now listening on: https://localhost:XXXX`) lub z `src/TurniejePro.API/Properties/launchSettings.json`.
3. Otwórz w przeglądarce:

| Co | Adres |
|---|---|
| Swagger UI (interaktywna dokumentacja) | `https://localhost:<port>/swagger` |
| Specyfikacja OpenAPI (JSON) | `https://localhost:<port>/openapi/v1.json` |

W Visual Studio przeglądarka powinna otworzyć Swagger UI automatycznie po F5.

### Wypróbowanie endpointu

W Swagger UI rozwiń endpoint, kliknij **Try it out**, uzupełnij parametry lub treść żądania i wybierz **Execute**. Odpowiedź, kod statusu i przykładowe dane pojawią się poniżej.

### Pobranie specyfikacji

Specyfikację możesz zapisać do pliku, np. do importu w Postmanie lub generowania klienta:

```bash
curl -k https://localhost:<port>/openapi/v1.json -o openapi.json
```

Opcja `-k` pomija weryfikację certyfikatu deweloperskiego. Plik możesz też zapisać z przeglądarki (Ctrl+S na stronie `/openapi/v1.json`).
