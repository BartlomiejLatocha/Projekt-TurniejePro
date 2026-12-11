using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TurniejePro.Contracts.Auth;
using TurniejePro.Data;

namespace TurniejePro.Tests;

/// <summary>
/// Rotacja refresh tokenów z zegarem testowym (KAN-354): wygaśnięcie, karencja dla kart przeglądarki dzielących
/// jedną sesję, wykrycie kradzieży po karencji i brak karencji po wylogowaniu.
/// Zegar jest wspólny dla klasy i tylko idzie do przodu, a każdy test zakłada własne konto.
/// </summary>
public class RefreshTokenRotationTests(ClockedWebApplicationFactory factory) : IClassFixture<ClockedWebApplicationFactory>
{
    private const string RefreshPath = "/api/v1/auth/refresh";
    private const string LogoutPath = "/api/v1/auth/logout";

    private readonly HttpClient _client = factory.CreateClient();

    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(ClockedWebApplicationFactory.GraceSeconds);

    [Fact]
    public async Task ValidToken_RotatesAndIsMarkedReplaced()
    {
        var auth = await RegisterAsync();

        var refreshed = await RefreshAsync(auth.RefreshToken!);

        Assert.NotEqual(auth.RefreshToken, refreshed.RefreshToken);
        var tokens = await TokensOfAsync(auth.UserId);
        Assert.Equal(2, tokens.Count);
        Assert.Single(tokens, t => t.RevokedAt is not null && t.ReplacedAt == t.RevokedAt);
        Assert.Single(tokens, t => t.RevokedAt is null);
    }

