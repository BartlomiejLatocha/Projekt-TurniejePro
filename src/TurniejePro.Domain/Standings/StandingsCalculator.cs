using TurniejePro.Domain.Enums;

namespace TurniejePro.Domain.Standings;

/// <summary>
/// Liczy tabelę ligową z rozegranych meczów według zasad punktacji turnieju (<see cref="ScoringRules"/>). Tabela jest
/// funkcją meczów, więc po poprawieniu wyniku wystarczy policzyć ją od nowa.
/// </summary>
public static class StandingsCalculator
{
    /// <summary>
    /// Buduje tabelę z domyślną punktacją (<see cref="ScoringRules.Default"/>: wygrana 3, remis 1, porażka 0).
    /// </summary>
    /// <param name="teamIds">Drużyny w tabeli, bez powtórzeń. Kolejność służy tylko do uporządkowania remisów w pełni równych.</param>
    /// <param name="matches">Mecze turnieju.</param>
    public static IReadOnlyList<StandingsRow> Calculate(IReadOnlyList<Guid> teamIds, IEnumerable<Match> matches) =>
        Calculate(teamIds, matches, ScoringRules.Default);

    /// <summary>
    /// Buduje tabelę dla podanych drużyn. Liczą się tylko zakończone mecze z wynikiem, w których grają dwie drużyny
    /// z tabeli. Pozostałe mecze (zaplanowane, w toku, odwołane, z nieznaną drużyną) są pomijane.
    /// Punkty za wygraną, remis i porażkę pochodzą z <paramref name="scoringRules"/>. Remis zapisany w turnieju, który
    /// remisów nie dopuszcza (<see cref="ScoringRules.AllowDraws"/> równe false), jest liczony jak każdy inny: tabela
    /// pokazuje to, co jest w meczach, a remisom zapobiega walidacja przy wpisywaniu wyniku.
    /// Kolejność wierszy rozstrzygają kolejno: punkty, bilans bramek, bramki zdobyte, punkty z meczów bezpośrednich
    /// pomiędzy drużynami remisującymi do tego miejsca (też według <paramref name="scoringRules"/>), a na końcu kolejność
    /// drużyn na liście wejściowej. Drużyny, których nie rozstrzygają żadne z tych zasad, mają to samo miejsce (np. 1, 1, 3).
    /// </summary>
    /// <param name="teamIds">Drużyny w tabeli, bez powtórzeń. Kolejność służy tylko do uporządkowania remisów w pełni równych.</param>
    /// <param name="matches">Mecze turnieju.</param>
    /// <param name="scoringRules">Zasady punktacji turnieju.</param>
    public static IReadOnlyList<StandingsRow> Calculate(IReadOnlyList<Guid> teamIds, IEnumerable<Match> matches, ScoringRules scoringRules)
    {
        ArgumentNullException.ThrowIfNull(teamIds);
        ArgumentNullException.ThrowIfNull(matches);
        ArgumentNullException.ThrowIfNull(scoringRules);

        if (teamIds.Distinct().Count() != teamIds.Count)
        {
            throw new ArgumentException("Drużyny w tabeli nie mogą się powtarzać.", nameof(teamIds));
        }

        var tallies = teamIds.ToDictionary(id => id, _ => new Tally(scoringRules));
        var counted = matches.Select(ToResult).OfType<MatchResult>().Where(result => tallies.ContainsKey(result.HomeTeamId) && tallies.ContainsKey(result.AwayTeamId)).ToList();

        foreach (var result in counted)
        {
            tallies[result.HomeTeamId].Add(result.HomeScore, result.AwayScore);
            tallies[result.AwayTeamId].Add(result.AwayScore, result.HomeScore);
        }

        var entries = teamIds
            .Select((teamId, index) => (TeamId: teamId, Index: index, Tally: tallies[teamId]))
            .ToList();

        var rows = new List<StandingsRow>(entries.Count);
        var groups = entries
            .GroupBy(entry => (entry.Tally.Points, entry.Tally.GoalDifference, entry.Tally.GoalsFor))
            .OrderByDescending(group => group.Key.Points)
            .ThenByDescending(group => group.Key.GoalDifference)
            .ThenByDescending(group => group.Key.GoalsFor);

        foreach (var group in groups)
        {
            var members = group.Select(entry => entry.TeamId).ToHashSet();
            var headToHead = group.ToDictionary(entry => entry.TeamId, entry => HeadToHeadPoints(entry.TeamId, members, counted, scoringRules));

            var previousHeadToHead = 0m;
            var previousPlace = 0;

            foreach (var entry in group.OrderByDescending(entry => headToHead[entry.TeamId]).ThenBy(entry => entry.Index))
            {
                var sharesPlaceWithPrevious = previousPlace > 0 && headToHead[entry.TeamId] == previousHeadToHead;
                var place = sharesPlaceWithPrevious ? previousPlace : rows.Count + 1;

                rows.Add(new StandingsRow(
                    place,
                    entry.TeamId,
                    entry.Tally.Played,
                    entry.Tally.Won,
                    entry.Tally.Drawn,
                    entry.Tally.Lost,
                    entry.Tally.GoalsFor,
                    entry.Tally.GoalsAgainst,
                    entry.Tally.Points));

                previousHeadToHead = headToHead[entry.TeamId];
                previousPlace = place;
            }
        }

        return rows;
    }

