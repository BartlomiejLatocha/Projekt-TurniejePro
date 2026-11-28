using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TurniejePro.Api.Errors;
using TurniejePro.Api.Payments;
using TurniejePro.Contracts.Payments;
using TurniejePro.Domain.Exceptions;
using TurniejePro.Domain.Payments;

namespace TurniejePro.Tests;

/// <summary>
/// Konfiguracja PayPala (KAN-288): tryb Fake bez sekretów, tryb Sandbox z wymaganymi danymi, blokada adresu
/// produkcyjnego, atrapa, cache tokenu, endpoint /payments/config i mapowanie błędu operatora na 502.
/// </summary>
public class PayPalConfigurationTests
{
    // --- Walidacja opcji ---

    [Fact]
    public void Fake_NeedsNoCredentials()
    {
        Assert.True(Validate(new PayPalOptions()).Succeeded);
    }

    [Fact]
    public void Sandbox_WithCredentials_IsValid()
    {
        Assert.True(Validate(new PayPalOptions { Mode = PayPalMode.Sandbox, ClientId = "id", Secret = "secret" }).Succeeded);
    }

    [Theory]
    [InlineData("https://api-m.paypal.com")]
    [InlineData("https://api.paypal.com")]
    [InlineData("http://api-m.sandbox.paypal.com")]
    [InlineData("https://zly-adres.example.com")]
    public void Sandbox_WithNonSandboxUrl_IsRejected(string url)
    {
        var result = Validate(new PayPalOptions { Mode = PayPalMode.Sandbox, BaseUrl = new Uri(url), ClientId = "id", Secret = "secret" });

        Assert.True(result.Failed);
        Assert.Contains("sandbox", result.FailureMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, "secret", "PayPal:ClientId")]
    [InlineData("id", null, "PayPal:Secret")]
    [InlineData(" ", " ", "PayPal:ClientId")]
    public void Sandbox_WithoutCredentials_IsRejected(string? clientId, string? secret, string expectedKey)
    {
        var result = Validate(new PayPalOptions { Mode = PayPalMode.Sandbox, ClientId = clientId, Secret = secret });

        Assert.True(result.Failed);
        Assert.Contains(expectedKey, result.FailureMessage, StringComparison.Ordinal);
    }

    // --- Start aplikacji i DI ---

    [Fact]
    public async Task App_DefaultsToFake_AndConfigEndpointHidesSecret()
    {
        await using var factory = new PayPalFactory();
        using var client = factory.CreateClient();

        Assert.IsType<FakePayPalClient>(factory.Services.GetRequiredService<IPayPalClient>());
        var config = await client.GetFromJsonAsync<PaymentConfigResponse>("/api/v1/payments/config");
        Assert.Equal(new PaymentConfigResponse("Fake", null, "PLN"), config);
    }

    [Fact]
    public async Task App_InSandbox_UsesRealClient_AndReturnsOnlyClientId()
    {
        await using var factory = new PayPalFactory(("PayPal:Mode", "Sandbox"), ("PayPal:ClientId", "public-id"), ("PayPal:Secret", "TOP-SECRET"));
        using var client = factory.CreateClient();

        using var scope = factory.Services.CreateScope();
        Assert.IsType<PayPalClient>(scope.ServiceProvider.GetRequiredService<IPayPalClient>());

        var raw = await client.GetStringAsync("/api/v1/payments/config");
        Assert.Contains("public-id", raw, StringComparison.Ordinal);
        Assert.Contains("Sandbox", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("TOP-SECRET", raw, StringComparison.Ordinal);
    }

    [Fact]
    public async Task App_InSandbox_WithProductionUrl_RefusesToStart()
    {
        await using var factory = new PayPalFactory(
            ("PayPal:Mode", "Sandbox"), ("PayPal:BaseUrl", "https://api-m.paypal.com"), ("PayPal:ClientId", "id"), ("PayPal:Secret", "secret"));

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateClient());

        Assert.Contains("sandbox", exception.Message, StringComparison.Ordinal);
    }

    // --- Atrapa ---

    [Fact]
    public async Task Fake_FullFlow_IsIdempotent()
    {
        var fake = new FakePayPalClient();
        var paymentId = Guid.NewGuid();
        var teamId = Guid.NewGuid();
        var request = new PayPalOrderRequest(paymentId, teamId, 5000, "PLN", "Wpisowe");

        var order = await fake.CreateOrderAsync(request);
        var sameOrder = await fake.CreateOrderAsync(request);
        var capture = await fake.CaptureOrderAsync(order.OrderId, paymentId);
        var sameCapture = await fake.CaptureOrderAsync(order.OrderId, paymentId);
        var refund = await fake.RefundCaptureAsync(capture.CaptureId!, 5000, "PLN", paymentId);
        var sameRefund = await fake.RefundCaptureAsync(capture.CaptureId!, 5000, "PLN", paymentId);

        Assert.Equal(order.OrderId, sameOrder.OrderId);
        Assert.StartsWith("FAKE-ORDER-", order.OrderId, StringComparison.Ordinal);
        Assert.True(capture.IsCompleted);
        Assert.Equal((5000, "PLN", (Guid?)teamId), (capture.Amount, capture.Currency, capture.TeamId));
        Assert.Equal(capture, sameCapture);
        Assert.Equal("COMPLETED", refund.Status);
        Assert.Equal(refund.RefundId, sameRefund.RefundId);
    }

    [Fact]
    public async Task Fake_UnknownOrderOrCapture_Throws()
    {
        var fake = new FakePayPalClient();

        await Assert.ThrowsAsync<PaymentProviderException>(() => fake.CaptureOrderAsync("NIE-MA", Guid.NewGuid()));
        await Assert.ThrowsAsync<PaymentProviderException>(() => fake.RefundCaptureAsync("NIE-MA", 100, "PLN", Guid.NewGuid()));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            fake.CreateOrderAsync(new PayPalOrderRequest(Guid.NewGuid(), Guid.NewGuid(), 0, "PLN", "x")));
    }

    // --- Cache tokenu ---

    [Fact]
    public async Task TokenCache_RefreshesOnlyAfterExpiry()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        using var cache = new PayPalAccessTokenCache(clock);
        var fetches = 0;
        Task<(string, int)> Fetch(CancellationToken _) => Task.FromResult(($"token-{++fetches}", 600));

        var first = await cache.GetAsync(Fetch, default);
        clock.Advance(TimeSpan.FromMinutes(8));
        var stillCached = await cache.GetAsync(Fetch, default);
        clock.Advance(TimeSpan.FromMinutes(2)); // 10 minut: minął czas ważności z zapasem minuty
        var refreshed = await cache.GetAsync(Fetch, default);
        cache.Invalidate();
        var afterInvalidate = await cache.GetAsync(Fetch, default);

        Assert.Equal(("token-1", "token-1", "token-2", "token-3"), (first, stillCached, refreshed, afterInvalidate));
    }

    // --- Błąd operatora → 502 ---

    [Fact]
    public void PaymentProviderException_MapsTo502()
    {
        Assert.Equal((502, ProblemTitles.PaymentProvider), DomainExceptionHandler.Map(new PaymentProviderException("x")));
    }

    // --- Pomocnicze ---

    private static ValidateOptionsResult Validate(PayPalOptions options) => new PayPalOptionsValidator().Validate(null, options);

    private sealed class PayPalFactory(params (string Key, string Value)[] settings) : CustomWebApplicationFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            foreach (var (key, value) in settings)
            {
                builder.UseSetting(key, value);
            }
        }
    }

    private sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
