using Microsoft.EntityFrameworkCore;
using TurniejePro.Domain;
using TurniejePro.Domain.Enums;
using TurniejePro.Domain.Repositories;

namespace TurniejePro.Data.Repositories;

public class TeamRepository : Repository<Team>, ITeamRepository
{
    public TeamRepository(TurniejeProDbContext context) : base(context)
    {
    }

    public async Task<IReadOnlyList<Team>> GetByTournamentIdAsync(Guid tournamentId, CancellationToken cancellationToken = default)
    {
        return await DbSet
            .Include(t => t.Players)
            .Include(t => t.Payments)
            .Where(t => t.TournamentId == tournamentId)
            .OrderBy(t => t.Name)
            .ToListAsync(cancellationToken);
    }

    public async Task<Team?> GetWithPlayersAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return await DbSet
            .Include(t => t.Players)
            .Include(t => t.Payments)
            .FirstOrDefaultAsync(t => t.Id == id, cancellationToken);
    }

    public async Task<IReadOnlyList<Team>> GetByCaptainIdAsync(Guid captainId, CancellationToken cancellationToken = default)
    {
        // Turniej jest potrzebny w widoku „Moje drużyny” (nazwa, status, termin)
        return await DbSet
            .AsNoTracking()
            .Include(t => t.Players)
            .Include(t => t.Payments)
            .Include(t => t.Tournament)
            .Where(t => t.CaptainId == captainId)
            .OrderBy(t => t.Name)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Team>> GetByStatusAsync(Guid tournamentId, TeamRegistrationStatus status, CancellationToken cancellationToken = default)
    {
        return await DbSet
            .Include(t => t.Players)
            .Include(t => t.Payments)
            .Where(t => t.TournamentId == tournamentId && t.Status == status)
            .OrderBy(t => t.Name)
            .ToListAsync(cancellationToken);
    }

    // Wycofane zgłoszenie nie wraca do turnieju, więc zwalnia nazwę (KAN-366). Odrzucone ją trzyma: organizator może je przywrócić.
    public async Task<bool> ExistsByNameInTournamentAsync(Guid tournamentId, string name, CancellationToken cancellationToken = default)
    {
        return await DbSet.AnyAsync(
            t => t.TournamentId == tournamentId && t.Name == name && t.Status != TeamRegistrationStatus.Withdrawn,
            cancellationToken);
    }

    // Bez AsNoTracking: generowanie terminarza zapisuje numer grupy w pobranych drużynach.
    public async Task<IReadOnlyList<Team>> GetByTournamentIdAndStatusAsync(
        Guid tournamentId,
        TeamRegistrationStatus status,
        CancellationToken cancellationToken = default)
    {
        // Płatności są potrzebne m.in. do komunikatu o opłaconych zgłoszeniach oczekujących przy generowaniu terminarza
        return await DbSet
            .Include(t => t.Payments)
            .Where(t => t.TournamentId == tournamentId && t.Status == status)
            .ToListAsync(cancellationToken);
    }
}
