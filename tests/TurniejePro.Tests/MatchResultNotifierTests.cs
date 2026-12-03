using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using TurniejePro.Api.Realtime;
using TurniejePro.Contracts.Matches;
using TurniejePro.Contracts.Realtime;

namespace TurniejePro.Tests;

/// <summary>KAN-324: wysyłka powiadomienia o wyniku do grupy turnieju i zachowanie przy błędzie wysyłki.</summary>
public class MatchResultNotifierTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 18, 30, 0, TimeSpan.Zero);
    private static readonly MatchResponse Match = new(
        Guid.NewGuid(), 1, 1, null, null, 2, 1, MatchStatus.Finished, IsBye: false, ScheduledAt: null);

    [Fact]
    public async Task SendsNotification_ToTournamentGroupOnly()
    {
        var hub = new RecordingHubContext();
        var tournamentId = Guid.NewGuid();

        await CreateNotifier(hub, new RecordingLogger()).MatchResultSavedAsync(tournamentId, Match, CancellationToken.None);

        var (group, method, args) = Assert.Single(hub.Sent);
        Assert.Equal($"tournament-{tournamentId:N}", group);
        Assert.Equal(TournamentHubContract.MatchResultUpdated, method);
        Assert.Equal(new MatchResultUpdatedNotification(tournamentId, Match, Now), Assert.Single(args));
    }

    [Fact]
    public async Task SendFailure_IsLogged_AndDoesNotThrow()
    {
        var hub = new RecordingHubContext { Failure = new InvalidOperationException("brak połączenia") };
        var logger = new RecordingLogger();

        await CreateNotifier(hub, logger).MatchResultSavedAsync(Guid.NewGuid(), Match, CancellationToken.None);

        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Same(hub.Failure, entry.Exception);
        Assert.Contains(Match.Id.ToString(), entry.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancellation_IsNotSwallowed()
    {
        var hub = new RecordingHubContext { Failure = new OperationCanceledException() };

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => CreateNotifier(hub, new RecordingLogger()).MatchResultSavedAsync(Guid.NewGuid(), Match, CancellationToken.None));
    }

    [Fact]
    public async Task NullMatch_Throws()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(
            () => CreateNotifier(new RecordingHubContext(), new RecordingLogger()).MatchResultSavedAsync(Guid.NewGuid(), null!, CancellationToken.None));
    }

    [Fact]
    public void GroupName_IsStablePerTournament()
    {
        var id = Guid.NewGuid();

        Assert.Equal(TournamentHub.GroupName(id), TournamentHub.GroupName(id));
        Assert.NotEqual(TournamentHub.GroupName(id), TournamentHub.GroupName(Guid.NewGuid()));
    }

    private static SignalRMatchResultNotifier CreateNotifier(RecordingHubContext hub, RecordingLogger logger) =>
        new(hub, new FixedTimeProvider(Now), logger);

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class RecordingLogger : ILogger<SignalRMatchResultNotifier>
    {
        public List<(LogLevel Level, Exception? Exception, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, exception, formatter(state, exception)));
    }

    /// <summary>Kontekst hubu, który zapisuje wysyłki do grup albo rzuca podanym wyjątkiem.</summary>
    private sealed class RecordingHubContext : IHubContext<TournamentHub>
    {
        public RecordingHubContext()
        {
            Clients = new RecordingClients(this);
        }

        public List<(string Group, string Method, object?[] Args)> Sent { get; } = [];

        public Exception? Failure { get; init; }

        public IHubClients Clients { get; }

        public IGroupManager Groups => throw new NotSupportedException();
    }

    private sealed class RecordingClients(RecordingHubContext owner) : IHubClients
    {
        public IClientProxy All => throw new NotSupportedException();

        public IClientProxy Group(string groupName) => new Proxy(owner, groupName);

        public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => throw new NotSupportedException();

        public IClientProxy Client(string connectionId) => throw new NotSupportedException();

        public IClientProxy Clients(IReadOnlyList<string> connectionIds) => throw new NotSupportedException();

        public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => throw new NotSupportedException();

        public IClientProxy Groups(IReadOnlyList<string> groupNames) => throw new NotSupportedException();

        public IClientProxy User(string userId) => throw new NotSupportedException();

        public IClientProxy Users(IReadOnlyList<string> userIds) => throw new NotSupportedException();
    }

    private sealed class Proxy(RecordingHubContext owner, string group) : IClientProxy
    {
        public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default)
        {
            if (owner.Failure is not null)
            {
                return Task.FromException(owner.Failure);
            }

            owner.Sent.Add((group, method, args));
            return Task.CompletedTask;
        }
    }
}
