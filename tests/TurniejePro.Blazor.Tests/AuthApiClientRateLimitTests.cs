using System.Net;
using System.Net.Http.Json;
using TurniejePro.Blazor.Services;
using TurniejePro.Contracts.Auth;

namespace TurniejePro.Blazor.Tests;

// KAN-350: Blazor przekazuje API adres przeglądarki i pokazuje komunikat o limicie prób.
public class AuthApiClientRateLimitTests
{
    [Fact]
    public async Task LoginAndRegister_SendBrowserAddress_InForwardedFor()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        var client = CreateClient(handler, "198.51.100.7");

        await client.LoginAsync(new LoginRequest("a@test.pl", "Haslo1234A"));
        await client.RegisterAsync(new RegisterRequest("a@test.pl", "Haslo1234A"));

        Assert.All(handler.ForwardedFor, value => Assert.Equal("198.51.100.7", value));
        Assert.Equal(2, handler.ForwardedFor.Count);
    }

    [Fact]
    public async Task UnknownBrowserAddress_SendsNoHeader()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        var client = CreateClient(handler, address: null);

        await client.LoginAsync(new LoginRequest("a@test.pl", "Haslo1234A"));

        Assert.Equal([null], handler.ForwardedFor);
    }

    [Fact]
    public async Task TooManyRequests_ShowsDetailFromApi()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.TooManyRequests)
        {
            Content = JsonContent.Create(new { title = "Zbyt wiele prób", detail = "Zbyt wiele prób. Spróbuj ponownie za 42 s.", status = 429 })
        });
        var client = CreateClient(handler, "198.51.100.7");

        var outcome = await client.LoginAsync(new LoginRequest("a@test.pl", "Haslo1234A"));

        Assert.Null(outcome.Response);
        Assert.False(outcome.Rejected);
        Assert.Equal("Zbyt wiele prób. Spróbuj ponownie za 42 s.", outcome.ErrorMessage);
    }

    [Fact]
    public async Task TooManyRequests_WithoutBody_ShowsGenericMessage()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.TooManyRequests));
        var client = CreateClient(handler, "198.51.100.7");

        var outcome = await client.RegisterAsync(new RegisterRequest("a@test.pl", "Haslo1234A"));

        Assert.Equal("Błąd serwera (429).", outcome.ErrorMessage);
    }

    private static AuthApiClient CreateClient(HttpMessageHandler handler, string? address) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") }, new ClientAddress { Value = address });

    private sealed class RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string?> ForwardedFor { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            ForwardedFor.Add(request.Headers.TryGetValues(AuthApiClient.ForwardedForHeader, out var values) ? values.Single() : null);
            return Task.FromResult(respond(request));
        }
    }
}
