namespace TurniejePro.Blazor.Services;

/// <summary>
/// Zapamiętuje turnieje, do których obwód Blazora dołączył w hubie SignalR (KAN-362). Turniej trafia do zbioru dopiero
/// po udanym wywołaniu <c>JoinTournament</c>, więc nieudane dołączenie nie blokuje kolejnych prób.
/// <para>
/// Licznik odwołań (KAN-364): kilka stron tego samego obwodu może oglądać ten sam turniej. Wyjście z hubu następuje
/// dopiero, gdy ostatnia strona zwolni turniej, bo inaczej pozostałe strony przestałyby dostawać zdarzenia.
/// </para>
/// </summary>
public sealed class TournamentSubscriptions
{
    private readonly Dictionary<Guid, int> counts = [];

    /// <summary>
    /// Wywołuje <paramref name="join"/>, jeśli turnieju jeszcze nie ma w zbiorze; w przeciwnym razie tylko zwiększa licznik.
    /// Wyjątek z <paramref name="join"/> zostawia zbiór bez zmian.
    /// </summary>
    public async Task JoinAsync(Guid tournamentId, Func<Guid, Task> join)
    {
        ArgumentNullException.ThrowIfNull(join);

        if (counts.TryGetValue(tournamentId, out var count))
        {
            counts[tournamentId] = count + 1;
            return;
        }

        await join(tournamentId);
        counts[tournamentId] = 1;
    }

    /// <summary>
    /// Zmniejsza licznik. Gdy była to ostatnia strona korzystająca z turnieju, wywołuje <paramref name="leave"/>
    /// i usuwa turniej ze zbioru. Turniej nieznany jest ignorowany.
    /// </summary>
    public async Task LeaveAsync(Guid tournamentId, Func<Guid, Task> leave)
    {
        ArgumentNullException.ThrowIfNull(leave);

        if (!counts.TryGetValue(tournamentId, out var count))
        {
            return;
        }

        if (count > 1)
        {
            counts[tournamentId] = count - 1;
            return;
        }

        counts.Remove(tournamentId);
        await leave(tournamentId);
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
                counts.Remove(tournamentId);
                onError(tournamentId, exception);
            }
        }
    }

    /// <summary>Kopia listy dołączonych turniejów.</summary>
    public IReadOnlyList<Guid> Snapshot() => counts.Keys.ToList();
}
