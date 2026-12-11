using System.Net;
using System.Net.Http.Json;
using TurniejePro.Blazor.Services;
using TurniejePro.Contracts.Auth;

namespace TurniejePro.Blazor.Tests;

// KAN-355: odświeżanie tokena, wylogowanie i odtwarzanie sesji po odświeżeniu strony.
public class AuthSessionTests
{
    private const string RefreshPath = "/api/v1/auth/refresh";
    private const string LogoutPath = "/api/v1/auth/logout";

    [Fact]
    public async Task RefreshAsync_ReplacesSessionWithFreshTokens()
    {
        var fresh = Auth("new-access", "new-refresh");
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, fresh));
        var session = new AuthSession(CreateClient(handler));
        session.Start(Auth("old-access", "old-refresh"));

        var refreshed = await session.RefreshAsync();

        Assert.True(refreshed);
        Assert.Equal("new-access", session.Current?.AccessToken);
        Assert.Equal(RefreshPath, handler.Calls.Single().Path);
        Assert.Contains("old-refresh", handler.Calls.Single().Body);
    }

    [Fact]
    public async Task RefreshAsync_WhenApiRejectsToken_EndsSession()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        var session = new AuthSession(CreateClient(handler));
        session.Start(Auth("old-access", "old-refresh"));

        var refreshed = await session.RefreshAsync();

        Assert.False(refreshed);
        Assert.Null(session.Current);
        Assert.True(session.WasExpired);
    }

    [Fact]
    public async Task RefreshAsync_WhenNetworkFails_KeepsSessionUntilItExpires()
    {
        var handler = new StubHandler(_ => throw new HttpRequestException("API niedostępne"));
        var session = new AuthSession(CreateClient(handler));
        session.Start(Auth("old-access", "old-refresh"));

        var refreshed = await session.RefreshAsync();

        Assert.False(refreshed);
        Assert.NotNull(session.Current);
        Assert.False(session.WasExpired);
    }

    [Fact]
    public async Task RefreshAsync_WithoutRefreshToken_ReturnsFalseWithoutCallingApi()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        var session = new AuthSession(CreateClient(handler));
        session.Start(Auth("old-access", refresh: null));

        var refreshed = await session.RefreshAsync();

        Assert.False(refreshed);
        Assert.Empty(handler.Calls);
    }

    [Fact]
    public async Task LogoutAsync_ClearsSessionAndRevokesRefreshTokenInApi()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NoContent));
        var session = new AuthSession(CreateClient(handler));
        session.Start(Auth("access", "refresh-to-revoke"));

        await session.LogoutAsync();

        Assert.Null(session.Current);
        var call = Assert.Single(handler.Calls);
        Assert.Equal(LogoutPath, call.Path);
        Assert.Contains("refresh-to-revoke", call.Body);
    }

    [Fact]
    public async Task RestoreAsync_WithExpiredAccessToken_RefreshesSession()
    {
        var fresh = Auth("new-access", "new-refresh");
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, fresh));
        var session = new AuthSession(CreateClient(handler));
        var expired = Auth("old-access", "old-refresh", DateTimeOffset.UtcNow.AddMinutes(-1));

        var restored = await session.RestoreAsync(expired);

        Assert.True(restored);
        Assert.Equal("new-access", session.Current?.AccessToken);
    }

    [Fact]
    public async Task RestoreAsync_WithExpiredTokenAndNoRefreshToken_ReturnsFalse()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        var session = new AuthSession(CreateClient(handler));
        var expired = Auth("old-access", refresh: null, DateTimeOffset.UtcNow.AddMinutes(-1));

        var restored = await session.RestoreAsync(expired);

        Assert.False(restored);
        Assert.Null(session.Current);
        Assert.True(session.WasExpired);
        Assert.Empty(handler.Calls);
    }

    private static AuthResponse Auth(string access, string? refresh, DateTimeOffset? expiresAt = null) =>
        new(access, expiresAt ?? DateTimeOffset.UtcNow.AddMinutes(60), Guid.NewGuid(), "user@test.com", ["User"], refresh);

    private static HttpResponseMessage Json(HttpStatusCode statusCode, AuthResponse body) =>
        new(statusCode) { Content = JsonContent.Create(body) };

    private static AuthApiClient CreateClient(HttpMessageHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") }, new ClientAddress());

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(string Path, string Body)> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            Calls.Add((request.RequestUri!.AbsolutePath, body));
            return respond(request);
        }
    }
}
