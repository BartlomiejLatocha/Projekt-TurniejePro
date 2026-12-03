using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TurniejePro.Api.Auth;
using TurniejePro.Api.Mapping;
using TurniejePro.Api.Realtime;
using TurniejePro.Contracts.Matches;
using TurniejePro.Domain.Repositories;
using TurniejePro.Domain.Scheduling;

namespace TurniejePro.Api.Controllers;

[ApiController]
[Route("api/v1/tournaments/{tournamentId:guid}/matches")]
public class MatchesController : ControllerBase
{
    private readonly MatchResultService _matchResultService;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuthorizationService _authorizationService;
    private readonly IMatchResultNotifier _notifier;

    public MatchesController(
        MatchResultService matchResultService,
        IUnitOfWork unitOfWork,
        IAuthorizationService authorizationService,
        IMatchResultNotifier notifier)
    {
        _matchResultService = matchResultService;
        _unitOfWork = unitOfWork;
        _authorizationService = authorizationService;
        _notifier = notifier;
    }

    /// <summary>
    /// Wprowadza lub aktualizuje wynik meczu w turnieju. Tylko organizator turnieju lub administrator.
    /// Błędy domenowe (brak meczu, remis w pucharze, konflikt z następną rundą) obsługuje globalny handler wyjątków.
    /// Po zapisie wysyła zdarzenie MatchResultUpdated do klientów hubu /hubs/tournaments zapisanych na ten turniej.
    /// </summary>
    [HttpPut("{matchId:guid}/result")]
    [Authorize] // tylko zalogowani; organizatora turnieju sprawdza polityka EnterResults po wczytaniu turnieju
    [ProducesResponseType(typeof(MatchResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<MatchResponse>> SetResult(
        Guid tournamentId,
        Guid matchId,
        [FromBody] UpdateMatchResultRequest request,
        CancellationToken cancellationToken)
    {
        var tournament = await _unitOfWork.Tournaments.GetByIdAsync(tournamentId, cancellationToken);
        if (tournament is null)
        {
            return Problem(
                detail: $"Nie odnaleziono turnieju o ID '{tournamentId}'.",
                statusCode: StatusCodes.Status404NotFound,
                title: "Nie znaleziono turnieju");
        }

        var authorization = await _authorizationService.AuthorizeAsync(User, tournament, Policies.EnterResults);
        if (!authorization.Succeeded)
        {
            return Forbid();
        }

        var updatedMatch = await _matchResultService.SetResultAsync(
            tournamentId,
            matchId,
            request.HomeScore,
            request.AwayScore,
            cancellationToken);

        var response = updatedMatch.ToResponse();

        // Wynik jest już zapisany: widzowie turnieju dostają go na żywo przez SignalR (KAN-324)
        await _notifier.MatchResultSavedAsync(tournamentId, response, cancellationToken);

        return Ok(response);
    }
}
