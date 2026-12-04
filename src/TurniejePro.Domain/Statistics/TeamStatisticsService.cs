using TurniejePro.Domain.Enums;
using TurniejePro.Domain.Exceptions;
using TurniejePro.Domain.Repositories;

namespace TurniejePro.Domain.Statistics;

/// <summary>
/// Statystyki drużyn turnieju (KAN-328): pobiera zaakceptowane drużyny i mecze, a liczenie zostawia
/// <see cref="TeamStatisticsCalculator"/>. Niczego nie zapisuje, więc poprawiony wynik widać od razu.
/// </summary>
public class TeamStatisticsService
{
    private readonly IUnitOfWork _unitOfWork;

    public TeamStatisticsService(IUnitOfWork unitOfWork)
    {
        _unitOfWork = unitOfWork;
    }

    /// <summary>
    /// Statystyki zaakceptowanych drużyn turnieju w domyślnej kolejności. Turniej bez drużyn daje pustą listę, a bez
    /// rozegranych meczów drużyny z zerami.
    /// </summary>
    /// <exception cref="NotFoundException">Turniej nie istnieje (w API <c>404</c>).</exception>
    public async Task<IReadOnlyList<TeamStatistics>> GetForTournamentAsync(Guid tournamentId, CancellationToken cancellationToken = default)
    {
        var tournament = await _unitOfWork.Tournaments.GetByIdAsync(tournamentId, cancellationToken)
            ?? throw new NotFoundException($"Nie odnaleziono turnieju o ID '{tournamentId}'.");

        // Ta sama lista co w tabeli (zaakceptowane, po nazwie), żeby pełne remisy układały się tak samo
        var teams = await _unitOfWork.Teams.GetByStatusAsync(tournamentId, TeamRegistrationStatus.Accepted, cancellationToken);
        var matches = await _unitOfWork.Matches.GetByTournamentIdAsync(tournamentId, cancellationToken);

        return TeamStatisticsCalculator.Calculate(teams, matches, tournament.ScoringRules);
    }
}
