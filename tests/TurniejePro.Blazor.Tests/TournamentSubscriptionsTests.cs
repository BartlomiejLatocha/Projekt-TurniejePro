using TurniejePro.Blazor.Services;

namespace TurniejePro.Blazor.Tests;

public class TournamentSubscriptionsTests
{
    [Fact]
    public async Task Join_WhenJoinFails_DoesNotRememberTournamentAndNextAttemptJoinsAgain()
    {
        var subscriptions = new TournamentSubscriptions();
        var tournamentId = Guid.NewGuid();
        var attempts = 0;

        Task Join(Guid id)
        {
            attempts++;
            if (attempts == 1)
            {
                throw new InvalidOperationException("Hub chwilowo niedostępny.");
            }

            return Task.CompletedTask;
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => subscriptions.JoinAsync(tournamentId, Join));
        Assert.Empty(subscriptions.Snapshot());

        await subscriptions.JoinAsync(tournamentId, Join);

        Assert.Equal(2, attempts);
        Assert.Equal([tournamentId], subscriptions.Snapshot());
    }

    [Fact]
    public async Task Join_WhenAlreadyJoined_DoesNotCallHubAgain()
    {
        var subscriptions = new TournamentSubscriptions();
        var tournamentId = Guid.NewGuid();
        var calls = 0;
        Task Join(Guid id)
        {
            calls++;
            return Task.CompletedTask;
        }

        await subscriptions.JoinAsync(tournamentId, Join);
        await subscriptions.JoinAsync(tournamentId, Join);

        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Snapshot_ReturnsEveryTournamentJoinedSuccessfully()
    {
        var subscriptions = new TournamentSubscriptions();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();

        await subscriptions.JoinAsync(first, _ => Task.CompletedTask);
        await subscriptions.JoinAsync(second, _ => Task.CompletedTask);

        Assert.Equal(new[] { first, second }, subscriptions.Snapshot());
    }

    [Fact]
    public async Task RejoinAll_WhenOneTournamentFails_ReportsItRemovesItAndJoinsTheRest()
    {
        var subscriptions = new TournamentSubscriptions();
        var first = Guid.NewGuid();
        var missing = Guid.NewGuid();
        var last = Guid.NewGuid();
        await subscriptions.JoinAsync(first, _ => Task.CompletedTask);
        await subscriptions.JoinAsync(missing, _ => Task.CompletedTask);
        await subscriptions.JoinAsync(last, _ => Task.CompletedTask);

        var rejoined = new List<Guid>();
        var reported = new List<Guid>();
        var failure = new InvalidOperationException("Turniej nie istnieje.");

        await subscriptions.RejoinAllAsync(
            id =>
            {
                if (id == missing)
                {
                    throw failure;
                }

                rejoined.Add(id);
                return Task.CompletedTask;
            },
            (id, exception) =>
            {
                reported.Add(id);
                Assert.Same(failure, exception);
            });

        Assert.Equal([first, last], rejoined);
        Assert.Equal([missing], reported);
        Assert.Equal([first, last], subscriptions.Snapshot());
    }

    [Fact]
    public async Task Join_PassesTheTournamentIdToTheHubCall()
    {
        var subscriptions = new TournamentSubscriptions();
        var tournamentId = Guid.NewGuid();
        Guid? received = null;

        await subscriptions.JoinAsync(tournamentId, id =>
        {
            received = id;
            return Task.CompletedTask;
        });

        Assert.Equal(tournamentId, received);
    }

    [Fact]
    public async Task Leave_WhileAnotherPageStillUsesTournament_DoesNotLeaveHub()
    {
        var subscriptions = new TournamentSubscriptions();
        var tournamentId = Guid.NewGuid();
        var leaves = 0;
        Task Leave(Guid id)
        {
            leaves++;
            return Task.CompletedTask;
        }

        await subscriptions.JoinAsync(tournamentId, _ => Task.CompletedTask);
        await subscriptions.JoinAsync(tournamentId, _ => Task.CompletedTask);

        await subscriptions.LeaveAsync(tournamentId, Leave);

        Assert.Equal(0, leaves);
        Assert.Equal([tournamentId], subscriptions.Snapshot());
    }

    [Fact]
    public async Task Leave_LastPage_LeavesHubOnceAndForgetsTournament()
    {
        var subscriptions = new TournamentSubscriptions();
        var tournamentId = Guid.NewGuid();
        var left = new List<Guid>();
        Task Leave(Guid id)
        {
            left.Add(id);
            return Task.CompletedTask;
        }

        await subscriptions.JoinAsync(tournamentId, _ => Task.CompletedTask);
        await subscriptions.JoinAsync(tournamentId, _ => Task.CompletedTask);
        await subscriptions.LeaveAsync(tournamentId, Leave);
        await subscriptions.LeaveAsync(tournamentId, Leave);

        Assert.Equal([tournamentId], left);
        Assert.Empty(subscriptions.Snapshot());
    }

    [Fact]
    public async Task Leave_WithoutJoin_DoesNothing()
    {
        var subscriptions = new TournamentSubscriptions();
        var calls = 0;
        Task Leave(Guid id)
        {
            calls++;
            return Task.CompletedTask;
        }

        await subscriptions.LeaveAsync(Guid.NewGuid(), Leave);

        Assert.Equal(0, calls);
    }
}
