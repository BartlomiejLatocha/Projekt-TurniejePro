# Opłata wpisowa przez PayPal: ustalenia

> Status: **obowiązuje** (decyzja z zadania KAN-282, epik KAN-253 „Opłata wpisowa przez PayPal”).
> Zakres: opłata wpisowa za zgłoszenie drużyny, płatność przez PayPal w trybie **sandbox** (bez prawdziwych pieniędzy), zwrot przy odrzuceniu i wycofaniu zgłoszenia, podsumowanie wpłat dla organizatora.
> Poza zakresem: wypłaty dla organizatorów, wycofanie zgłoszenia przez kapitana ze zwrotem, prowizje, inne waluty niż PLN, prawdziwe pieniądze.

Dokument opisuje, jak działa płatność, jaki jest kontrakt API dla backendu i frontendu oraz jak testować bez prawdziwych pieniędzy. Zmiana ustaleń wymaga PR z poprawką tego dokumentu i wpisem w [Historii decyzji](#historia-decyzji).

## Najważniejsze decyzje

| Decyzja | Ustalenie |
|---|---|
| Dostawca płatności | PayPal, REST API **Orders v2** + przycisk z **PayPal JS SDK** |
| Środowisko | wyłącznie **sandbox** PayPala; fikcyjne konta i fikcyjne saldo |
| Kto dostaje pieniądze | **model A**: wszystkie wpłaty trafiają na jedno konto sprzedawcy, czyli konto aplikacji (patrz [Model rozliczeń](#model-rozliczeń-i-uwaga-prawna)) |
| Kolejność | **zgłoszenie → płatność → akceptacja**; organizator akceptuje tylko opłacone zgłoszenia |
| Odrzucenie opłaconego zgłoszenia | automatyczny **zwrot** całej kwoty |
| Wycofanie opłaconego zgłoszenia przez kapitana (przed startem) | automatyczny **zwrot** całej kwoty, tak jak przy odrzuceniu |
| Waluta | **PLN** |
| Kwota | ustala organizator przy tworzeniu turnieju; zmiana tylko w statusie **Szkic** (tak jak format i punktacja, patrz [scheduling.md](scheduling.md#edycja-turnieju-zależnie-od-statusu)) |
| Turniej bezpłatny | opłata `0` albo brak opłaty: płatność nie jest wymagana, wszystko działa jak dotąd |
| Porzucone okienko PayPal | kapitan może zacząć płatność ponownie (nowe zamówienie); niedokończone zostaje w historii |
| Potwierdzenie płatności | **zawsze po stronie serwera**: API pyta PayPala o wynik i sprawdza status, kwotę, walutę i drużynę; danym z przeglądarki nie ufamy |
| Powiadomienia PayPal (webhooki) | **nie używamy**: aplikacja działa na `localhost`, bez publicznego adresu; serwer potwierdza płatność zaraz po zatwierdzeniu przez kupującego |
| Praca bez konta PayPal | tryb **`Fake`** (atrapa PayPala): domyślny w Development, używany w testach automatycznych |

## Przepływ

```
Organizator           Kapitan                   API TurniejePro                    PayPal (sandbox)
    │ tworzy turniej      │                            │                                   │
    │ z opłatą 50 zł ────────────────────────────────►│ EntryFee = 5000 gr                │
    │                     │ zgłasza drużynę ──────────►│ zgłoszenie: Oczekuje              │
    │                     │                            │ płatność: Nieopłacone             │
    │                     │ „Zapłać przez PayPal”      │                                   │
    │                     │ (przycisk JS SDK) ────────►│ POST …/payment/order ────────────►│ tworzy zamówienie
    │                     │                            │ (kwota z bazy, nie z przeglądarki)│ (CAPTURE, 50.00 PLN)
    │                     │◄────────── orderId ────────│◄──────────── orderId ─────────────│
    │                     │ okienko PayPal: logowanie kontem testowym kupującego, „Zapłać” │
    │                     │ onApprove ────────────────►│ POST …/payment/capture ──────────►│ pobiera pieniądze
    │                     │                            │ sprawdza COMPLETED, 50.00 PLN,    │
    │                     │◄──── status: Opłacone ─────│ custom_id = drużyna → Opłacone    │
    │ akceptuje ─────────────────────────────────────►│ tylko opłacone (inaczej 409)      │
    │ albo odrzuca ──────────────────────────────────►│ opłacone → refund ───────────────►│ zwrot
    │                                                  │ płatność: Zwrócona                │
```

## Kontrakt API

Kwoty w API są w złotych z dwoma miejscami po przecinku (`decimal`, np. `50.00`), w bazie w groszach (`int`, np. `5000`), bo SQLite nie ma dokładnego typu dziesiętnego. Waluta zawsze `"PLN"`.

### Turniej (KAN-296, KAN-297)

| Element | Zmiana |
|---|---|
| `CreateTournamentRequest`, `UpdateTournamentRequest` | nowe opcjonalne pole `EntryFee` (`decimal?`, 0–1000.00, najwyżej 2 miejsca po przecinku); brak lub `0` = turniej bezpłatny |
| `TournamentResponse`, `TournamentDetailsResponse`, `MyTournamentResponse` | `EntryFee` (`decimal`, `0` dla bezpłatnych) i `Currency` (`"PLN"`) |
| Edycja | `EntryFee` zmienia się tylko w szkicu; w innych statusach jak inne zablokowane pola: `400` (admin może, jeśli nikt jeszcze nie zapłacił) |

### Status płatności drużyny

`TeamResponse` i `MyTeamResponse` dostają pole `PaymentStatus`:

| Wartość | Znaczenie | Co pokazuje UI kapitanowi |
|---|---|---|
| `NotRequired` | turniej bezpłatny | nic |
| `Unpaid` | opłata wymagana, brak zakończonej płatności | przycisk „Zapłać przez PayPal” |
| `Paid` | płatność potwierdzona | „Opłacone” |
| `Refunded` | zgłoszenie odrzucone albo wycofane, pieniądze zwrócone | „Zwrócono” |

### Endpointy (KAN-299, KAN-306, KAN-308 i podsumowanie wpłat)

| Endpoint | Kto | Opis |
|---|---|---|
| `GET /api/v1/payments/config` | każdy | `{ clientId, currency, mode }` dla przycisku PayPal w Blazorze; `Secret` nigdy nie jest zwracany |
| `POST /api/v1/teams/{id}/payment/order` | kapitan drużyny (`PayEntryFee`) | tworzy zamówienie w PayPalu z kwotą z turnieju; zwraca `{ orderId, amount, currency }` |
| `POST /api/v1/teams/{id}/payment/capture` | kapitan drużyny (`PayEntryFee`) | body `{ orderId }`; serwer potwierdza płatność w PayPalu i zwraca `TeamPaymentResponse` |
| `GET /api/v1/teams/{id}/payment` | kapitan drużyny, organizator turnieju, admin | `TeamPaymentResponse`: `{ status, amount, currency, paidAt, refundedAt }` |
| `GET /api/v1/tournaments/{id}/payments/summary` | organizator turnieju, admin (`ManageTournament`) | [podsumowanie wpłat](#podsumowanie-wpłat-dla-organizatora) |
| `PATCH /api/v1/teams/{id}/accept` (istniejący) | organizator | w płatnym turnieju tylko dla `Paid`, inaczej `409` |
| `PATCH /api/v1/teams/{id}/reject` (istniejący) | organizator | dla `Paid` wykonuje zwrot w PayPalu i ustawia `Refunded` |
| `PATCH /api/v1/teams/{id}/withdraw` | kapitan drużyny (`WithdrawTeam`) | wycofanie przed startem; dla `Paid` zwrot jak przy odrzuceniu ([szczegóły](#wycofanie-zgłoszenia-przez-kapitana-kan-366-kan-367)) |

Odpowiedzi błędów (ProblemDetails, jak w [api-contracts.md](api-contracts.md#wyjątki-domenowe-i-globalna-obsługa-błędów)):

| Sytuacja | Kod |
|---|---|
| Brak logowania / nie kapitan tej drużyny | `401` / `403` |
| Drużyna nie istnieje | `404` |
| Turniej bezpłatny, turniej rozpoczęty albo zgłoszenie odrzucone lub wycofane | `400` |
| Zgłoszenie już opłacone | `409` |
| `orderId` nie należy do tej drużyny | `409` |
| PayPal nie potwierdził płatności (status inny niż `COMPLETED`, inna kwota lub waluta) | `400`, płatność `Failed` |
| PayPal niedostępny | `502` z komunikatem „Płatność chwilowo niedostępna” |
| Akceptacja nieopłaconego zgłoszenia w płatnym turnieju | `409` |

Ponowne wywołanie `capture` dla już potwierdzonej płatności zwraca `200` z tym samym stanem (idempotencja). Każde żądanie do PayPala ma nagłówek `PayPal-Request-Id` z identyfikatorem naszej płatności, więc powtórzone żądanie nie tworzy drugiego zamówienia ani drugiego zwrotu.

## Model danych (KAN-296, KAN-298)

- **`Tournament.EntryFee`**: `int`, kwota w groszach, domyślnie `0`.
- **Nowa tabela `Payments`** (jedna drużyna może mieć kilka prób płatności):

| Pole | Typ | Uwagi |
|---|---|---|
| `Id` | `Guid` | wysyłany do PayPala jako `PayPal-Request-Id` i `invoice_id` |
| `TeamId` | `Guid` | FK do drużyny |
| `Amount` | `int` | grosze, kopiowane z turnieju w chwili tworzenia zamówienia |
| `Currency` | `string(3)` | `PLN` |
| `Status` | enum | `Created` → `Completed` → `Refunded`; albo `Failed` |
| `PayPalOrderId` | `string` | z odpowiedzi „create order” |
| `PayPalCaptureId` | `string?` | z odpowiedzi „capture”, potrzebny do zwrotu |
| `CreatedAt`, `CompletedAt`, `RefundedAt` | `DateTimeOffset` | |

`PaymentStatus` drużyny wynika z jej najnowszej płatności i opłaty turnieju, więc nie trzymamy go osobno w `Teams`.

## Konfiguracja (KAN-288)

Sekcja `PayPal` w `appsettings.json` API:

| Klucz | Development | Gdzie |
|---|---|---|
| `PayPal:Mode` | `Fake` (domyślnie) albo `Sandbox` | `appsettings.json` (`Fake`), `Sandbox` włączamy w User Secrets |
| `PayPal:BaseUrl` | `https://api-m.sandbox.paypal.com` | `appsettings.json` |
| `PayPal:ClientId` | z aplikacji sandbox | User Secrets |
| `PayPal:Secret` | z aplikacji sandbox | **tylko** User Secrets, nigdy w repozytorium |
| `PayPal:Currency` | `PLN` | `appsettings.json` |

Zabezpieczenia:

- W trybie `Sandbox` API **odmawia startu**, jeśli `BaseUrl` nie wskazuje sandboxa (`api-m.sandbox.paypal.com`). Pomyłkowe użycie produkcyjnego PayPala jest więc niemożliwe.
- W trybie `Fake` żadne żądanie nie wychodzi do internetu.
- W trybie `Sandbox` brak `ClientId` albo `Secret` też zatrzymuje start z komunikatem, gdzie je ustawić.
- `Currency` musi być `PLN`.
- Kod rozmawia z PayPalem tylko przez interfejs `IPayPalClient` (utworzenie zamówienia, potwierdzenie, zwrot). Ma on dwie implementacje: prawdziwą (`HttpClient`, token OAuth 2.0 *client credentials* trzymany w pamięci do wygaśnięcia) i atrapę.

### Stan wdrożenia (KAN-288)

| Element | Plik |
|---|---|
| Opcje i walidacja przy starcie | `src/TurniejePro.API/Payments/PayPalOptions.cs` |
| Interfejs i modele | `src/TurniejePro.Domain/Payments/IPayPalClient.cs` |
| Prawdziwy klient (sandbox) | `src/TurniejePro.API/Payments/PayPalClient.cs`, cache tokenu `PayPalAccessTokenCache.cs`, kwoty `PayPalMoney.cs` |
| Atrapa (tryb `Fake`, w pamięci) | `src/TurniejePro.API/Payments/FakePayPalClient.cs` |
| Rejestracja w DI | `PaymentsServiceCollectionExtensions.AddPayPal` (w `Program.cs`) |
| `GET /api/v1/payments/config` | `src/TurniejePro.API/Controllers/PaymentsController.cs` |
| Błąd operatora → `502` | `PaymentProviderException` w `DomainExceptionHandler` |
| Testy | `tests/TurniejePro.Tests/PayPalConfigurationTests.cs`, `PayPalClientTests.cs` (poziomy A i B) |

Szczegóły klienta:

- Każde żądanie zmieniające stan ma nagłówek `PayPal-Request-Id` równy `Id` płatności, więc ponowione kliknięcie nie utworzy drugiego zamówienia, pobrania ani zwrotu.
- Gdy PayPal odpowie `ORDER_ALREADY_CAPTURED`, klient odczytuje zamówienie i zwraca jego stan zamiast błędu.
- Kwota idzie do PayPala jako tekst z kropką (`5000` groszy → `"50.00"`). Zamówienie ma `custom_id` = `Id` drużyny i `invoice_id` = `Id` płatności.
- Odmowy PayPala i błędy sieci kończą się `PaymentProviderException` (`502`) z polskim komunikatem; techniczna odpowiedź PayPala trafia tylko do logów.

Dla Blazora: gdy `GET /payments/config` zwróci `mode: "Fake"`, zamiast przycisku PayPal pokazujemy zwykły przycisk „Zapłać (tryb testowy)”, który od razu wywołuje `order` i `capture`. `clientId` jest wtedy `null`.

### Stan wdrożenia (KAN-299): utworzenie zamówienia

`POST /api/v1/teams/{id}/payment/order`, bez treści żądania. Odpowiedź `200 OK`:

```json
{ "orderId": "5O190127TN364715T", "amount": 50.00, "currency": "PLN" }
```

| Element | Plik |
|---|---|
| Endpoint | `src/TurniejePro.API/Controllers/TeamPaymentsController.cs` |
| Logika | `src/TurniejePro.Domain/Payments/TeamPaymentService.cs` |
| Polityka `PayEntryFee` (tylko kapitan) | `src/TurniejePro.API/Auth/TeamCaptainHandler.cs` |
| Odpowiedź | `src/TurniejePro.Contracts/Payments/PaymentOrderResponse.cs` |
| Testy | `tests/TurniejePro.Tests/PaymentOrderIntegrationTests.cs`, `TeamPaymentServiceTests.cs` |

Zasady:

- **Kwota** pochodzi z `Tournament.EntryFee` (złote) i jest zapisywana w płatności w groszach. Przeglądarka nie wysyła kwoty.
- **Kolejność:** najpierw zamówienie w PayPalu, potem zapis płatności (`Created` z `PayPalOrderId`). Gdy PayPal odmówi (`502`), w bazie nic nie zostaje.
- **Każde wywołanie to nowa próba płatności** z własnym zamówieniem (np. kapitan zamknął okienko PayPal i kliknął jeszcze raz). Nieopłacone próby zostają w stanie `Created` i nic nie blokują. Gdy drużyna opłaci już jedno zamówienie, `capture` drugiego kończy się `409` bez pobierania pieniędzy (KAN-306).
- **`200`, a nie `201`:** zamówienie nie jest zasobem, który klient później pobiera; stan płatności pokaże `GET /teams/{id}/payment` (KAN-306).
- **Błędy:** `401` bez logowania, `403` dla każdego poza kapitanem (także organizatora i admina), `404` nieznana drużyna, `400` turniej bezpłatny, rozpoczęty albo zgłoszenie odrzucone, `409` zgłoszenie już opłacone, `502` PayPal niedostępny.
- **Testy** zawsze działają w trybie `Fake` (`CustomWebApplicationFactory` wymusza `PayPal:Mode=Fake`), nawet gdy ktoś ma w User Secrets tryb `Sandbox`.
- Pole `EntryFee` w żądaniach i odpowiedziach turnieju dochodzi w KAN-297; do tego czasu opłatę ustawia się w bazie albo w testach przez `Tournament.UpdateEntryFee`.

### Stan wdrożenia (KAN-306): potwierdzenie płatności i status wpłaty

| Endpoint | Kto | Odpowiedź |
|---|---|---|
| `POST /api/v1/teams/{id}/payment/capture`, body `{ "orderId": "…" }` | kapitan (`PayEntryFee`) | `200` + `TeamPaymentResponse` |
| `GET /api/v1/teams/{id}/payment` | kapitan, organizator turnieju, admin | `200` + `TeamPaymentResponse` |
| `PATCH /api/v1/teams/{id}/accept` (zmiana) | organizator, admin | w płatnym turnieju nieopłacone zgłoszenie: `409` „Zgłoszenie nieopłacone”; odrzucone i nieopłacone: przywrócenie do `Pending` (`200`) |

```json
{ "status": "Paid", "amount": 50.00, "currency": "PLN", "paidAt": "2026-11-30T18:05:12+00:00", "refundedAt": null }
```

`TeamResponse` (wszystkie endpointy drużyn) i `MyTeamResponse` mają nowe pole `paymentStatus`: `NotRequired`, `Unpaid`, `Paid` albo `Refunded`. Stan nie jest zapisywany osobno: wylicza go `TeamPaymentState.For` z płatności drużyny i opłaty turnieju (potwierdzona płatność → `Paid`, inaczej zwrot przy odrzuconym zgłoszeniu → `Refunded`, inaczej `Unpaid` albo `NotRequired`; przywrócone zgłoszenie po zwrocie jest znów `Unpaid`).

Jak działa `capture` (`TeamPaymentService.CaptureAsync`):

1. Szuka płatności drużyny z tym `orderId`. Brak → `409` („zamówienie nie należy do tej drużyny”).
2. Płatność już potwierdzona albo zwrócona → zwraca jej stan bez kontaktu z PayPalem (idempotencja). Nieudana próba → `400` („kliknij Zapłać jeszcze raz”).
3. Te same reguły co przy zamówieniu: turniej bezpłatny, rozpoczęty, zgłoszenie odrzucone → `400`; drużyna opłaciła już **inne** zamówienie → `409`. Pieniądze nie są wtedy pobierane, bo zatwierdzone, ale niepobrane zamówienie PayPal po prostu wygasa.
4. Pobiera pieniądze w PayPalu i sprawdza odpowiedź: status `COMPLETED`, numer pobrania, kwota i waluta jak w płatności, `custom_id` = ta drużyna. Coś się nie zgadza → płatność `Failed`, `400` z komunikatem.
5. Wszystko się zgadza → płatność `Completed` z `PayPalCaptureId` (potrzebny do zwrotu w KAN-308) i `CompletedAt`.

Błędy PayPala (np. kapitan nie zatwierdził płatności w okienku: „Płatność nie została zatwierdzona w okienku PayPal.”) to `502`, a płatność zostaje `Created`, więc można spróbować jeszcze raz.

Ograniczenia, świadomie pominięte w projekcie studenckim:

- Dwa równoczesne `capture` dwóch różnych zamówień tej samej drużyny (w tej samej chwili) mogą pobrać pieniądze dwa razy. Odrzucenie zgłoszenia zwraca wtedy obie wpłaty (KAN-308); przy akceptacji nadwyżkę trzeba zwrócić ręcznie w panelu sandboxa.
- Status `PENDING` (płatność w weryfikacji, w sandboxie praktycznie nie występuje) traktujemy jak nieudany; bez webhooków PayPala nie dowiemy się o późniejszym zaksięgowaniu.

Pliki: `TeamPaymentsController` (endpointy), `TeamPaymentService.CaptureAsync`, `Domain/Payments/TeamPaymentState.cs`, kontrakty `CapturePaymentRequest`, `TeamPaymentResponse`, `TeamPaymentStatus`; testy `PaymentCaptureIntegrationTests.cs`, `TeamPaymentServiceTests.cs`.

### Stan wdrożenia (KAN-308): zwrot przy odrzuceniu

`PATCH /api/v1/teams/{id}/reject` (organizator turnieju, admin) dla opłaconego zgłoszenia:

1. Te same sprawdzenia co wcześniej (drużyna i turniej istnieją, uprawnienia, turniej nierozpoczęty).
2. `TeamPaymentService.RefundAsync` zwraca w PayPalu **każdą** potwierdzoną płatność drużyny (`POST /v2/payments/captures/{captureId}/refund`, pełna kwota, `PayPal-Request-Id` = `Id` płatności).
3. Dopiero gdy PayPal przyjął wszystkie zwroty (`COMPLETED` albo `PENDING`), płatności dostają `Refunded`, `PayPalRefundId` i `RefundedAt`, a zgłoszenie `Rejected`. Zapis jest jeden, wspólny.
4. Odpowiedź `200` z `TeamResponse`: `status: Rejected`, `paymentStatus: Refunded`.

| Sytuacja | Wynik |
|---|---|
| Zgłoszenie nieopłacone (albo turniej bezpłatny) | zwykłe odrzucenie, bez kontaktu z PayPalem |
| Zgłoszenie zaakceptowane i opłacone | odrzucenie ze zwrotem (zanim turniej się rozpocznie) |
| Ponowne odrzucenie | `200`, drugi zwrot się nie wykonuje |
| PayPal odmówi albo nie odpowiada | `502`, zgłoszenie i płatność bez zmian, można spróbować ponownie |
| Kapitan po zwrocie próbuje zapłacić | `400`, zgłoszenie odrzucone |
| Organizator klika „Akceptuj” przy odrzuconym, nieopłaconym zgłoszeniu (np. odrzucił przez pomyłkę) | `200`, zgłoszenie wraca do `Pending` z `paymentStatus: Unpaid`; kapitan płaci ponownie (nowa płatność), potem organizator akceptuje |

Jeśli PayPal wykona zwrot, a zapis w bazie się nie uda, ponowne odrzucenie wyśle ten sam `PayPal-Request-Id`, więc PayPal odpowie tym samym zwrotem zamiast zwracać pieniądze drugi raz.

W panelu organizatora („Zgłoszenia drużyn”) płatny turniej ma kolumnę „Wpisowe” (Opłacone / Nieopłacone / Zwrócono), a odrzucenie opłaconego zgłoszenia wymaga potwierdzenia („…pieniądze wrócą do kapitana przez PayPal. Odrzucić zgłoszenie?”).

Pliki: `TeamsController.RejectTeam`, `TeamPaymentService.RefundAsync`; testy `PaymentRefundIntegrationTests.cs`, `TeamPaymentServiceTests.cs`.

Test E2E (KAN-371): `tests/TurniejePro.E2E/EntryFeeRefundTests.cs`. Kapitan opłaca wpisowe przez API (tryb `Fake`), a w przeglądarce organizator odrzuca zgłoszenie w panelu „Zgłoszenia drużyn”: potwierdza okno z pytaniem o zwrot i widzi „Odrzucona” oraz „Zwrócono”. Test sprawdza też w API, że płatność ma status `Refunded`, a podsumowanie wpłat pokazuje zwrot 50 zł i zero zebranych, oraz że kapitan widzi w „Moich drużynach” odrzucone zgłoszenie ze zwróconym wpisowym.

### Wycofanie zgłoszenia przez kapitana (KAN-366, KAN-367)

`PATCH /api/v1/teams/{id}/withdraw` (tylko kapitan drużyny, polityka `WithdrawTeam`) wycofuje zgłoszenie przed startem turnieju. Działa tak samo jak odrzucenie: opłacone wpisowe wraca najpierw przez PayPal (`TeamPaymentService.RefundAsync`), a dopiero potem zgłoszenie dostaje status `Withdrawn`.

| Sytuacja | Wynik |
|---|---|
| Zgłoszenie oczekujące lub zaakceptowane, bez wpłaty (albo turniej bezpłatny) | `200`, status `Withdrawn`, bez kontaktu z PayPalem |
| Zgłoszenie opłacone | `200`, zwrot w PayPalu, płatność `Refunded`, `paymentStatus: Refunded` |
| PayPal odmówi zwrotu albo nie odpowiada | `502`, zgłoszenie i płatność bez zmian; ponowienie wyśle ten sam `PayPal-Request-Id` |
| Turniej rozpoczęty | `400` |
| Zgłoszenie już odrzucone albo wycofane | `400` |
| Organizator, admin albo ktoś obcy | `403` (wycofać może tylko kapitan) |
| Brak logowania / nieznana drużyna | `401` / `404` |

Skutki wycofania:

- Drużyna znika z publicznej listy uczestników (`GET /api/v1/teams/tournament/{id}`), ale kapitan dalej widzi ją w „Moich drużynach” ze statusem „Wycofane” i wpisowym „Zwrócono”.
- Zwalnia miejsce w limicie drużyn i nazwę: można zgłosić drużynę o tej samej nazwie. Odrzucone zgłoszenie trzyma nazwę, bo organizator może je przywrócić; wycofanego przywrócić się nie da (akceptacja i odrzucenie dają `409`).
- Nie da się go już opłacić: nowe zamówienie i potwierdzenie zamówienia utworzonego przed wycofaniem dają `400`, więc PayPal nie pobierze pieniędzy.
- W [podsumowaniu wpłat](#podsumowanie-wpłat-dla-organizatora) opłacone i wycofane zgłoszenie liczy się do `RefundedTeams` i `RefundedAmount`, a wycofane bez wpłaty nie liczy się wcale.

Testy: `TeamWithdrawalIntegrationTests` (endpoint) i `TeamWithdrawalPaymentsIntegrationTests` (podsumowanie wpłat, płatność rozpoczęta przed wycofaniem, widok kapitana, nazwa i miejsce).

### Usunięcie turnieju z opłaconymi drużynami (KAN-343)

`DELETE /api/v1/tournaments/{id}` (organizator turnieju, admin) najpierw zwraca w PayPalu każdą opłaconą drużynę, a dopiero potem kasuje turniej (drużyny i płatności znikają kaskadowo, więc bez zwrotu pieniądze zostałyby u nas bez śladu).

1. Dla każdej drużyny z `IsPaid` wywoływane jest `TeamPaymentService.RefundAsync`, a zmiany zapisują się po każdej drużynie.
2. Dopiero po wszystkich zwrotach turniej jest usuwany.
3. Płatności już zwrócone są pomijane, więc ponowne usunięcie nie wywołuje PayPala.

| Sytuacja | Wynik |
|---|---|
| Brak opłaconych drużyn (lub turniej bezpłatny) | `204`, bez kontaktu z PayPalem |
| Opłacone drużyny, zwroty przyjęte | `204`, turniej usunięty |
| PayPal odmówi zwrotu albo nie odpowiada | `502`, turniej i płatności bez zmian; zwroty, które już przeszły, zostają zapisane, a ponowne usunięcie wyśle te same `PayPal-Request-Id` |

Wybrany jest wariant „najpierw zwrot, potem usunięcie”, a nie blokada usunięcia: organizator nie musi ręcznie odrzucać każdej drużyny, a żadna wpłata nie znika bez zwrotu. Drużyny nieopłacone, odrzucone i wycofane (ich wpłaty zwrócono wcześniej) nie wymagają kontaktu z PayPalem. Zamówienie rozpoczęte przed usunięciem, ale niepotwierdzone, nie pobierze już pieniędzy, bo potwierdzenie dla nieistniejącej drużyny daje `404`.

Potwierdzenie w panelu organizatora podaje liczbę drużyn z opłaconym wpisowym i informuje, że wpłaty zostaną zwrócone przez PayPal. Testy: `TournamentDeleteWithPaymentsIntegrationTests` (opłacona, nieopłacona, zwrócona, odrzucona, kilka drużyn naraz, błąd PayPala przy drugiej drużynie i ponowienie, rozpoczęte zamówienie, brak uprawnień).

### Oczekujące zgłoszenia a start turnieju (KAN-346)

Start turnieju zamyka rozpatrywanie zgłoszeń (akceptacja i odrzucenie dają potem `400`). Gdyby turniej wystartował z oczekującym, opłaconym zgłoszeniem, drużyna zostałaby bez miejsca i bez zwrotu. Dlatego **wygenerowanie terminarza** (`POST /api/v1/tournaments/{id}/schedule`) i **ręczny start** (`PATCH /api/v1/tournaments/{id}/start`) zwracają `400`, dopóki w turnieju są zgłoszenia oczekujące (opłacone i nieopłacone). Komunikat podaje ich liczbę i liczbę opłaconych, np. „Najpierw rozpatrz zgłoszenia czekające na decyzję: 1 (w tym opłaconych: 1)…”. Organizator akceptuje zgłoszenie (drużyna wchodzi do terminarza) albo je odrzuca (opłacone dostaje zwrot), a potem generuje terminarz.

Wybrany jest wariant (b) z zadania (blokada), a nie automatyczne odrzucenie: decyzja o każdej drużynie zostaje u organizatora, a zwrot następuje tylko po jego świadomym odrzuceniu. Testy: `PendingTeamsAtStartIntegrationTests`, `ScheduleIntegrationTests`.

### Przycisk PayPal w Blazorze (KAN-307)

`wwwroot/js/paypal.js` wczytuje PayPal JS SDK z `disable-funding=blik,p24,card`: projekt obsługuje tylko płatność kontem PayPal. Serwer tworzy zamówienie dla źródła `paypal` (`payment_source.paypal`), więc BLIK, Przelewy24 czy karta i tak by się nie powiodły. Komponent `EntryFeePayment` w trybie `Fake` pokazuje zamiast niego przycisk „Zapłać (tryb testowy)”.

## Testowanie bez prawdziwych pieniędzy

| Poziom | Co sprawdza | Gdzie | Pieniądze |
|---|---|---|---|
| **A. Atrapa (`Fake`)** | cała logika: statusy, uprawnienia, kwoty, idempotencja, akceptacja tylko opłaconych, zwrot | testy automatyczne w CI, praca lokalna bez konta PayPal | żadne |
| **B. Prawdziwy klient na atrapie serwera PayPala** | że wysyłamy poprawne żądania (adresy, nagłówki, JSON) i rozumiemy odpowiedzi PayPala, także błędne; atrapa `HttpMessageHandler` z odpowiedziami w formacie PayPal Orders v2 / Payments v2, osobno dla samego klienta i dla całego API | testy automatyczne w CI | żadne |
| **C. Sandbox PayPala** | prawdziwe okienko PayPal, logowanie kontem testowym, zwrot widoczny w panelu sandboxa | ręcznie, przed demo | fikcyjne saldo sandboxa |

### Stan wdrożenia (KAN-309): testy płatności z podstawionym klientem PayPal

Testy poziomu A (tryb `Fake`) powstały razem z funkcjami (`PaymentOrderIntegrationTests`, `PaymentCaptureIntegrationTests`, `PaymentRefundIntegrationTests`, `TeamPaymentServiceTests`, `PayPalConfigurationTests`), a poziomu B dla samego klienta razem z KAN-288 (`PayPalClientTests`). KAN-309 dodaje to, czego brakowało:

| Plik testów | Co sprawdza |
|---|---|
| `PaymentsWithStubbedPayPalTests` | prawdziwy `PayPalClient` przez **całe API** (kontroler → serwis → klient HTTP → atrapa serwera PayPala `PayPalSandboxStub`): cała droga zamówienie → zatwierdzenie → `capture` → akceptacja oraz odrzucenie ze zwrotem; kwota, `custom_id`, `invoice_id` i `PayPal-Request-Id` w żądaniu pochodzą z bazy; wszystkie żądania idą po https do `api-m.sandbox.paypal.com` z danymi aplikacji z konfiguracji; `capture` przed zatwierdzeniem, pobranie z inną kwotą, walutą, drużyną albo statusem `DECLINED`/`PENDING`, powtórzone `capture` (bez drugiego pobrania), pieniądze pobrane przez PayPal bez zapisu u nas (odzyskanie), awaria i brak połączenia z PayPalem (`502`, brak zapisanej płatności, żadnych szczegółów technicznych w odpowiedzi), token, który wygasł, nieudany zwrot i jego ponowienie z tym samym kluczem idempotencji |
| `PayPalClientContractGapsTests` | klient bez API: przekroczenie czasu oczekiwania i anulowanie przez wywołującego (nie jest opakowane w błąd płatności), odpowiedzi 2xx, które nie są JSON-em albo nie mają wymaganych pól, komunikaty dla poszczególnych odmów PayPala, ucieczka identyfikatorów w adresie, odczyt już pobranego zamówienia, różne kształty odpowiedzi z pobrania, jeden token przy równoległych żądaniach |
| `PayPalClientTests` (dopisane w KAN-309) | odpowiedzi PayPala o nieoczekiwanym kształcie: JSON niebędący obiektem (także w odpowiedzi odmownej, w tokenie i przy odczycie zamówienia po `ORDER_ALREADY_CAPTURED`), pola o złym typie, zagnieżdżone elementy o złym kształcie, kwota, której nie da się odczytać, brak pobrania w odpowiedzi, czas ważności tokenu, którego nie da się odczytać; wszystkie dają `PaymentProviderException`, nie zwykły wyjątek |
| `PayPalSecretsNotInRepositoryTests` | kryterium 7 epiku, „`Secret` nie występuje w repozytorium”: w konfiguracji w repozytorium nie ma `PayPal:Secret` ani `PayPal:ClientId`, a tryb to `Fake`; żaden plik tekstowy nie przypisuje im prawdziwej wartości (wzorce typu `<secret>` w dokumentacji są dozwolone); w repozytorium nie ma plików z lokalnymi sekretami; projekt API ma `UserSecretsId`. Test nie zna żadnych prawdziwych danych i nie wypisuje wartości, tylko plik, linię i nazwę klucza |

Jak to działa: `PayPalStubFactory` uruchamia API z `PayPal:Mode=Sandbox` i wymyślonymi danymi aplikacji, a prawdziwemu `PayPalClient` podstawia zamiast sieci `PayPalSandboxStub`. Atrapa pamięta zamówienia, pobrania i zwroty, sprawdza dane aplikacji i token, wymaga zatwierdzenia zamówienia przed pobraniem i zachowuje idempotencję po `PayPal-Request-Id`. Kwotę, walutę i drużynę odpowiedzi bierze z żądania utworzenia zamówienia, więc potwierdzenie płatności po stronie serwera sprawdzane jest na prawdziwych danych, nie zapisanych na sztywno. Testy nie łączą się z internetem i nie potrzebują konta PayPal; uruchomienie samych testów płatności:

```bash
dotnet test --filter "FullyQualifiedName~Payment|FullyQualifiedName~PayPal"
```

Kryteria akceptacji epiku a testy automatyczne:

| Kryterium | Pokrycie |
|---|---|
| 1. Turniej z opłatą, zmiana tylko w szkicu | opłata i jej zmiana tylko w szkicu: `TournamentTests` (domena). **Brak testu przez API**: `EntryFee` w żądaniach tworzenia i edycji turnieju dojdzie z KAN-297, do tego czasu testy płatności ustawiają opłatę w bazie |
| 2. Zgłoszenie i płatność kontem testowym | `PaymentCaptureIntegrationTests` (`Fake`), `PaymentsWithStubbedPayPalTests` (klient HTTP). Samo okienko PayPal sprawdza się ręcznie (poziom C), do czasu KAN-307 |
| 3. Akceptacja tylko opłaconych | `PaymentCaptureIntegrationTests`, `PaymentsWithStubbedPayPalTests` |
| 4. Odrzucenie opłaconego zwraca pieniądze | `PaymentRefundIntegrationTests`, `PaymentsWithStubbedPayPalTests` |
| 5. Podsumowanie wpłat | **Brak**: endpoint podsumowania wpłat jeszcze nie istnieje (zadanie Radosława i Bartłomieja z kroku 5) |
| 6. Turniej bezpłatny działa jak dawniej | `PaymentCaptureIntegrationTests` (`Accept_InFreeTournament_StillWorksWithoutPayment`, `NotRequired`), `PaymentOrderIntegrationTests` (`FreeTournament_Gets400`) |
| 7. Testy bez dostępu do PayPala, `Secret` poza repozytorium | cały zestaw działa na atrapach w CI; `PayPalSecretsNotInRepositoryTests` |

Odpowiedzi PayPala o nieoczekiwanym kształcie (znalezione przy pisaniu tych testów i poprawione w tym samym zadaniu): gdy PayPal odpowie JSON-em, który nie jest obiektem (tablica, napis, liczba), polem o złym typie (np. `id` jako liczba, `purchase_units` jako obiekt) albo kwotą, której nie da się odczytać, `PayPalClient` zgłasza `PaymentProviderException`, więc API odpowiada `502`, zgłoszenie i płatność zostają bez zmian i można spróbować ponownie. Wcześniej leciał z tego zwykły wyjątek i `500`. Brak pobrania w odpowiedzi (brak `captures` albo pusta tablica) to nie błąd: zamówienie jest wtedy zgłaszane ze swoim statusem, bez kwoty i bez identyfikatora pobrania, więc serwis oznacza próbę płatności jako nieudaną (`400`) i kapitan może zapłacić jeszcze raz. Odpowiedź odmowna o dziwnym kształcie daje zwykły komunikat „PayPal odrzucił operację” bez kodu problemu.

### Test E2E płatności w trybie Fake (KAN-370)

`tests/TurniejePro.E2E/EntryFeePaymentTests.cs` sprawdza w przeglądarce (Playwright) płatność wpisowego w trybie `Fake`. Konta, turniej z wpisowym 50 zł i zgłoszenie drużyny powstają przez API, a w przeglądarce:

1. Organizator widzi zgłoszenie jako „Nieopłacone”, a „Akceptuj” kończy się komunikatem, że kapitan musi najpierw zapłacić.
2. Kapitan w „Moich drużynach” klika „Zapłać (tryb testowy)” i widzi „Płatność została potwierdzona” oraz „Opłacone”.
3. Organizator po ponownym otwarciu panelu widzi „Opłacone” i akceptuje zgłoszenie.

Na końcu test sprawdza w podsumowaniu wpłat, że zebrano 50 zł. Uruchamia się jak pozostałe testy E2E (README, „Testy E2E (Playwright)”).

### Jak przygotować sandbox (jedna osoba w zespole)

1. Załóż darmowe konto deweloperskie na **developer.paypal.com** (wystarczy zwykłe konto PayPal).
2. **Apps & Credentials → Sandbox → Create App**. Skopiuj `Client ID` i `Secret`.
3. **Testing Tools → Sandbox Accounts**: PayPal tworzy dwa konta testowe – *Business* (sprzedawca, czyli nasza aplikacja) i *Personal* (kupujący z fikcyjnym saldem). Hasło konta kupującego ustawisz w szczegółach konta.
4. U siebie, w głównym folderze repozytorium:

   ```bash
   dotnet user-secrets set "PayPal:ClientId" "<client-id>" --project src/TurniejePro.API
   dotnet user-secrets set "PayPal:Secret" "<secret>" --project src/TurniejePro.API
   dotnet user-secrets set "PayPal:Mode" "Sandbox" --project src/TurniejePro.API
   ```

5. Dane konta testowego kupującego (e-mail i hasło sandboxa) przekaż zespołowi poza repozytorium. To konto bez prawdziwych pieniędzy, ale i tak nie wpisujemy go do kodu.

### Scenariusz ręcznego testu (sandbox)

1. Organizator tworzy turniej z opłatą 50 zł i otwiera zapisy.
2. Kapitan zgłasza drużynę: status „Oczekuje”, płatność „Nieopłacone”. Organizator próbuje zaakceptować → komunikat o braku płatności.
3. Kapitan klika „Zapłać przez PayPal”, loguje się kontem testowym kupującego, zatwierdza → „Opłacone”.
4. W panelu sandboxa (konto *Business* → Activity) widać wpłatę 50,00 PLN.
5. Organizator akceptuje zgłoszenie; drugą drużynę (też opłaconą) odrzuca → „Zwrócono”, w panelu sandboxa widać zwrot.
6. Podsumowanie wpłat turnieju: 2 wpłaty, zebrano 100,00 zł, zwrócono 50,00 zł.

## Podsumowanie wpłat dla organizatora

Organizator widzi w panelu turnieju (i w skrócie w „Moich turniejach”), ile zebrał. Bez żadnych przelewów: w modelu A pieniądze są na koncie aplikacji, a podsumowanie mówi, ile z nich należy się organizatorowi.

`GET /api/v1/tournaments/{id}/payments/summary` → `PaymentSummaryResponse`:

| Pole | Znaczenie |
|---|---|
| `EntryFee` | aktualna opłata za zgłoszenie w złotych (`0` w bezpłatnym turnieju) |
| `PaidTeams` | drużyny z płatnością `Completed` (aktualnie opłacone), oczekujące i zaakceptowane |
| `UnpaidTeams` | zgłoszenia oczekujące lub zaakceptowane bez potwierdzonej płatności; odrzucone i wycofane bez wpłaty się nie liczą |
| `RefundedTeams` | zgłoszenia odrzucone albo wycofane, którym zwrócono wpłatę (status `Refunded` drużyny) |
| `CollectedAmount` | suma wpłat `Completed`, czyli pieniądze należne organizatorowi (zwrócone się nie liczą) |
| `RefundedAmount` | suma wpłat `Refunded` |
| `Currency` | `PLN` |

### Stan wdrożenia: endpoint podsumowania

- Endpoint: `TournamentPaymentsController`, polityka `ManageTournament` (organizator turnieju i administrator). Kapitan i inni zalogowani dostają `403`, niezalogowany `401`, nieznany turniej `404`.
- Liczenie: `TournamentPaymentSummary.For` w domenie. Liczby drużyn wynikają ze stanu opłaty każdej drużyny (ten sam `TeamPaymentState`, który widać w kolumnie „Wpisowe”), a kwoty z samych płatności.
- Zebrana kwota to faktycznie zapłacone pieniądze, nie liczba drużyn razy opłata. Gdy administrator zmieni opłatę po wpłatach, `EntryFee` pokazuje nową opłatę, a `CollectedAmount` dalej starą sumę wpłat.
- Zamówienia porzucone (`Created`) i nieudane (`Failed`) nie są pieniędzmi i się nie liczą.
- Przywrócone zgłoszenie po zwrocie jest znowu `UnpaidTeams`, a jego zwrot zostaje w `RefundedAmount`. Po ponownej zapłacie drużyna liczy się raz jako `PaidTeams`, a obie kwoty są w sumach.
- Bezpłatny turniej zwraca `200` z zerami, więc UI może pokazać kartę tylko wtedy, gdy `EntryFee > 0`.
- Przykład: opłata 50 zł, jedna drużyna opłacona, jedna czeka na zapłatę, jedna odrzucona ze zwrotem, jedna odrzucona bez wpłaty:

  ```json
  { "entryFee": 50.0, "paidTeams": 1, "unpaidTeams": 1, "refundedTeams": 1,
    "collectedAmount": 50.0, "refundedAmount": 50.0, "currency": "PLN" }
  ```

- Testy: `TournamentPaymentSummaryTests` (domena, wszystkie kombinacje stanów) i `PaymentSummaryIntegrationTests` (zamówienia, pobrania i zwroty przez API w trybie `Fake`, uprawnienia, JSON).

## Model rozliczeń i uwaga prawna

**W projekcie stosujemy model A**: kapitan płaci aplikacji (jedno konto sprzedawcy w sandboxie), a organizator widzi podsumowanie wpłat. Wypłat dla organizatorów nie realizujemy.

> **Uwaga: na produkcji model A wymagałby licencji i wielu formalności. Ten opis nie jest poradą prawną, tylko zarysem do projektu.**
>
> Przyjmowanie pieniędzy od uczestników i przekazywanie ich organizatorom to w Unii Europejskiej **usługa płatnicza** w rozumieniu dyrektywy **PSD2** (2015/2366), wdrożonej w Polsce **ustawą z 19 sierpnia 2011 r. o usługach płatniczych**. Prowadzenie takiej działalności wymaga zwykle:
>
> - **zezwolenia KNF** na działalność krajowej instytucji płatniczej albo wpisu do rejestru małych instytucji płatniczych (z limitami obrotów) lub działania jako agent podmiotu licencjonowanego; wyjątki (np. dla agenta handlowego) są wąskie i trzeba je ocenić z prawnikiem,
> - obowiązków z **ustawy o przeciwdziałaniu praniu pieniędzy oraz finansowaniu terroryzmu** (weryfikacja tożsamości klientów – KYC, monitorowanie transakcji, zgłaszanie podejrzanych),
> - **wydzielenia i ochrony środków klientów** (pieniądze organizatorów nie mogą mieszać się z pieniędzmi firmy),
> - **firmowego konta PayPal** przeszłego przez weryfikację PayPala oraz akceptacji jego regulaminu dla sprzedawców,
> - **regulaminu serwisu i polityki zwrotów** zgodnych z **ustawą o prawach konsumenta**, a przy danych osobowych także z **RODO**,
> - rozliczeń **podatkowych** (ewidencja sprzedaży, faktury lub paragony, VAT od usług platformy).
>
> Dlatego prawdziwe serwisy turniejowe zwykle **nie trzymają cudzych pieniędzy**: korzystają z rozwiązania typu marketplace u operatora płatności (np. **PayPal Commerce Platform**), gdzie każdy organizator podłącza własne konto sprzedawcy i to operator, a nie serwis, przekazuje pieniądze. Ewentualnie płatność trafia od razu do organizatora (pole `payee` w zamówieniu). Wybór i wdrożenie takiego modelu to poza zakresem projektu.

## Podział pracy i kolejność

| Krok | Zadanie | Kto | Zależy od |
|---|---|---|---|
| 1 | KAN-282 Decyzja i dokumentacja (ten dokument) | Radosław Kawa | — |
| 2 | KAN-288 Konfiguracja sandbox, sekrety, `IPayPalClient` z atrapą | Radosław Kawa | 1 |
| 2 | KAN-296 `EntryFee` w turnieju + migracja | Adam Bednarski | 1 |
| 2 | KAN-298 Model `Payment` + migracja | Adam Bednarski | 1 |
| 3 | KAN-297 Opłata w formularzu tworzenia turnieju | Bartłomiej Latocha | 296 |
| 3 | KAN-299 Endpoint utworzenia zamówienia | Radosław Kawa | 288, 296, 298 |
| 4 | KAN-306 Potwierdzenie płatności, status wpłaty, akceptacja tylko opłaconych | Radosław Kawa | 299 |
| 4 | KAN-307 Przycisk PayPal w Blazorze (JS SDK, JS interop) | Bartłomiej Latocha | kontrakt z tego dokumentu |
| 5 | KAN-308 Zwrot przy odrzuceniu opłaconego zgłoszenia | Radosław Kawa | 306 |
| 5 | Podsumowanie wpłat: endpoint + widok w panelu organizatora (nowe zadanie) | Radosław Kawa, Bartłomiej Latocha | 306 |
| — | KAN-309 Testy płatności (poziomy A i B), patrz [Stan wdrożenia (KAN-309)](#stan-wdrożenia-kan-309-testy-płatności-z-podstawionym-klientem-paypal) | Paweł Szczypior | 299–308 |

Frontend może zaczynać od razu, bo kontrakt jest opisany powyżej, a w trybie `Fake` backend odpowiada bez konta PayPal.

## Kryteria akceptacji epiku

Na czystej bazie, w trybie `Sandbox`:

1. Organizator tworzy turniej z opłatą; opłatę może zmienić tylko w szkicu.
2. Kapitan zgłasza drużynę i płaci przyciskiem PayPal kontem testowym; zgłoszenie zmienia się na „Opłacone”.
3. Organizator nie może zaakceptować nieopłaconego zgłoszenia w płatnym turnieju (komunikat), a opłacone akceptuje.
4. Odrzucenie opłaconego zgłoszenia zwraca pieniądze (widać w panelu sandboxa) i ustawia „Zwrócono”.
5. Podsumowanie wpłat pokazuje liczbę wpłat, zebraną kwotę i zwroty.
6. Turniej bezpłatny działa jak przed wprowadzeniem płatności.
7. Testy automatyczne (tryb `Fake` i nagrane odpowiedzi) przechodzą w CI bez dostępu do PayPala; `Secret` nie występuje w repozytorium.

## Historia decyzji

| Data | Decyzja | Zadanie |
|---|---|---|
| 28.11.2026 | PayPal Orders v2 w trybie sandbox; potwierdzenie płatności po stronie serwera; bez webhooków | KAN-282 |
| 28.11.2026 | Model rozliczeń A: wpłaty na konto aplikacji, organizator widzi podsumowanie wpłat, bez wypłat | KAN-282 |
| 28.11.2026 | Kolejność: zgłoszenie → płatność → akceptacja; odrzucenie opłaconego = zwrot | KAN-282 |
| 28.11.2026 | Opłata zmieniana tylko w szkicu; kwoty w groszach w bazie, w złotych w API; waluta PLN | KAN-282 |
| 28.11.2026 | Tryb `Fake` (atrapa PayPala) domyślny w Development i w testach | KAN-282 |
| 11.12.2026 | Usunięcie turnieju: najpierw zwrot wszystkich opłaconych zgłoszeń, potem usunięcie; błąd PayPala = `502` i turniej zostaje | KAN-343 |
| 11.12.2026 | Generowanie terminarza i ręczny start zablokowane (`400`), dopóki są oczekujące zgłoszenia; komunikat podaje liczbę opłaconych | KAN-346 |
