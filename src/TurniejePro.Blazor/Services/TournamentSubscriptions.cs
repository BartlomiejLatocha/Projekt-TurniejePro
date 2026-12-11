namespace TurniejePro.Blazor.Services;

/// <summary>
/// Zapamiętuje turnieje, do których obwód Blazora dołączył w hubie SignalR (KAN-362). Turniej trafia do zbioru dopiero
/// po udanym wywołaniu <c>JoinTournament</c>, więc nieudane dołączenie nie blokuje kolejnych prób.
/// </summary>
public sealed class TournamentSubscriptions
{
    private readonly HashSet<Guid> joined = [];

    /// <summary>Wywołuje <paramref name="join"/>, jeśli turnieju jeszcze nie ma w zbiorze. Wyjątek z <paramref name="join"/> zostawia zbiór bez zmian.</summary>
    public async Task JoinAsync(Guid tournamentId, Func<Guid, Task> join)
    {
        ArgumentNullException.ThrowIfNull(join);

        if (joined.Contains(tournamentId))
        {
            return;
        }

        await join(tournamentId);
        joined.Add(tournamentId);
    }

    /// <summary>
    /// Ponownie dołącza wszystkie zapamiętane turnieje po reconnect (KAN-363). Błąd jednego turnieju nie przerywa pętli:
    /// trafia do <paramref name="onError"/>, a turniej znika ze zbioru, żeby kolejne wejście na stronę spróbowało ponownie.
    /// </summary>
    public async Task RejoinAllAsync(Func<Guid, Task> join, Action<Guid, Exception> onError)
    {
        ArgumentNullException.ThrowIfNull(join);
        ArgumentNullException.ThrowIfNull(onError);

        foreach (var tournamentId in Snapshot())
        {
            try
            {
                await join(tournamentId);
            }
            catch (Exception exception)
            {
                joined.Remove(tournamentId);
                onError(tournamentId, exception);
            }
        }
    }

    /// <summary>Kopia listy dołączonych turniejów.</summary>
    public IReadOnlyList<Guid> Snapshot() => joined.ToList();
}
