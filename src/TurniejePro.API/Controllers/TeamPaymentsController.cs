using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TurniejePro.Api.Auth;
using TurniejePro.Contracts.Payments;
using TurniejePro.Domain.Exceptions;
using TurniejePro.Domain.Payments;
using TurniejePro.Domain.Repositories;

namespace TurniejePro.Api.Controllers;

/// <summary>
/// Opłata wpisowa drużyny przez PayPal (docs/payments.md). Płaci tylko kapitan drużyny (polityka <c>PayEntryFee</c>).
/// </summary>
[ApiController]
[Route("api/v1/teams/{id:guid}/payment")]
public class TeamPaymentsController : ControllerBase
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuthorizationService _authorizationService;
    private readonly TeamPaymentService _payments;

    public TeamPaymentsController(IUnitOfWork unitOfWork, IAuthorizationService authorizationService, TeamPaymentService payments)
    {
        _unitOfWork = unitOfWork;
        _authorizationService = authorizationService;
        _payments = payments;
    }

    /// <summary>
    /// Tworzy zamówienie PayPal na opłatę wpisową drużyny (KAN-299). Kwota pochodzi z turnieju, nie z żądania.
    /// Każde wywołanie to nowa próba płatności; płatność potwierdza dopiero <c>capture</c> (KAN-306).
    /// </summary>
    [HttpPost("order")]
    [Authorize]
    [ProducesResponseType(typeof(PaymentOrderResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> CreateOrder(Guid id, CancellationToken cancellationToken)
    {
        var team = await _unitOfWork.Teams.GetWithPlayersAsync(id, cancellationToken)
            ?? throw new NotFoundException($"Drużyna o identyfikatorze '{id}' nie istnieje.");

        var authorization = await _authorizationService.AuthorizeAsync(User, team, Policies.PayEntryFee);
        if (!authorization.Succeeded)
        {
            return Forbid();
        }

        var tournament = await _unitOfWork.Tournaments.GetByIdAsync(team.TournamentId, cancellationToken)
            ?? throw new NotFoundException("Turniej powiązany z tą drużyną nie istnieje.");

        var order = await _payments.CreateOrderAsync(team, tournament, cancellationToken);

        return Ok(new PaymentOrderResponse(order.OrderId, order.Amount / 100m, order.Currency));
    }
}
