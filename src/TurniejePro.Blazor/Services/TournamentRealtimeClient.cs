using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging;
using TurniejePro.Contracts.Realtime;

namespace TurniejePro.Blazor.Services;

/// <summary>
/// Połączenie z hubem SignalR API dla jednego obwodu Blazor (KAN-325). Serwer Blazora łączy się z hubem i przekazuje
/// komponentom informację, że wynik meczu w turnieju się zmienił. Komponenty same pobierają dane z API.
/// Zdarzenia przychodzą z wątku SignalR, więc odbiorcy odświeżają się przez <c>InvokeAsync</c>.
/// </summary>
public sealed partial class TournamentRealtimeClient(IConfiguration configuration, ILogger<TournamentRealtimeClient> logger) : IAsyncDisposable
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Nie udało się ponownie dołączyć do turnieju {TournamentId} po reconnect.")]
    private partial void LogRejoinFailed(Guid tournamentId, Exception exception);

    private readonly TournamentSubscriptions subscriptions = new();
    private readonly SemaphoreSlim gate = new(1, 1);
    private HubConnection? connection;

    /// <summary>Zgłaszane, gdy zapisano wynik meczu w turnieju (argument: id turnieju).</summary>
    public event Action<Guid>? TournamentChanged;

    /// <summary>Zapisuje połączenie na powiadomienia o turnieju, uruchamiając połączenie z hubem przy pierwszym użyciu.</summary>
    public async Task JoinAsync(Guid tournamentId, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            connection ??= BuildConnection();
            if (connection.State == HubConnectionState.Disconnected)
            {
                await connection.StartAsync(cancellationToken);
            }

            // Turniej zapamiętujemy dopiero po udanym dołączeniu (KAN-362), żeby nieudana próba nie blokowała kolejnych
            await subscriptions.JoinAsync(tournamentId, id =>
                connection.InvokeAsync(TournamentHubContract.JoinTournament, id, cancellationToken));
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Zwalnia turniej zapisany przez <see cref="JoinAsync"/> (KAN-364). Wyjście z hubu następuje dopiero, gdy
    /// zwalnia ją ostatnia strona w obwodzie. Wywołanie bez wcześniejszego dołączenia nic nie robi.
    /// </summary>
    public async Task LeaveAsync(Guid tournamentId, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            var hub = connection;
            if (hub is null)
            {
                return;
            }

            await subscriptions.LeaveAsync(tournamentId, id =>
                hub.InvokeAsync(TournamentHubContract.LeaveTournament, id, cancellationToken));
        }
        finally
        {
            gate.Release();
        }
    }

    private HubConnection BuildConnection()
    {
        var baseUrl = configuration["Api:BaseUrl"]?.TrimEnd('/')
            ?? throw new InvalidOperationException("Brak konfiguracji Api:BaseUrl.");

        var hub = new HubConnectionBuilder()
            .WithUrl(baseUrl + TournamentHubContract.Path)
            .WithAutomaticReconnect()
            .Build();

        hub.On<MatchResultUpdatedNotification>(TournamentHubContract.MatchResultUpdated,
            notification => TournamentChanged?.Invoke(notification.TournamentId));

        // Po ponownym połączeniu serwer nie pamięta grup, więc dopisujemy turnieje jeszcze raz
        // Błąd jednego turnieju (np. usuniętego w międzyczasie) jest logowany, a pozostałe dołączają normalnie (KAN-363)
        hub.Reconnected += async _ =>
        {
            await subscriptions.RejoinAllAsync(
                id => hub.InvokeAsync(TournamentHubContract.JoinTournament, id),
                (id, exception) => LogRejoinFailed(id, exception));
        };

        return hub;
    }

    public async ValueTask DisposeAsync()
    {
        if (connection is not null)
        {
            await connection.DisposeAsync();
        }

        gate.Dispose();
    }
}
