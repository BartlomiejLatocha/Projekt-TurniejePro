using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using TurniejePro.Domain.Repositories;

namespace TurniejePro.Api.Realtime;

/// <summary>
/// Hub z powiadomieniami o turnieju (KAN-324). Dostępny bez logowania, tak jak publiczny terminarz i tabela.
/// Klient zapisuje się na turniej metodą <c>JoinTournament</c>; serwer wysyła wtedy zdarzenia tylko z tego turnieju.
/// Nazwy metod i zdarzeń: <see cref="Contracts.Realtime.TournamentHubContract"/>.
/// </summary>
[AllowAnonymous]
public sealed class TournamentHub : Hub
{
    private readonly IUnitOfWork _unitOfWork;

    public TournamentHub(IUnitOfWork unitOfWork)
    {
        _unitOfWork = unitOfWork;
    }

    /// <summary>Nazwa grupy SignalR z klientami jednego turnieju.</summary>
    public static string GroupName(Guid tournamentId) => $"tournament-{tournamentId:N}";

    /// <summary>Zapisuje połączenie na powiadomienia o turnieju. Nieznany turniej kończy się błędem po stronie klienta.</summary>
    public async Task JoinTournament(Guid tournamentId)
    {
        var tournament = await _unitOfWork.Tournaments.GetByIdAsync(tournamentId, Context.ConnectionAborted);
        if (tournament is null)
        {
            throw new HubException("Nie znaleziono turnieju.");
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, GroupName(tournamentId), Context.ConnectionAborted);
    }

    /// <summary>Wypisuje połączenie z powiadomień o turnieju. Rozłączenie wypisuje ze wszystkich grup samo.</summary>
    public Task LeaveTournament(Guid tournamentId) =>
        Groups.RemoveFromGroupAsync(Context.ConnectionId, GroupName(tournamentId), Context.ConnectionAborted);
}
