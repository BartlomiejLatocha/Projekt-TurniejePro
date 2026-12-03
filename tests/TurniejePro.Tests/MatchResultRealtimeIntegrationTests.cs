using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using TurniejePro.Contracts.Matches;
using TurniejePro.Contracts.Realtime;
using TurniejePro.Data;
using TurniejePro.Domain;
using TurniejePro.Domain.Enums;
using MatchStatus = TurniejePro.Contracts.Matches.MatchStatus;

namespace TurniejePro.Tests;

/// <summary>
/// KAN-324: po zapisaniu wyniku hub /hubs/tournaments powiadamia klientów zapisanych na ten turniej.
/// Klient SignalR łączy się z serwerem testowym przez long polling (bez prawdziwej sieci).
/// </summary>
public sealed class MatchResultRealtimeIntegrationTests : IClassFixture<CustomWebApplicationFactory>, IAsyncLifetime
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly CustomWebApplicationFactory _factory;
    private readonly HttpClient _organizer;
    private readonly List<HubConnection> _connections = [];

    public MatchResultRealtimeIntegrationTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
        _organizer = factory.CreateClient();
        _organizer.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", new TestTokens(factory.Services).ForRoles("Admin"));
    }

    [Fact]
    public async Task AnonymousViewer_ReceivesResult_AfterOrganizerSavesIt()
    {
        var (tournamentId, matchId) = await SeedTournamentWithMatchAsync(TournamentFormat.League);
        var viewer = await ConnectAsync();
        var received = Record<MatchResultUpdatedNotification>(viewer);
        await viewer.InvokeAsync(TournamentHubContract.JoinTournament, tournamentId);
        var before = DateTimeOffset.UtcNow;

        var response = await SaveResultAsync(tournamentId, matchId, 2, 1);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var notification = await NextAsync(received);
        Assert.Equal(tournamentId, notification.TournamentId);
        Assert.Equal((matchId, 2, 1, MatchStatus.Finished), (notification.Match.Id, notification.Match.HomeScore, notification.Match.AwayScore, notification.Match.Status));
        Assert.Equal("Drużyna A", notification.Match.HomeTeam?.Name);
        Assert.InRange(notification.UpdatedAt, before, DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task Notification_HasTheSameMatchAsTheHttpResponse()
    {
        var (tournamentId, matchId) = await SeedTournamentWithMatchAsync(TournamentFormat.League);
        var viewer = await JoinAsync(tournamentId);
        var received = Record<MatchResultUpdatedNotification>(viewer);

        var match = await (await SaveResultAsync(tournamentId, matchId, 3, 3)).Content.ReadFromJsonAsync<MatchResponse>();

        Assert.Equal(match, (await NextAsync(received)).Match);
    }

    [Fact]
    public async Task Notification_IsCamelCaseJson_WithStatusAsText()
    {
        // Kształt JSON ważny dla klientów spoza .NET (np. JavaScript)
        var (tournamentId, matchId) = await SeedTournamentWithMatchAsync(TournamentFormat.League);
        var viewer = await JoinAsync(tournamentId);
        var received = Record<JsonElement>(viewer);

        await SaveResultAsync(tournamentId, matchId, 1, 0);

        var json = await NextAsync(received);
        Assert.Equal(tournamentId, json.GetProperty("tournamentId").GetGuid());
        Assert.Equal("Finished", json.GetProperty("match").GetProperty("status").GetString());
        Assert.Equal(1, json.GetProperty("match").GetProperty("homeScore").GetInt32());
        Assert.True(json.TryGetProperty("updatedAt", out _));
    }

    [Fact]
    public async Task ChangedResult_IsSentAgain()
    {
        var (tournamentId, matchId) = await SeedTournamentWithMatchAsync(TournamentFormat.League);
        var viewer = await JoinAsync(tournamentId);
        var received = Record<MatchResultUpdatedNotification>(viewer);

        await SaveResultAsync(tournamentId, matchId, 1, 0);
        await SaveResultAsync(tournamentId, matchId, 1, 2);

        Assert.Equal((1, 0), Score(await NextAsync(received)));
        Assert.Equal((1, 2), Score(await NextAsync(received)));
    }

    [Fact]
    public async Task ViewerOfAnotherTournament_DoesNotReceiveIt()
    {
        var (first, firstMatch) = await SeedTournamentWithMatchAsync(TournamentFormat.League);
        var (second, secondMatch) = await SeedTournamentWithMatchAsync(TournamentFormat.League);
        var viewer = await JoinAsync(second);
        var received = Record<MatchResultUpdatedNotification>(viewer);

        await SaveResultAsync(first, firstMatch, 5, 0);
        await SaveResultAsync(second, secondMatch, 0, 1);

        // Powiadomienia przychodzą w kolejności wysyłki, więc pierwsze musi już być z drugiego turnieju
        var notification = await NextAsync(received);
        Assert.Equal((second, secondMatch), (notification.TournamentId, notification.Match.Id));
    }

    [Fact]
    public async Task ViewerWhoLeft_DoesNotReceiveIt()
    {
        var (left, leftMatch) = await SeedTournamentWithMatchAsync(TournamentFormat.League);
        var (stayed, stayedMatch) = await SeedTournamentWithMatchAsync(TournamentFormat.League);
        var viewer = await JoinAsync(left);
        await viewer.InvokeAsync(TournamentHubContract.JoinTournament, stayed);
        var received = Record<MatchResultUpdatedNotification>(viewer);
        await viewer.InvokeAsync(TournamentHubContract.LeaveTournament, left);

        await SaveResultAsync(left, leftMatch, 2, 0);
        await SaveResultAsync(stayed, stayedMatch, 0, 2);

        Assert.Equal(stayed, (await NextAsync(received)).TournamentId);
    }

    [Fact]
    public async Task EveryViewerOfTheTournament_ReceivesIt()
    {
        var (tournamentId, matchId) = await SeedTournamentWithMatchAsync(TournamentFormat.League);
        var first = Record<MatchResultUpdatedNotification>(await JoinAsync(tournamentId));
        var second = Record<MatchResultUpdatedNotification>(await JoinAsync(tournamentId));

        await SaveResultAsync(tournamentId, matchId, 4, 4);

        Assert.Equal(matchId, (await NextAsync(first)).Match.Id);
        Assert.Equal(matchId, (await NextAsync(second)).Match.Id);
    }

    [Fact]
    public async Task RejectedResult_IsNotSent()
    {
        var (tournamentId, matchId) = await SeedTournamentWithMatchAsync(TournamentFormat.Cup);
        var viewer = await JoinAsync(tournamentId);
        var received = Record<MatchResultUpdatedNotification>(viewer);

        var draw = await SaveResultAsync(tournamentId, matchId, 2, 2); // remis w pucharze: 400
        await SaveResultAsync(tournamentId, matchId, 2, 1);

        Assert.Equal(HttpStatusCode.BadRequest, draw.StatusCode);
        Assert.Equal((2, 1), Score(await NextAsync(received)));
    }

    [Fact]
    public async Task ForbiddenResult_IsNotSent()
    {
        var (tournamentId, matchId) = await SeedTournamentWithMatchAsync(TournamentFormat.League);
        var viewer = await JoinAsync(tournamentId);
        var received = Record<MatchResultUpdatedNotification>(viewer);
        using var stranger = _factory.CreateClient();
        stranger.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", new TestTokens(_factory.Services).ForRoles("User"));

        var forbidden = await stranger.PutAsJsonAsync(ResultUrl(tournamentId, matchId), new UpdateMatchResultRequest(9, 0));
        await SaveResultAsync(tournamentId, matchId, 1, 1);

        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Equal((1, 1), Score(await NextAsync(received)));
    }

    [Fact]
    public async Task JoinUnknownTournament_FailsWithMessage()
    {
        var viewer = await ConnectAsync();

        var error = await Assert.ThrowsAsync<HubException>(
            () => viewer.InvokeAsync(TournamentHubContract.JoinTournament, Guid.NewGuid()));

        Assert.Contains("Nie znaleziono turnieju.", error.Message, StringComparison.Ordinal);
        Assert.Equal(HubConnectionState.Connected, viewer.State);
    }

    [Fact]
    public async Task Negotiate_WorksWithoutToken()
    {
        using var anonymous = _factory.CreateClient();

        var response = await anonymous.PostAsync($"{TournamentHubContract.Path}/negotiate?negotiateVersion=1", null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var connection in _connections)
        {
            await connection.DisposeAsync();
        }

        _organizer.Dispose();
    }

    private static string ResultUrl(Guid tournamentId, Guid matchId) =>
        $"/api/v1/tournaments/{tournamentId}/matches/{matchId}/result";

    private static (int?, int?) Score(MatchResultUpdatedNotification notification) =>
        (notification.Match.HomeScore, notification.Match.AwayScore);

    private Task<HttpResponseMessage> SaveResultAsync(Guid tournamentId, Guid matchId, int home, int away) =>
        _organizer.PutAsJsonAsync(ResultUrl(tournamentId, matchId), new UpdateMatchResultRequest(home, away));

    private async Task<HubConnection> ConnectAsync()
    {
        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(_factory.Server.BaseAddress, TournamentHubContract.Path), options =>
            {
                options.HttpMessageHandlerFactory = _ => _factory.Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
            })
            .Build();
        _connections.Add(connection);
        await connection.StartAsync();
        return connection;
    }

    private async Task<HubConnection> JoinAsync(Guid tournamentId)
    {
        var connection = await ConnectAsync();
        await connection.InvokeAsync(TournamentHubContract.JoinTournament, tournamentId);
        return connection;
    }

    private static ChannelReader<T> Record<T>(HubConnection connection)
    {
        var channel = Channel.CreateUnbounded<T>();
        connection.On<T>(TournamentHubContract.MatchResultUpdated, item => channel.Writer.TryWrite(item));
        return channel.Reader;
    }

    private static async Task<T> NextAsync<T>(ChannelReader<T> reader)
    {
        using var cancellation = new CancellationTokenSource(Timeout);
        return await reader.ReadAsync(cancellation.Token);
    }

    private async Task<(Guid TournamentId, Guid MatchId)> SeedTournamentWithMatchAsync(TournamentFormat format)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TurniejeProDbContext>();

        var tournament = new Tournament($"Na żywo {Guid.NewGuid()}", "Opis", format, DateTimeOffset.UtcNow.AddDays(1), 4, null);
        tournament.Start();
        var home = new Team("Drużyna A", tournament.Id);
        home.Accept();
        var away = new Team("Drużyna B", tournament.Id);
        away.Accept();
        var match = new Match(tournament.Id, 1, 1, home.Id, away.Id);

        db.Tournaments.Add(tournament);
        db.Teams.AddRange(home, away);
        db.Matches.Add(match);
        await db.SaveChangesAsync();

        return (tournament.Id, match.Id);
    }
}
