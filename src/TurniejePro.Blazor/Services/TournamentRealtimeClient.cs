using Microsoft.AspNetCore.SignalR.Client;
using TurniejePro.Contracts.Realtime;

namespace TurniejePro.Blazor.Services;

/// <summary>
/// Połączenie z hubem SignalR API dla jednego obwodu Blazor (KAN-325). Serwer Blazora łączy się z hubem i przekazuje
/// komponentom informację, że wynik meczu w turnieju się zmienił. Komponenty same pobierają dane z API.
/// Zdarzenia przychodzą z wątku SignalR, więc odbiorcy odświeżają się przez <c>InvokeAsync</c>.
/// </summary>
public sealed class TournamentRealtimeClient(IConfiguration configuration) : IAsyncDisposable
{
    private readonly HashSet<Guid> joined = [];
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

            if (joined.Add(tournamentId))
            {
                await connection.InvokeAsync(TournamentHubContract.JoinTournament, tournamentId, cancellationToken);
            }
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
        hub.Reconnected += async _ =>
        {
            foreach (var tournamentId in joined.ToList())
            {
                await hub.InvokeAsync(TournamentHubContract.JoinTournament, tournamentId);
            }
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
