using TurniejePro.Contracts.Statistics;
using TurniejePro.Domain.Statistics;

namespace TurniejePro.Api.Mapping;

public static class StatisticsMappingExtensions
{
    public static TeamStatisticsResponse ToResponse(this TeamStatistics statistics) =>
        new(
            statistics.TeamId,
            statistics.TeamName,
            statistics.Played,
            statistics.Won,
            statistics.Drawn,
            statistics.Lost,
            statistics.GoalsFor,
            statistics.GoalsAgainst,
            statistics.GoalDifference,
            statistics.Points,
            statistics.WinPercentage,
            statistics.AverageGoalsFor,
            statistics.AverageGoalsAgainst,
            statistics.CleanSheets,
            statistics.ScorelessMatches,
            statistics.Form.Select(f => (Contracts.Statistics.MatchOutcome)f).ToList());
}
