using System.Net;
using System.Net.Http.Json;
using TurniejePro.Contracts.Auth;

namespace TurniejePro.Tests;

// KAN-355: refresh token z rotacją, wykrywaniem ponownego użycia i unieważnianiem przy wylogowaniu.
public class RefreshTokenIntegrationTests : IClassFixture<CustomWebApplicationFactory>
{
    private const string RefreshPath = "/api/v1/auth/refresh";
    private const string LogoutPath = "/api/v1/auth/logout";

    private readonly HttpClient _client;

    public RefreshTokenIntegrationTests(CustomWebApplicationFactory factory)
    {
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task Register_ReturnsRefreshToken()
    {
        var auth = await RegisterAsync();

        Assert.False(string.IsNullOrEmpty(auth.RefreshToken));
    }

    [Fact]
    public async Task Refresh_ReturnsNewAccessAndRefreshToken()
    {
        var auth = await RegisterAsync();

        var response = await _client.PostAsJsonAsync(RefreshPath, new RefreshRequest(auth.RefreshToken!));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var refreshed = await response.Content.ReadFromJsonAsync<AuthResponse>();
        Assert.NotNull(refreshed);
        Assert.NotEmpty(refreshed.AccessToken);
        Assert.Equal(auth.UserId, refreshed.UserId);
        Assert.NotEqual(auth.RefreshToken, refreshed.RefreshToken);
    }

    [Fact]
    public async Task Refresh_OldTokenIsRejectedAfterRotation()
    {
        var auth = await RegisterAsync();
        await RefreshAsync(auth.RefreshToken!);

        var reuse = await _client.PostAsJsonAsync(RefreshPath, new RefreshRequest(auth.RefreshToken!));

        Assert.Equal(HttpStatusCode.Unauthorized, reuse.StatusCode);
    }

    [Fact]
    public async Task Refresh_ReuseOfRotatedToken_RevokesAllUserTokens()
    {
        var first = await RegisterAsync();
        var second = await RefreshAsync(first.RefreshToken!);

        // Ponowne użycie już zamienionego tokena wygląda jak kradzież: unieważniamy też najnowszy token
        await _client.PostAsJsonAsync(RefreshPath, new RefreshRequest(first.RefreshToken!));
        var latest = await _client.PostAsJsonAsync(RefreshPath, new RefreshRequest(second.RefreshToken!));

        Assert.Equal(HttpStatusCode.Unauthorized, latest.StatusCode);
    }

    [Fact]
    public async Task Refresh_UnknownToken_Returns401()
    {
        var response = await _client.PostAsJsonAsync(RefreshPath, new RefreshRequest("nie-ma-takiego-tokena"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Refresh_EmptyToken_Returns400()
    {
        var response = await _client.PostAsJsonAsync(RefreshPath, new RefreshRequest(string.Empty));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Logout_RevokesRefreshToken()
    {
        var auth = await RegisterAsync();

        var logout = await _client.PostAsJsonAsync(LogoutPath, new RefreshRequest(auth.RefreshToken!));
        var refresh = await _client.PostAsJsonAsync(RefreshPath, new RefreshRequest(auth.RefreshToken!));

        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);
    }

    [Fact]
    public async Task Logout_UnknownToken_Returns204()
    {
        var response = await _client.PostAsJsonAsync(LogoutPath, new RefreshRequest("nie-ma-takiego-tokena"));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private async Task<AuthResponse> RegisterAsync()
    {
        var email = $"refresh_{Guid.NewGuid()}@test.com";
        var response = await _client.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest(email, "StrongPassword123!"));
        response.EnsureSuccessStatusCode();

        return (await response.Content.ReadFromJsonAsync<AuthResponse>())!;
    }

    private async Task<AuthResponse> RefreshAsync(string refreshToken)
    {
        var response = await _client.PostAsJsonAsync(RefreshPath, new RefreshRequest(refreshToken));
        response.EnsureSuccessStatusCode();

        return (await response.Content.ReadFromJsonAsync<AuthResponse>())!;
    }
}
