using TurniejePro.Domain.Standings;

namespace TurniejePro.Domain.Statistics;

/// <summary>
/// Liczy statystyki drużyn turnieju z meczów (definicje metryk: <c>docs/statistics.md</c>, KAN-327). Mecze, wygrane,
/// remisy, porażki, bramki, punkty i kolejność drużyn pochodzą z <see cref="StandingsCalculator"/>, więc nie mogą się
/// rozjechać z tabelą. Różnica: tutaj liczą się wszystkie przekazane mecze, także obu faz turnieju grupy + puchar.
/// </summary>
public static class TeamStatisticsCalculator
{
    /// <summary>Ile ostatnich meczów pokazuje forma.</summary>
    public const int FormLength = 5;

    /// <summary>Buduje statystyki podanych drużyn.</summary>
    /// <param name="teams">Drużyny, bez powtórzeń (zwykle zaakceptowane). Kolejność rozstrzyga tylko pełne remisy.</param>
    /// <param name="matches">Mecze turnieju. Liczą się tylko zakończone mecze z wynikiem między dwiema drużynami z listy.</param>
    /// <param name="scoringRules">Zasady punktacji turnieju.</param>
    /// <returns>Statystyki w domyślnej kolejności: jak w tabeli policzonej ze wszystkich tych meczów.</returns>
    public static IReadOnlyList<TeamStatistics> Calculate(IReadOnlyList<Team> teams, IEnumerable<Match> matches, ScoringRules scoringRules)
    {
        ArgumentNullException.ThrowIfNull(teams);
        ArgumentNullException.ThrowIfNull(matches);
        ArgumentNullException.ThrowIfNull(scoringRules);

        // Kolejność rozgrywania to numery rund: drużyna gra w rundzie najwyżej raz, a puchar ma rundy po grupowych
        var ordered = matches.OrderBy(match => match.Round).ThenBy(match => match.Position).ToList();
        var teamIds = teams.Select(team => team.Id).ToList();
        var rows = StandingsCalculator.Calculate(teamIds, ordered, scoringRules);

        var listed = teamIds.ToHashSet();
        var results = ordered
            .Select(StandingsCalculator.ToResult)
            .OfType<StandingsCalculator.MatchResult>()
            .Where(result => listed.Contains(result.HomeTeamId) && listed.Contains(result.AwayTeamId))
            .ToList();
        var names = teams.ToDictionary(team => team.Id, team => team.Name);

        return rows.Select(row => Build(row, names[row.TeamId], ScoresOf(row.TeamId, results))).ToList();
    }

    /// <summary>Wyniki meczów drużyny w kolejności rozgrywania, zapisane od jej strony (zdobyte, stracone).</summary>
    private static List<(int For, int Against)> ScoresOf(Guid teamId, List<StandingsCalculator.MatchResult> results) =>
        results
            .Where(result => result.HomeTeamId == teamId || result.AwayTeamId == teamId)
            .Select(result => result.HomeTeamId == teamId
                ? (result.HomeScore, result.AwayScore)
                : (result.AwayScore, result.HomeScore))
            .ToList();

    private static TeamStatistics Build(StandingsRow row, string name, List<(int For, int Against)> scores) =>
        new(
            row.TeamId,
            name,
            row.Played,
            row.Won,
            row.Drawn,
            row.Lost,
            row.GoalsFor,
            row.GoalsAgainst,
            row.Points,
            CleanSheets: scores.Count(score => score.Against == 0),
            ScorelessMatches: scores.Count(score => score.For == 0),
            Form: scores.TakeLast(FormLength).Select(score => OutcomeOf(score.For, score.Against)).ToList());

    private static MatchOutcome OutcomeOf(int goalsFor, int goalsAgainst) =>
        goalsFor > goalsAgainst
            ? MatchOutcome.Win
            : goalsFor == goalsAgainst ? MatchOutcome.Draw : MatchOutcome.Loss;
}
