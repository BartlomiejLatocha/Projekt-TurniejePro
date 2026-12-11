using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TurniejePro.Api.Auth;
using TurniejePro.Contracts.Auth;

namespace TurniejePro.Tests;

/// <summary>
/// Limit prób logowania i rejestracji (KAN-350): 3 żądania na minutę na endpoint i adres IP.
/// Każdy test używa własnych adresów, bo liczniki żyją w jednej instancji API przez cały zestaw testów.
/// </summary>
public class AuthRateLimitingIntegrationTests(RateLimitedWebApplicationFactory factory) : IClassFixture<RateLimitedWebApplicationFactory>
{
    private const string LoginUrl = "/api/v1/auth/login";
    private const string RegisterUrl = "/api/v1/auth/register";

    private readonly HttpClient _client = factory.CreateClient();

    [Fact]
    public async Task Login_AfterLimit_Returns429_WithPolishProblemAndRetryAfter()
    {
        var ip = NewIp();
        for (var i = 0; i < RateLimitedWebApplicationFactory.PermitLimit; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(ip)).StatusCode);
        }

        using var rejected = await LoginAsync(ip);

        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
        Assert.Equal("application/problem+json", rejected.Content.Headers.ContentType?.MediaType);
        var retryAfter = int.Parse(rejected.Headers.GetValues("Retry-After").Single(), System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(retryAfter, 1, 60);
        using var json = JsonDocument.Parse(await rejected.Content.ReadAsStringAsync());
        Assert.Equal(429, json.RootElement.GetProperty("status").GetInt32());
        Assert.Equal("Zbyt wiele prób", json.RootElement.GetProperty("title").GetString());
        Assert.Equal($"Zbyt wiele prób. Spróbuj ponownie za {retryAfter} s.", json.RootElement.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Login_WithCorrectPassword_IsAlsoCounted()
    {
        var ip = NewIp();
        var email = await RegisterAccountAsync();
        for (var i = 0; i < RateLimitedWebApplicationFactory.PermitLimit; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await LoginAsync(ip, email, Password)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await LoginAsync(ip, email, Password)).StatusCode);
    }

    [Fact]
    public async Task Register_AfterLimit_Returns429_AndDoesNotCreateAccount()
    {
        var ip = NewIp();
        for (var i = 0; i < RateLimitedWebApplicationFactory.PermitLimit; i++)
        {
            Assert.Equal(HttpStatusCode.Created, (await RegisterAsync(ip, NewEmail())).StatusCode);
        }

        var blockedEmail = NewEmail();
        Assert.Equal(HttpStatusCode.TooManyRequests, (await RegisterAsync(ip, blockedEmail)).StatusCode);

        // Konto nie powstało: rejestracja z innego adresu przechodzi (409 oznaczałoby, że już istnieje)
        Assert.Equal(HttpStatusCode.Created, (await RegisterAsync(NewIp(), blockedEmail)).StatusCode);
    }

    [Fact]
    public async Task OtherAddress_HasItsOwnLimit()
    {
        var blocked = NewIp();
        await ExhaustLoginAsync(blocked);

        Assert.Equal(HttpStatusCode.TooManyRequests, (await LoginAsync(blocked)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(NewIp())).StatusCode);
    }

    [Fact]
    public async Task LoginAndRegister_HaveSeparateLimits()
    {
        var ip = NewIp();
        await ExhaustLoginAsync(ip);

        Assert.Equal(HttpStatusCode.Created, (await RegisterAsync(ip, NewEmail())).StatusCode);
    }

    [Fact]
    public async Task OtherEndpoints_AreNotLimited()
    {
        var ip = NewIp();
        await ExhaustLoginAsync(ip);

        for (var i = 0; i < RateLimitedWebApplicationFactory.PermitLimit * 2; i++)
        {
            using var refresh = Send(HttpMethod.Post, "/api/v1/auth/refresh", ip, new RefreshRequest("nieznany-token"));
            Assert.Equal(HttpStatusCode.Unauthorized, (await _client.SendAsync(refresh)).StatusCode);
            using var tournaments = Send(HttpMethod.Get, "/api/v1/tournaments", ip);
            Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(tournaments)).StatusCode);
        }
    }

    [Fact]
    public async Task ForwardedFor_FromUntrustedSender_IsIgnored()
    {
        // Żądanie nie przychodzi z lokalnego serwera Blazora, więc zmiana X-Forwarded-For nie obchodzi limitu
        var remote = NewIp();
        for (var i = 0; i <= RateLimitedWebApplicationFactory.PermitLimit; i++)
        {
            using var request = Send(HttpMethod.Post, LoginUrl, NewIp(), WrongLogin());
            request.Headers.Add(TestRemoteAddressStartupFilter.Header, remote);
            using var response = await _client.SendAsync(request);

            Assert.Equal(i < RateLimitedWebApplicationFactory.PermitLimit ? HttpStatusCode.Unauthorized : HttpStatusCode.TooManyRequests, response.StatusCode);
        }
    }

    [Fact]
    public async Task WithoutForwardedFor_LocalCallersShareOneLimit()
    {
        // Bez nagłówka wszystkie wywołania z serwera Blazora wyglądają na jeden adres (dlatego Blazor go wysyła)
        for (var i = 0; i < RateLimitedWebApplicationFactory.PermitLimit; i++)
        {
            using var allowed = Send(HttpMethod.Post, LoginUrl, forwardedFor: null, WrongLogin());
            allowed.Headers.Add(TestRemoteAddressStartupFilter.Header, "10.99.0.1");
            Assert.Equal(HttpStatusCode.Unauthorized, (await _client.SendAsync(allowed)).StatusCode);
        }

        using var blocked = Send(HttpMethod.Post, LoginUrl, forwardedFor: null, WrongLogin());
        blocked.Headers.Add(TestRemoteAddressStartupFilter.Header, "10.99.0.1");
        Assert.Equal(HttpStatusCode.TooManyRequests, (await _client.SendAsync(blocked)).StatusCode);
    }

    [Fact]
    public void Options_DefaultToTenPerMinute()
    {
        var defaults = new AuthRateLimitOptions();

        Assert.Equal((10, 60), (defaults.PermitLimit, defaults.WindowSeconds));
    }

    [Theory]
    [InlineData("0", "60")]
    [InlineData("10", "0")]
    [InlineData("-1", "60")]
    public void Options_RejectNonPositiveValues(string permitLimit, string windowSeconds)
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["RateLimiting:Auth:PermitLimit"] = permitLimit,
                ["RateLimiting:Auth:WindowSeconds"] = windowSeconds
            })
            .Build();
        services.AddAuthRateLimiting(configuration);
        using var provider = services.BuildServiceProvider();

        Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<AuthRateLimitOptions>>().Value);
    }

    [Fact]
    public void PartitionKey_CombinesAddressAndPath_IgnoringCase()
    {
        var lower = new DefaultHttpContext();
        lower.Connection.RemoteIpAddress = IPAddress.Parse("10.1.2.3");
        lower.Request.Path = "/api/v1/auth/login";
        var upper = new DefaultHttpContext();
        upper.Connection.RemoteIpAddress = IPAddress.Parse("10.1.2.3");
        upper.Request.Path = "/API/V1/AUTH/LOGIN";
        var noAddress = new DefaultHttpContext();
        noAddress.Request.Path = "/api/v1/auth/login";

        Assert.Equal(AuthRateLimitingExtensions.PartitionKey(lower), AuthRateLimitingExtensions.PartitionKey(upper));
        Assert.StartsWith("nieznany|", AuthRateLimitingExtensions.PartitionKey(noAddress), StringComparison.Ordinal);
    }

    private const string Password = "Haslo1234A";

    private static string NewIp() => $"203.0.{Random.Shared.Next(0, 255)}.{Random.Shared.Next(1, 255)}";

    private static string NewEmail() => $"limit_{Guid.NewGuid():N}@test.pl";

    private static LoginRequest WrongLogin() => new("nie-ma-takiego@test.pl", "ZleHaslo123");

    private static HttpRequestMessage Send(HttpMethod method, string url, string? forwardedFor, object? body = null)
    {
        var request = new HttpRequestMessage(method, url);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (forwardedFor is not null)
        {
            request.Headers.Add("X-Forwarded-For", forwardedFor);
        }

        return request;
    }

    private async Task<HttpResponseMessage> LoginAsync(string ip, string? email = null, string? password = null)
    {
        using var request = Send(HttpMethod.Post, LoginUrl, ip,
            email is null ? WrongLogin() : new LoginRequest(email, password!));
        return await _client.SendAsync(request);
    }

    private async Task<HttpResponseMessage> RegisterAsync(string ip, string email)
    {
        using var request = Send(HttpMethod.Post, RegisterUrl, ip, new RegisterRequest(email, Password));
        return await _client.SendAsync(request);
    }

    private async Task<string> RegisterAccountAsync()
    {
        var email = NewEmail();
        Assert.Equal(HttpStatusCode.Created, (await RegisterAsync(NewIp(), email)).StatusCode);
        return email;
    }

    private async Task ExhaustLoginAsync(string ip)
    {
        for (var i = 0; i < RateLimitedWebApplicationFactory.PermitLimit; i++)
        {
            using var response = await LoginAsync(ip);
        }
    }
}

/// <summary>API z niskim limitem prób; połączenia udają lokalny serwer Blazora (loopback), chyba że test poda inny adres.</summary>
public class RateLimitedWebApplicationFactory : CustomWebApplicationFactory
{
    public const int PermitLimit = 3;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting("RateLimiting:Auth:PermitLimit", PermitLimit.ToString(System.Globalization.CultureInfo.InvariantCulture));
        builder.UseSetting("RateLimiting:Auth:WindowSeconds", "60");
        builder.ConfigureServices(services => services.AddTransient<IStartupFilter, TestRemoteAddressStartupFilter>());
    }
}

/// <summary>TestServer nie ma adresu klienta; ustawiamy go przed obsługą nagłówków proxy.</summary>
public sealed class TestRemoteAddressStartupFilter : IStartupFilter
{
    public const string Header = "X-Test-Remote-Ip";

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((context, nextMiddleware) =>
        {
            context.Connection.RemoteIpAddress = context.Request.Headers.TryGetValue(Header, out var value)
                ? IPAddress.Parse(value.ToString())
                : IPAddress.Loopback;
            return nextMiddleware(context);
        });
        next(app);
    };
}