    [Fact]
    public async Task ExpiredToken_Returns401_AndDoesNotRevokeOtherTokens()
    {
        var expired = await RegisterAsync();
        factory.Clock.Advance(TimeSpan.FromDays(30) + TimeSpan.FromSeconds(1));
        var fresh = await LoginAsync(expired.Email);

        var response = await PostRefreshAsync(expired.RefreshToken!);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostRefreshAsync(fresh.RefreshToken!)).StatusCode);
    }

    [Fact]
    public async Task TokenJustBeforeExpiry_StillWorks()
    {
        var auth = await RegisterAsync();
        factory.Clock.Advance(TimeSpan.FromDays(30) - TimeSpan.FromSeconds(1));

        Assert.Equal(HttpStatusCode.OK, (await PostRefreshAsync(auth.RefreshToken!)).StatusCode);
    }

    [Fact]
    public async Task ReuseWithinGrace_SecondTabGetsOwnToken_AndFirstTabStaysLoggedIn()
    {
        var shared = await RegisterAsync();
        var firstTab = await RefreshAsync(shared.RefreshToken!);
        factory.Clock.Advance(Grace - TimeSpan.FromSeconds(1));

        var secondTab = await RefreshAsync(shared.RefreshToken!);

        Assert.NotEqual(firstTab.RefreshToken, secondTab.RefreshToken);
        Assert.Equal(HttpStatusCode.OK, (await PostRefreshAsync(firstTab.RefreshToken!)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostRefreshAsync(secondTab.RefreshToken!)).StatusCode);
    }

    [Fact]
    public async Task ReuseAfterGrace_IsTheft_RevokesEveryTokenOfUser()
    {
        var stolen = await RegisterAsync();
        var latest = await RefreshAsync(stolen.RefreshToken!);
        var otherDevice = await LoginAsync(stolen.Email);
        factory.Clock.Advance(Grace + TimeSpan.FromSeconds(1));

        var reuse = await PostRefreshAsync(stolen.RefreshToken!);

        Assert.Equal(HttpStatusCode.Unauthorized, reuse.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostRefreshAsync(latest.RefreshToken!)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostRefreshAsync(otherDevice.RefreshToken!)).StatusCode);
        Assert.All(await TokensOfAsync(stolen.UserId), t => Assert.NotNull(t.RevokedAt));
    }

    [Fact]
    public async Task ReuseOfTokenFromGraceRefresh_AfterGrace_IsAlsoTheft()
    {
        var shared = await RegisterAsync();
        await RefreshAsync(shared.RefreshToken!);
        var secondTab = await RefreshAsync(shared.RefreshToken!); // w karencji
        var secondTabNext = await RefreshAsync(secondTab.RefreshToken!);
        factory.Clock.Advance(Grace + TimeSpan.FromSeconds(1));

        Assert.Equal(HttpStatusCode.Unauthorized, (await PostRefreshAsync(secondTab.RefreshToken!)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostRefreshAsync(secondTabNext.RefreshToken!)).StatusCode);
    }

    [Fact]
    public async Task AfterLogout_TokenGetsNoGrace_EvenImmediately()
    {
        var auth = await RegisterAsync();

        var logout = await _client.PostAsJsonAsync(LogoutPath, new RefreshRequest(auth.RefreshToken!));
        var refresh = await PostRefreshAsync(auth.RefreshToken!);

        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);
        var token = Assert.Single(await TokensOfAsync(auth.UserId));
        Assert.Null(token.ReplacedAt);
    }

    [Fact]
    public async Task LogoutTwice_AndLogoutOfRotatedToken_Return204()
    {
        var auth = await RegisterAsync();
        var refreshed = await RefreshAsync(auth.RefreshToken!);

        var rotated = await _client.PostAsJsonAsync(LogoutPath, new RefreshRequest(auth.RefreshToken!));
        var first = await _client.PostAsJsonAsync(LogoutPath, new RefreshRequest(refreshed.RefreshToken!));
        var second = await _client.PostAsJsonAsync(LogoutPath, new RefreshRequest(refreshed.RefreshToken!));

        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.NoContent, HttpStatusCode.NoContent), (rotated.StatusCode, first.StatusCode, second.StatusCode));
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostRefreshAsync(refreshed.RefreshToken!)).StatusCode);
    }

    [Fact]
    public async Task LogoutOfJustRotatedToken_RemovesItsGrace()
    {
        // Karta z nieaktualnym tokenem się wylogowuje: tego tokena nie da się już użyć, nawet w karencji
        var shared = await RegisterAsync();
        var otherTab = await RefreshAsync(shared.RefreshToken!);

        await _client.PostAsJsonAsync(LogoutPath, new RefreshRequest(shared.RefreshToken!));

        Assert.Equal(HttpStatusCode.Unauthorized, (await PostRefreshAsync(shared.RefreshToken!)).StatusCode);

        // Użycie wylogowanego tokena to kradzież, więc unieważnione są też tokeny pozostałych kart
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostRefreshAsync(otherTab.RefreshToken!)).StatusCode);
    }

    [Fact]
    public async Task ParallelRefreshWithSameToken_BothSucceed()
    {
        var auth = await RegisterAsync();

        var responses = await Task.WhenAll(PostRefreshAsync(auth.RefreshToken!), PostRefreshAsync(auth.RefreshToken!));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
    }

    [Fact]
    public async Task ManyParallelRefreshesWithSameToken_AllSucceed_WithDistinctNewTokens()
    {
        var auth = await RegisterAsync();

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => PostRefreshAsync(auth.RefreshToken!)));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        var newTokens = await Task.WhenAll(responses.Select(async r => (await r.Content.ReadFromJsonAsync<AuthResponse>())!.RefreshToken));
        Assert.Equal(newTokens.Length, newTokens.Distinct().Count());
    }

    [Fact]
    public async Task RefreshedAccessToken_WorksForProtectedEndpoint()
    {
        var auth = await RegisterAsync();
        var refreshed = await RefreshAsync(auth.RefreshToken!);

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/me");
        request.Headers.Authorization = new("Bearer", refreshed.AccessToken);
        var me = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
    }

    [Fact]
    public async Task DeletedUser_CannotRefresh()
    {
        var auth = await RegisterAsync();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TurniejeProDbContext>();
            await db.Users.Where(u => u.Id == auth.UserId).ExecuteDeleteAsync();
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await PostRefreshAsync(auth.RefreshToken!)).StatusCode);
    }

    private Task<HttpResponseMessage> PostRefreshAsync(string token) =>
        _client.PostAsJsonAsync(RefreshPath, new RefreshRequest(token));

    private async Task<AuthResponse> RefreshAsync(string token)
    {
        var response = await PostRefreshAsync(token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AuthResponse>())!;
    }

    private async Task<AuthResponse> RegisterAsync()
    {
        var response = await _client.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest($"rotacja_{Guid.NewGuid():N}@test.pl", Password));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AuthResponse>())!;
    }

    private async Task<AuthResponse> LoginAsync(string email)
    {
        var response = await _client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AuthResponse>())!;
    }

    private async Task<List<Data.Identity.RefreshToken>> TokensOfAsync(Guid userId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TurniejeProDbContext>();
        return await db.RefreshTokens.AsNoTracking().Where(t => t.UserId == userId).ToListAsync();
    }

    private const string Password = "Haslo1234A";
}

/// <summary>API z ręcznie przesuwanym zegarem (wygasanie i karencja refresh tokenów).</summary>
public class ClockedWebApplicationFactory : CustomWebApplicationFactory
{
    public const int GraceSeconds = 60;

    public ManualClock Clock { get; } = new(DateTimeOffset.UtcNow);

    // Klasa ma test równoległego odświeżania, a wspólne połączenie w pamięci nie znosi równoległych żądań
    protected override bool UseFileDatabase => true;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting("Jwt:RefreshTokenReuseGraceSeconds", GraceSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);
        });
    }
}

/// <summary>Zegar testowy, który idzie do przodu tylko na żądanie.</summary>
public sealed class ManualClock(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}
