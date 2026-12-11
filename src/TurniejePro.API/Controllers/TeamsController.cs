using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TurniejePro.Api.Auth;
using TurniejePro.Api.Mapping;
using TurniejePro.Contracts.Teams;
using TurniejePro.Domain;
using TurniejePro.Domain.Payments;
using TurniejePro.Domain.Repositories;

namespace TurniejePro.Api.Controllers;

[ApiController]
[Route("api/v1/teams")]
public class TeamsController : ControllerBase
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuthorizationService _authorizationService;
    private readonly TeamPaymentService _payments;

    public TeamsController(IUnitOfWork unitOfWork, IAuthorizationService authorizationService, TeamPaymentService payments)
    {
        _unitOfWork = unitOfWork;
        _authorizationService = authorizationService;
        _payments = payments;
    }

    /// <summary>
    /// Zgłasza nową drużynę do turnieju (Wymaga polityki RegisterTeam).
    /// </summary>
    [HttpPost]
    [Authorize(Policy = Policies.RegisterTeam)]
    [ProducesResponseType(typeof(TeamResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Register([FromBody] CreateTeamRequest request, CancellationToken cancellationToken)
    {
        var tournament = await _unitOfWork.Tournaments.GetWithDetailsAsync(request.TournamentId, cancellationToken);
        if (tournament is null)
        {
            return NotFound(new ProblemDetails
            {
                Status = StatusCodes.Status404NotFound,
                Title = "Nie znaleziono turnieju",
                Detail = $"Turniej o identyfikatorze '{request.TournamentId}' nie istnieje."
            });
        }

        if (tournament.GetRegistrationBlockReason(DateTimeOffset.UtcNow) is { } blockReason)
        {
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "Rejestracja niedozwolona",
                Detail = DescribeRegistrationBlock(blockReason, tournament.MaxTeams)
            });
        }

        var nameExists = await _unitOfWork.Teams.ExistsByNameInTournamentAsync(request.TournamentId, request.Name, cancellationToken);
        if (nameExists)
        {
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "Nazwa drużyny zajęta",
                Detail = $"Drużyna o nazwie '{request.Name}' jest już zgłoszona do tego turnieju."
            });
        }

        Guid? captainId = null;
        var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
        if (Guid.TryParse(userIdClaim, out var parsedGuid))
        {
            captainId = parsedGuid;
        }

        // Błędne dane drużyny lub zawodników (ArgumentException, BusinessRuleException) zamienia na 400 globalny handler
        Team.ValidatePlayerCount(request.Players?.Count ?? 0, tournament.MinPlayersPerTeam, tournament.MaxPlayersPerTeam);
        var team = new Team(request.Name, request.TournamentId, captainId, request.ContactEmail);

        if (request.Players is not null)
        {
            foreach (var playerDto in request.Players)
            {
                team.AddPlayer(playerDto.FullName, playerDto.JerseyNumber);
            }
        }

        await _unitOfWork.Teams.AddAsync(team, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return CreatedAtAction(nameof(GetById), new { id = team.Id }, await ToTeamResponseAsync(team, tournament));
    }

    /// <summary>
    /// Akceptuje zgłoszenie drużyny (organizator turnieju albo admin). W płatnym turnieju tylko opłacone (inaczej 409);
    /// odrzucone i nieopłacone (np. po zwrocie wpisowego) wraca do oczekujących, żeby kapitan mógł zapłacić ponownie.
    /// </summary>
    [HttpPatch("{id:guid}/accept")]
    [Authorize]
    [ProducesResponseType(typeof(TeamResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> AcceptTeam(Guid id, CancellationToken cancellationToken)
    {
        var team = await _unitOfWork.Teams.GetWithPlayersAsync(id, cancellationToken);
        if (team is null)
        {
            return NotFound(new ProblemDetails
            {
                Status = StatusCodes.Status404NotFound,
                Title = "Nie znaleziono drużyny",
                Detail = $"Drużyna o identyfikatorze '{id}' nie istnieje."
            });
        }

        var tournament = await _unitOfWork.Tournaments.GetWithDetailsAsync(team.TournamentId, cancellationToken);
        if (tournament is null)
        {
            return NotFound(new ProblemDetails
            {
                Status = StatusCodes.Status404NotFound,
                Title = "Nie znaleziono turnieju",
                Detail = "Turniej powiązany z tą drużyną nie istnieje."
            });
        }

        var authorization = await _authorizationService.AuthorizeAsync(User, tournament, Policies.ManageTournament);
        if (!authorization.Succeeded)
        {
            return Forbid();
        }

        if (tournament.IsStarted)
        {
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "Turniej rozpoczęty",
                Detail = "Nie można akceptować zgłoszeń w turnieju, który został już rozpoczęty."
            });
        }

        if (team.Status == Domain.Enums.TeamRegistrationStatus.Withdrawn)
        {
            return Conflict(new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = "Zgłoszenie wycofane",
                Detail = "Kapitan wycofał to zgłoszenie, nie można go zaakceptować."
            });
        }

        // W płatnym turnieju akceptujemy tylko opłacone zgłoszenia (KAN-306)
        if (tournament.HasEntryFee && !team.IsPaid && team.Status != Domain.Enums.TeamRegistrationStatus.Accepted)
        {
            // Odrzucone zgłoszenie (np. przez pomyłkę), którego wpisowe zwrócono: przywracamy je do oczekujących,
            // żeby kapitan mógł zapłacić ponownie, a organizator potem je zaakceptować
            if (team.Status == Domain.Enums.TeamRegistrationStatus.Rejected)
            {
                team.ResetToPending();
                await _unitOfWork.SaveChangesAsync(cancellationToken);
                return Ok(await ToTeamResponseAsync(team, tournament));
            }

            return Conflict(new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = "Zgłoszenie nieopłacone",
                Detail = "Nie można zaakceptować zgłoszenia, dopóki kapitan nie opłaci wpisowego."
            });
        }

        // Sprawdzenie, czy dla turnieju wygenerowano już terminarz
        var hasSchedule = await _unitOfWork.Matches.HasScheduleAsync(team.TournamentId, cancellationToken);
        if (hasSchedule)
        {
            return Conflict(new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = "Terminarz już istnieje",
                Detail = "Nie można akceptować zgłoszeń po wygenerowaniu terminarza turnieju."
            });
        }

        // Sprawdzanie limitu MaxTeams dla drużyn zaakceptowanych
        var acceptedTeams = await _unitOfWork.Teams.GetByStatusAsync(
            team.TournamentId,
            Domain.Enums.TeamRegistrationStatus.Accepted,
            cancellationToken);

        if (team.Status != Domain.Enums.TeamRegistrationStatus.Accepted && acceptedTeams.Count >= tournament.MaxTeams)
        {
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "Osiągnięto limit drużyn",
                Detail = $"Maksymalna liczba zaakceptowanych drużyn ({tournament.MaxTeams}) została już osiągnięta."
            });
        }

        team.Accept();
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Ok(await ToTeamResponseAsync(team, tournament));
    }

    /// <summary>
    /// Odrzuca zgłoszenie drużyny (organizator turnieju albo admin). Opłacone wpisowe wraca do kapitana przez PayPal
    /// (KAN-308), a odpowiedź ma wtedy <c>paymentStatus: Refunded</c>.
    /// </summary>
    [HttpPatch("{id:guid}/reject")]
    [Authorize]
    [ProducesResponseType(typeof(TeamResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> RejectTeam(Guid id, CancellationToken cancellationToken)
    {
        var team = await _unitOfWork.Teams.GetWithPlayersAsync(id, cancellationToken);
        if (team is null)
        {
            return NotFound(new ProblemDetails
            {
                Status = StatusCodes.Status404NotFound,
                Title = "Nie znaleziono drużyny",
                Detail = $"Drużyna o identyfikatorze '{id}' nie istnieje."
            });
        }

        var tournament = await _unitOfWork.Tournaments.GetWithDetailsAsync(team.TournamentId, cancellationToken);
        if (tournament is null)
        {
            return NotFound(new ProblemDetails
            {
                Status = StatusCodes.Status404NotFound,
                Title = "Nie znaleziono turnieju",
                Detail = "Turniej powiązany z tą drużyną nie istnieje."
            });
        }

        var authorization = await _authorizationService.AuthorizeAsync(User, tournament, Policies.ManageTournament);
        if (!authorization.Succeeded)
        {
            return Forbid();
        }

        if (tournament.IsStarted)
        {
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "Operacja niedozwolona",
                Detail = "Nie można odrzucić zgłoszenia w rozpoczętym turnieju."
            });
        }

        if (team.Status == Domain.Enums.TeamRegistrationStatus.Withdrawn)
        {
            return Conflict(new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = "Zgłoszenie wycofane",
                Detail = "Kapitan już wycofał to zgłoszenie."
            });
        }

        // Opłacone zgłoszenie: najpierw zwrot w PayPalu (KAN-308). Gdy PayPal odmówi (502), zgłoszenie zostaje bez zmian
        await _payments.RefundAsync(team, cancellationToken);
        team.Reject();
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Ok(await ToTeamResponseAsync(team, tournament));
    }

    /// <summary>
    /// Wycofuje zgłoszenie drużyny (kapitan, KAN-367). Dozwolone przed startem turnieju, gdy zgłoszenie jest oczekujące
    /// albo zaakceptowane. Opłacone wpisowe wraca przez PayPal; gdy PayPal odmówi (502), zgłoszenie zostaje bez zmian.
    /// </summary>
    [HttpPatch("{id:guid}/withdraw")]
    [Authorize]
    [ProducesResponseType(typeof(TeamResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> WithdrawTeam(Guid id, CancellationToken cancellationToken)
    {
        var team = await _unitOfWork.Teams.GetWithPlayersAsync(id, cancellationToken);
        if (team is null)
        {
            return NotFound(new ProblemDetails
            {
                Status = StatusCodes.Status404NotFound,
                Title = "Nie znaleziono drużyny",
                Detail = $"Drużyna o identyfikatorze '{id}' nie istnieje."
            });
        }

        var tournament = await _unitOfWork.Tournaments.GetWithDetailsAsync(team.TournamentId, cancellationToken);
        if (tournament is null)
        {
            return NotFound(new ProblemDetails
            {
                Status = StatusCodes.Status404NotFound,
                Title = "Nie znaleziono turnieju",
                Detail = "Turniej powiązany z tą drużyną nie istnieje."
            });
        }

        var authorization = await _authorizationService.AuthorizeAsync(User, team, Policies.WithdrawTeam);
        if (!authorization.Succeeded)
        {
            return Forbid();
        }

        if (tournament.IsStarted)
        {
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "Operacja niedozwolona",
                Detail = "Nie można wycofać zgłoszenia w rozpoczętym turnieju."
            });
        }

        if (!team.CanBeWithdrawn)
        {
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "Operacja niedozwolona",
                Detail = "Zgłoszenie zostało już odrzucone lub wycofane."
            });
        }

        // Opłacone wpisowe wraca najpierw (KAN-308); gdy PayPal odmówi, wyjątek zostawia zgłoszenie bez zmian
        await _payments.RefundAsync(team, cancellationToken);
        team.Withdraw();
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Ok(await ToTeamResponseAsync(team, tournament));
    }

    /// <summary>
    /// Pobiera szczegóły drużyny po ID.
    /// </summary>
    [HttpGet("{id:guid}")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(TeamResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        var team = await _unitOfWork.Teams.GetWithPlayersAsync(id, cancellationToken);
        if (team is null)
        {
            return NotFound(new ProblemDetails
            {
                Status = StatusCodes.Status404NotFound,
                Title = "Nie znaleziono drużyny",
                Detail = $"Drużyna o identyfikatorze '{id}' nie istnieje."
            });
        }

        var tournament = await _unitOfWork.Tournaments.GetByIdAsync(team.TournamentId, cancellationToken)
            ?? throw new Domain.Exceptions.NotFoundException("Turniej powiązany z tą drużyną nie istnieje.");

        return Ok(await ToTeamResponseAsync(team, tournament));
    }

    /// <summary>
    /// Pobiera drużyny z danego turnieju.
    /// </summary>
    [HttpGet("tournament/{tournamentId:guid}")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(IReadOnlyList<TeamResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetByTournamentId(Guid tournamentId, CancellationToken cancellationToken)
    {
        var tournament = await _unitOfWork.Tournaments.GetByIdAsync(tournamentId, cancellationToken);
        if (tournament is null)
        {
            return Ok(Array.Empty<TeamResponse>());
        }

        // Wycofane zgłoszenie znika z listy uczestników (KAN-367); zostaje widoczne u kapitana w „Moje drużyny”
        var teams = (await _unitOfWork.Teams.GetByTournamentIdAsync(tournamentId, cancellationToken))
            .Where(t => t.Status != Domain.Enums.TeamRegistrationStatus.Withdrawn)
            .ToList();
        var isOrganizer = await IsOrganizerAsync(tournament);
        var userId = CurrentUserId();

        return Ok(teams.Select(t => t.ToResponse(tournament, isOrganizer || IsCaptain(t, userId))).ToList());
    }

    // Kontakt (e-mail, ID kapitana) widzi organizator, admin i kapitan tej drużyny (KAN-348)
    private async Task<TeamResponse> ToTeamResponseAsync(Team team, Tournament tournament)
    {
        var includeContact = IsCaptain(team, CurrentUserId()) || await IsOrganizerAsync(tournament);
        return team.ToResponse(tournament, includeContact);
    }

    private async Task<bool> IsOrganizerAsync(Tournament tournament)
    {
        var authorization = await _authorizationService.AuthorizeAsync(User, tournament, Policies.ManageTournament);
        return authorization.Succeeded;
    }

    private Guid? CurrentUserId()
    {
        var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
        return Guid.TryParse(userIdClaim, out var userId) ? userId : null;
    }

    private static bool IsCaptain(Team team, Guid? userId) => userId is { } id && team.CaptainId == id;

    private static string DescribeRegistrationBlock(Domain.Enums.RegistrationBlockReason reason, int maxTeams) => reason switch
    {
        Domain.Enums.RegistrationBlockReason.TournamentStarted => "Turniej został już rozpoczęty.",
        Domain.Enums.RegistrationBlockReason.DeadlinePassed => "Upłynął termin zgłoszeń (termin rozpoczęcia turnieju).",
        Domain.Enums.RegistrationBlockReason.LimitReached => $"Osiągnięto maksymalny limit zarejestrowanych drużyn ({maxTeams}).",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "Nieznany powód blokady zgłoszeń.")
    };

    /// <summary>
    /// Edytuje drużynę: nazwę, kontakt i skład zawodników (1–30 osób). Może to zrobić kapitan drużyny albo organizator
    /// turnieju. Po rozpoczęciu turnieju skład i dane drużyny są zablokowane.
    /// </summary>
    [HttpPut("{id:guid}")]
    [Authorize]
    [ProducesResponseType(typeof(TeamResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateTeamRequest request, CancellationToken cancellationToken)
    {
        var team = await _unitOfWork.Teams.GetWithPlayersAsync(id, cancellationToken);
        if (team is null)
        {
            return NotFound(new ProblemDetails
            {
                Status = StatusCodes.Status404NotFound,
                Title = "Nie znaleziono drużyny",
                Detail = $"Drużyna o identyfikatorze '{id}' nie istnieje."
            });
        }

        var tournament = await _unitOfWork.Tournaments.GetByIdAsync(team.TournamentId, cancellationToken);
        if (tournament is null)
        {
            return NotFound(new ProblemDetails
            {
                Status = StatusCodes.Status404NotFound,
                Title = "Nie znaleziono turnieju",
                Detail = "Turniej powiązany z tą drużyną nie istnieje."
            });
        }

        var isCaptain = Guid.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value, out var userId)
            && team.CaptainId == userId;
        if (!isCaptain)
        {
            var authorization = await _authorizationService.AuthorizeAsync(User, tournament, Policies.ManageTournament);
            if (!authorization.Succeeded)
            {
                return Forbid();
            }
        }

        if (tournament.IsStarted)
        {
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "Edycja niedozwolona",
                Detail = "Nie można zmieniać drużyny po rozpoczęciu turnieju."
            });
        }

        var nameTaken = !string.Equals(team.Name, request.Name, StringComparison.OrdinalIgnoreCase)
            && await _unitOfWork.Teams.ExistsByNameInTournamentAsync(team.TournamentId, request.Name, cancellationToken);
        if (nameTaken)
        {
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "Nazwa drużyny zajęta",
                Detail = $"Drużyna o nazwie '{request.Name}' jest już zgłoszona do tego turnieju."
            });
        }

        // Liczba zawodników (1–30) i numery na koszulkach: BusinessRuleException zamienia na 400 globalny handler
        var players = (request.Players ?? []).Select(p => (p.FullName, p.JerseyNumber)).ToList();
        team.UpdateDetails(request.Name, request.ContactEmail);
        team.ReplacePlayers(players, tournament.MinPlayersPerTeam, tournament.MaxPlayersPerTeam);

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Ok(await ToTeamResponseAsync(team, tournament));
    }

    /// <summary>
    /// Wysyła logo drużyny (PNG lub JPG, najwyżej 1 MB). Może je zmienić kapitan drużyny albo organizator turnieju.
    /// </summary>
    [HttpPut("{id:guid}/logo")]
    [Authorize]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(Team.MaxLogoBytes + 4096)]
    [ProducesResponseType(typeof(TeamResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> UploadLogo(Guid id, IFormFile? file, CancellationToken cancellationToken)
    {
        var team = await _unitOfWork.Teams.GetWithPlayersAsync(id, cancellationToken);
        if (team is null)
        {
            return NotFound(new ProblemDetails
            {
                Status = StatusCodes.Status404NotFound,
                Title = "Nie znaleziono drużyny",
                Detail = $"Drużyna o identyfikatorze '{id}' nie istnieje."
            });
        }

        var tournament = await _unitOfWork.Tournaments.GetByIdAsync(team.TournamentId, cancellationToken);
        if (tournament is null)
        {
            return NotFound(new ProblemDetails
            {
                Status = StatusCodes.Status404NotFound,
                Title = "Nie znaleziono turnieju",
                Detail = "Turniej powiązany z tą drużyną nie istnieje."
            });
        }

        var isCaptain = Guid.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value, out var userId)
            && team.CaptainId == userId;
        if (!isCaptain)
        {
            var authorization = await _authorizationService.AuthorizeAsync(User, tournament, Policies.ManageTournament);
            if (!authorization.Succeeded)
            {
                return Forbid();
            }
        }

        if (file is null || file.Length == 0)
        {
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "Brak pliku logo",
                Detail = "Dołącz plik logo (PNG lub JPG)."
            });
        }

        if (file.Length > Team.MaxLogoBytes)
        {
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "Logo jest za duże",
                Detail = "Logo może mieć najwyżej 1 MB."
            });
        }

        var data = await ReadAllAsync(file, cancellationToken);
        var contentType = DetectImageType(data);
        if (contentType is null)
        {
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "Nieobsługiwany format",
                Detail = "Logo musi być plikiem PNG lub JPG."
            });
        }

        team.SetLogo(contentType, data);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Ok(await ToTeamResponseAsync(team, tournament));
    }

    /// <summary>
    /// Pobiera logo drużyny jako obraz (PNG lub JPG).
    /// </summary>
    [HttpGet("{id:guid}/logo")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetLogo(Guid id, CancellationToken cancellationToken)
    {
        var team = await _unitOfWork.Teams.GetByIdAsync(id, cancellationToken);
        if (team?.Logo is null || team.LogoContentType is null)
        {
            return NotFound(new ProblemDetails
            {
                Status = StatusCodes.Status404NotFound,
                Title = "Brak logo",
                Detail = "Drużyna nie ma przesłanego logo."
            });
        }

        Response.Headers.CacheControl = "public,max-age=300";
        return File(team.Logo, team.LogoContentType);
    }

    private static async Task<byte[]> ReadAllAsync(IFormFile file, CancellationToken cancellationToken)
    {
        await using var stream = file.OpenReadStream();
        using var memory = new MemoryStream();
        await stream.CopyToAsync(memory, cancellationToken);
        return memory.ToArray();
    }

    // Typ rozpoznajemy po sygnaturze pliku, a nie po nagłówku przysłanym przez klienta.
    private static string? DetectImageType(byte[] data)
    {
        if (data.Length >= 4 && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47)
        {
            return "image/png";
        }

        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
        {
            return "image/jpeg";
        }

        return null;
    }
}
