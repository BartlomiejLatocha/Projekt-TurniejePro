# Statystyki drużyn

> KAN-327. Definicje metryk dla statystyk i rankingu drużyn. Liczy je serwis z KAN-328, zwraca endpoint z KAN-329, pokazuje widok z KAN-330.

## Zakres

Statystyki liczymy **w obrębie jednego turnieju**. Drużyna (`Team`) należy do jednego turnieju i w modelu nie ma niczego, co łączyłoby „tę samą” drużynę z różnych turniejów (nazwa ani kapitan tego nie gwarantują). Ranking przez wszystkie turnieje wymagałby zmiany modelu danych i nie wchodzi w ten zakres.

**Drużyny:** tylko zaakceptowane (`TeamRegistrationStatus.Accepted`), tak jak w tabeli. Drużyna zaakceptowana, która nie rozegrała jeszcze meczu, też jest na liście.

## Które mecze się liczą

Te same co w [tabeli](standings.md#które-mecze-się-liczą): zakończone (`Finished`), z wpisanym wynikiem, w których grają dwie różne drużyny z listy.

| Mecz | Liczy się |
|---|---|
| zakończony z wynikiem, obie drużyny zaakceptowane | tak |
| zaplanowany, w toku, odwołany | nie |
| wolny los (`IsBye`) | nie: to nie jest mecz, nie daje wygranej ani punktów |
| z drużyną jeszcze nieustaloną („do ustalenia”) | nie |
| z drużyną, która nie jest (już) zaakceptowana | nie, także dla jej przeciwnika |

**Faza grupowa i puchar (`GroupsAndCup`):** liczą się mecze **obu faz**. Dlatego statystyki różnią się od tabeli grupy, która bierze tylko mecze grupowe.

Wynik poprawiony przez organizatora zmienia statystyki od razu: liczymy je na bieżąco z meczów i niczego nie zapisujemy.

## Metryki

Nazwy pól to rekord `TeamStatistics` z przestrzeni nazw `TurniejePro.Domain.Statistics`.

| Metryka | Pole | Definicja | Bez rozegranych meczów |
|---|---|---|---|
| Rozegrane mecze | `Played` | liczba policzonych meczów drużyny | 0 |
| Wygrane | `Won` | mecze, w których drużyna zdobyła więcej niż przeciwnik | 0 |
| Remisy | `Drawn` | mecze z równym wynikiem | 0 |
| Porażki | `Lost` | mecze, w których drużyna zdobyła mniej niż przeciwnik | 0 |
| Zdobyte bramki (punkty) | `GoalsFor` | suma wyniku drużyny | 0 |
| Stracone bramki (punkty) | `GoalsAgainst` | suma wyniku przeciwników | 0 |
| Bilans | `GoalDifference` | `GoalsFor − GoalsAgainst` | 0 |
| Punkty | `Points` | wygrane, remisy i porażki pomnożone przez punkty z zasad punktacji turnieju (`ScoringRules`) | 0 |
| Procent wygranych | `WinPercentage` | `100 × Won / Played` | brak (`null`) |
| Średnio zdobyte na mecz | `AverageGoalsFor` | `GoalsFor / Played` | brak (`null`) |
| Średnio stracone na mecz | `AverageGoalsAgainst` | `GoalsAgainst / Played` | brak (`null`) |
| Mecze bez straty | `CleanSheets` | mecze, w których przeciwnik nie zdobył nic | 0 |
| Mecze bez zdobyczy | `ScorelessMatches` | mecze, w których drużyna nie zdobyła nic | 0 |
| Forma | `Form` | wyniki ostatnich 5 meczów (`Win`, `Draw`, `Loss`), **od najstarszego do najnowszego** | pusta lista |

Mecz 0:0 jest jednocześnie meczem bez straty i bez zdobyczy dla obu drużyn.

**Brak to nie zero.** Drużyna bez meczów nie ma „0% wygranych”, tylko nie ma procentu. Widok powinien pokazać np. „—” i przy sortowaniu po tej kolumnie trzymać takie drużyny na końcu.

**Zaokrąglenia** należą do widoku. Serwis zwraca wartości niezaokrąglone; proponowany zapis: procent z jednym miejscem po przecinku (`66,7%`), średnie z dwoma (`1,50`).

### Forma: co znaczy „ostatnie”

Kolejność meczów to kolejność **numerów rund** (`Round`). W każdym formacie drużyna gra w rundzie najwyżej jeden mecz, a rundy fazy pucharowej mają numery wyższe niż grupowe. Daty rund są opcjonalne i można je przestawiać, więc nie decydują: przełożona kolejka liczy się w formie według swojego numeru.

## Domyślna kolejność drużyn

Lista statystyk przychodzi posortowana tak, jak liczy tabelę `StandingsCalculator`, tyle że ze **wszystkich policzonych meczów** turnieju: punkty, bilans, zdobyte, punkty z meczów bezpośrednich, a przy pełnej równości kolejność po nazwie.

Statystyki **nie mają pola „miejsce”**. Miejsce w turnieju pokazuje tabela (liga, grupy) albo drabinka (puchar). Dwa różne „miejsca” dla tej samej drużyny wprowadzałyby w błąd. Ranking w widoku (KAN-330) sortuje użytkownik po wybranej kolumnie.

W lidze liczby `Played`, `Won`, `Drawn`, `Lost`, `GoalsFor`, `GoalsAgainst`, `GoalDifference` i `Points` oraz domyślna kolejność są takie same jak w tabeli.

## Przykład

Liga, punktacja domyślna (3 / 1 / 0). Rozegrane: runda 1 Orły–Sokoły 3:1, runda 2 Wilki–Orły 0:0, runda 3 Sokoły–Wilki 2:0. Mecz z rundy 4 jest zaplanowany, więc się nie liczy.

| Drużyna | M | W | R | P | Bramki | Bilans | Pkt | % wygranych | Śr. zdob. | Śr. strac. | Bez straty | Bez zdobyczy | Forma |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| Orły | 2 | 1 | 1 | 0 | 3:1 | +2 | 4 | 50,0% | 1,50 | 0,50 | 1 | 1 | W, R |
| Sokoły | 2 | 1 | 0 | 1 | 3:3 | 0 | 3 | 50,0% | 1,50 | 1,50 | 1 | 0 | P, W |
| Wilki | 2 | 0 | 1 | 1 | 0:2 | −2 | 1 | 0,0% | 0,00 | 1,00 | 1 | 2 | R, P |

## Jak z tego skorzystać (KAN-329, KAN-330)

Liczenie jest w serwisie z KAN-328, zarejestrowanym w kontenerze API:

```csharp
IReadOnlyList<TeamStatistics> statistics = await teamStatisticsService.GetForTournamentAsync(tournamentId, cancellationToken);
```

- Wpisy są już w [domyślnej kolejności](#domyślna-kolejność-drużyn). Każdy ma `TeamId`, `TeamName` i pola z tabeli [metryk](#metryki).
- Nieznany turniej to `NotFoundException`, którą obsługa błędów API zamienia na `404`. Turniej bez zaakceptowanych drużyn daje pustą listę.
- `WinPercentage`, `AverageGoalsFor` i `AverageGoalsAgainst` to `double?`.
- `Form` to lista `MatchOutcome` (`Win`, `Draw`, `Loss`).

Kształt odpowiedzi (DTO), adres i uprawnienia endpointu ustala KAN-329.

## Poza zakresem

- ranking przez wiele turniejów,
- statystyki zawodników (wynik meczu nie mówi, kto zdobył bramki),
- passy, najwyższe wygrane i porażki, podział na mecze u siebie i na wyjeździe.