    /// <summary>Wynik meczu, który liczy się do tabeli i statystyk, albo null. Ten sam filtr stosują statystyki (KAN-328).</summary>
    internal static MatchResult? ToResult(Match match) =>
        match is { Status: MatchStatus.Finished, HomeScore: { } homeScore, AwayScore: { } awayScore, HomeTeamId: { } homeTeamId, AwayTeamId: { } awayTeamId }
        && homeTeamId != awayTeamId
            ? new MatchResult(homeTeamId, awayTeamId, homeScore, awayScore)
            : null;

    /// <summary>Punkty zdobyte przez drużynę wyłącznie w meczach z pozostałymi drużynami z grupy remisującej.</summary>
    private static decimal HeadToHeadPoints(Guid teamId, HashSet<Guid> group, List<MatchResult> results, ScoringRules scoringRules)
    {
        var points = 0m;

        foreach (var result in results.Where(result => group.Contains(result.HomeTeamId) && group.Contains(result.AwayTeamId)))
        {
            if (result.HomeTeamId == teamId)
            {
                points += PointsFor(result.HomeScore, result.AwayScore, scoringRules);
            }
            else if (result.AwayTeamId == teamId)
            {
                points += PointsFor(result.AwayScore, result.HomeScore, scoringRules);
            }
        }

        return points;
    }

    private static decimal PointsFor(int goalsFor, int goalsAgainst, ScoringRules scoringRules) =>
        goalsFor > goalsAgainst
            ? scoringRules.PointsForWin
            : goalsFor == goalsAgainst ? scoringRules.PointsForDraw : scoringRules.PointsForLoss;

    internal sealed record MatchResult(Guid HomeTeamId, Guid AwayTeamId, int HomeScore, int AwayScore);

    private sealed class Tally(ScoringRules scoringRules)
    {
        public int Played { get; private set; }

        public int Won { get; private set; }

        public int Drawn { get; private set; }

        public int Lost { get; private set; }

        public int GoalsFor { get; private set; }

        public int GoalsAgainst { get; private set; }

        public decimal Points =>
            (Won * scoringRules.PointsForWin) + (Drawn * scoringRules.PointsForDraw) + (Lost * scoringRules.PointsForLoss);

        public int GoalDifference => GoalsFor - GoalsAgainst;

        public void Add(int goalsFor, int goalsAgainst)
        {
            Played++;
            GoalsFor += goalsFor;
            GoalsAgainst += goalsAgainst;

            if (goalsFor > goalsAgainst)
            {
                Won++;
            }
            else if (goalsFor == goalsAgainst)
            {
                Drawn++;
            }
            else
            {
                Lost++;
            }
        }
    }
}
