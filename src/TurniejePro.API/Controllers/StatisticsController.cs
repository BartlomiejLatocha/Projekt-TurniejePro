using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TurniejePro.Api.Mapping;
using TurniejePro.Contracts.Statistics;
using TurniejePro.Domain.Statistics;

namespace TurniejePro.Api.Controllers;

/// <summary>
/// Statystyki drużyn turnieju (KAN-329). Publiczne, tak jak tabela. Liczenie jest w <see cref="TeamStatisticsService"/>.
/// </summary>
[ApiController]
[Route("api/v1/tournaments/{tournamentId:guid}/statistics")]
public class StatisticsController : ControllerBase
{
    private readonly TeamStatisticsService _statistics;

    public StatisticsController(TeamStatisticsService statistics)
    {
        _statistics = statistics;
    }

    /// <summary>
    /// Statystyki zaakceptowanych drużyn turnieju w domyślnej kolejności (jak w tabeli, ze wszystkich policzonych meczów).
    /// Turniej bez drużyn daje pustą listę. Nieznany turniej daje 404.
    /// </summary>
    [HttpGet]
    [AllowAnonymous]
    [ProducesResponseType(typeof(IReadOnlyList<TeamStatisticsResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Microsoft.AspNetCore.Mvc.ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<TeamStatisticsResponse>>> GetStatistics(Guid tournamentId, CancellationToken cancellationToken)
    {
        // Nieznany turniej: NotFoundException z serwisu zamienia na 404 globalny handler wyjątków
        var statistics = await _statistics.GetForTournamentAsync(tournamentId, cancellationToken);

        return Ok(statistics.Select(s => s.ToResponse()).ToList());
    }
}
