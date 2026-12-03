using Microsoft.AspNetCore.SignalR;
using TurniejePro.Contracts.Matches;
using TurniejePro.Contracts.Realtime;

namespace TurniejePro.Api.Realtime;

/// <summary>Powiadamia klientów turnieju o zapisanym wyniku meczu.</summary>
public interface IMatchResultNotifier
{
    /// <summary>Wysyła powiadomienie po zapisie wyniku. Nie rzuca wyjątku, gdy wysłanie się nie uda.</summary>
    Task MatchResultSavedAsync(Guid tournamentId, MatchResponse match, CancellationToken cancellationToken);
}

/// <summary>
/// Wysyła <see cref="TournamentHubContract.MatchResultUpdated"/> do grupy turnieju w <see cref="TournamentHub"/>.
/// Wynik jest już zapisany, więc błąd wysyłki tylko logujemy: organizator dostaje 200, a klienci zobaczą wynik po odświeżeniu.
/// </summary>
public sealed partial class SignalRMatchResultNotifier : IMatchResultNotifier
{
    private readonly IHubContext<TournamentHub> _hub;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<SignalRMatchResultNotifier> _logger;

    public SignalRMatchResultNotifier(
        IHubContext<TournamentHub> hub,
        TimeProvider timeProvider,
        ILogger<SignalRMatchResultNotifier> logger)
    {
        _hub = hub;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task MatchResultSavedAsync(Guid tournamentId, MatchResponse match, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(match);

        var notification = new MatchResultUpdatedNotification(tournamentId, match, _timeProvider.GetUtcNow());
        try
        {
            await _hub.Clients
                .Group(TournamentHub.GroupName(tournamentId))
                .SendAsync(TournamentHubContract.MatchResultUpdated, notification, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogSendFailed(_logger, exception, tournamentId, match.Id);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Nie udało się wysłać powiadomienia o wyniku meczu {MatchId} w turnieju {TournamentId}.")]
    private static partial void LogSendFailed(ILogger logger, Exception exception, Guid tournamentId, Guid matchId);
}
