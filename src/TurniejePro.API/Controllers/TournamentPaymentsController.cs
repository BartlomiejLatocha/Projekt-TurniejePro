using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TurniejePro.Api.Auth;
using TurniejePro.Api.Mapping;
using TurniejePro.Contracts.Payments;
using TurniejePro.Domain.Exceptions;
using TurniejePro.Domain.Payments;
using TurniejePro.Domain.Repositories;

namespace TurniejePro.Api.Controllers;

/// <summary>Wpłaty turnieju widziane przez organizatora (docs/payments.md, „Podsumowanie wpłat dla organizatora”).</summary>
[ApiController]
[Route("api/v1/tournaments/{id:guid}/payments")]
public class TournamentPaymentsController : ControllerBase
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuthorizationService _authorizationService;

    public TournamentPaymentsController(IUnitOfWork unitOfWork, IAuthorizationService authorizationService)
    {
        _unitOfWork = unitOfWork;
        _authorizationService = authorizationService;
    }

    /// <summary>
    /// Ile drużyn zapłaciło, ile nie i ile dostało zwrot, oraz zebrana i zwrócona kwota.
    /// Tylko organizator turnieju i administrator (<c>ManageTournament</c>). W bezpłatnym turnieju zwraca zera.
    /// </summary>
    [HttpGet("summary")]
    [Authorize]
    [ProducesResponseType(typeof(PaymentSummaryResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PaymentSummaryResponse>> GetSummary(Guid id, CancellationToken cancellationToken)
    {
        var tournament = await _unitOfWork.Tournaments.GetByIdAsync(id, cancellationToken)
            ?? throw new NotFoundException($"Nie odnaleziono turnieju o ID '{id}'.");

        var authorization = await _authorizationService.AuthorizeAsync(User, tournament, Policies.ManageTournament);
        if (!authorization.Succeeded)
        {
            return Forbid();
        }

        var teams = await _unitOfWork.Teams.GetByTournamentIdAsync(id, cancellationToken);

        return Ok(TournamentPaymentSummary.For(tournament, teams).ToResponse());
    }
}
