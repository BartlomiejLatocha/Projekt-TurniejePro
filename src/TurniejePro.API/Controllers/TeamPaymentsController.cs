using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TurniejePro.Api.Auth;
using TurniejePro.Api.Mapping;
using TurniejePro.Contracts.Payments;
using TurniejePro.Domain.Exceptions;
using TurniejePro.Domain.Payments;
using TurniejePro.Domain.Repositories;

namespace TurniejePro.Api.Controllers;

/// <summary>
/// Opłata wpisowa drużyny przez PayPal (docs/payments.md). Płaci tylko kapitan drużyny (polityka <c>PayEntryFee</c>);
/// stan opłaty widzą też organizator turnieju i administrator.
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
        var team = await LoadTeamAsync(id, cancellationToken);

        var authorization = await _authorizationService.AuthorizeAsync(User, team, Policies.PayEntryFee);
        if (!authorization.Succeeded)
        {
            return Forbid();
        }

        var tournament = await LoadTournamentAsync(team.TournamentId, cancellationToken);
        var order = await _payments.CreateOrderAsync(team, tournament, cancellationToken);

        return Ok(new PaymentOrderResponse(order.OrderId, order.Amount / 100m, order.Currency));
    }

    /// <summary>
    /// Potwierdza płatność po zatwierdzeniu w okienku PayPal (KAN-306). Serwer pobiera pieniądze i sam sprawdza
    /// w PayPalu status, kwotę i drużynę. Ponowne wywołanie dla opłaconego zamówienia zwraca ten sam stan.
    /// </summary>
    [HttpPost("capture")]
    [Authorize]
    [ProducesResponseType(typeof(TeamPaymentResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> Capture(Guid id, [FromBody] CapturePaymentRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var team = await LoadTeamAsync(id, cancellationToken);

        var authorization = await _authorizationService.AuthorizeAsync(User, team, Policies.PayEntryFee);
        if (!authorization.Succeeded)
        {
            return Forbid();
        }

        var tournament = await LoadTournamentAsync(team.TournamentId, cancellationToken);
        var state = await _payments.CaptureAsync(team, tournament, request.OrderId, cancellationToken);

        return Ok(state.ToResponse());
    }

    /// <summary>
    /// Stan opłaty wpisowej drużyny (KAN-306): kapitan drużyny, organizator turnieju albo administrator.
    /// </summary>
    [HttpGet]
    [Authorize]
    [ProducesResponseType(typeof(TeamPaymentResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
    {
        var team = await LoadTeamAsync(id, cancellationToken);
        var tournament = await LoadTournamentAsync(team.TournamentId, cancellationToken);

        var isCaptain = (await _authorizationService.AuthorizeAsync(User, team, Policies.PayEntryFee)).Succeeded;
        if (!isCaptain && !(await _authorizationService.AuthorizeAsync(User, tournament, Policies.ManageTournament)).Succeeded)
        {
            return Forbid();
        }

        return Ok(TeamPaymentState.For(team, tournament).ToResponse());
    }

    private async Task<Domain.Team> LoadTeamAsync(Guid id, CancellationToken cancellationToken) =>
        await _unitOfWork.Teams.GetWithPlayersAsync(id, cancellationToken)
            ?? throw new NotFoundException($"Drużyna o identyfikatorze '{id}' nie istnieje.");

    private async Task<Domain.Tournament> LoadTournamentAsync(Guid id, CancellationToken cancellationToken) =>
        await _unitOfWork.Tournaments.GetByIdAsync(id, cancellationToken)
            ?? throw new NotFoundException("Turniej powiązany z tą drużyną nie istnieje.");
}
