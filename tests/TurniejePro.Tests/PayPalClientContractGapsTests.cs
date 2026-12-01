using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TurniejePro.Api.Payments;
using TurniejePro.Domain.Exceptions;
using TurniejePro.Domain.Payments;

namespace TurniejePro.Tests;

/// <summary>
/// Prawdziwy <c>PayPalClient</c> na atrapie HTTP (KAN-309): to, czego nie sprawdzają <c>PayPalClientTests</c>.
/// Czas oczekiwania i anulowanie, odpowiedzi, które nie są JSON-em albo nie mają wymaganych pól, komunikaty dla
/// użytkownika dla poszczególnych odmów PayPala, zabezpieczenie identyfikatorów w adresie, odczyt już pobranego
/// zamówienia, różne kształty odpowiedzi z pobrania i pobieranie tokenu przy równoległych żądaniach.
/// </summary>
public class PayPalClientContractGapsTests
{
    private static readonly Guid PaymentId = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private static readonly Guid TeamId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");

    private const string TokenJson = """{"access_token":"A21AAtest","token_type":"Bearer","expires_in":32400}""";

    private const string CreatedOrderJson = """{"id":"5O190127TN364715T","status":"PAYER_ACTION_REQUIRED"}""";

    private const string CapturedOrderJson = """
        {"id":"5O190127TN364715T","status":"COMPLETED",
         "purchase_units":[{"payments":{"captures":[{"id":"3C679366HH908993F","status":"COMPLETED",
           "amount":{"currency_code":"PLN","value":"50.00"},"custom_id":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"}]}}]}
        """;

    // --- Czas oczekiwania i anulowanie ---

    [Fact]
    public async Task Timeout_BecomesPaymentProviderException_WithTimeoutMessage()
    {
        var client = CreateClient(new ScriptedHandler(NeverAnswers), timeout: TimeSpan.FromMilliseconds(100));

        var exception = await Assert.ThrowsAsync<PaymentProviderException>(() => client.CreateOrderAsync(Order()));

        Assert.Equal("PayPal nie odpowiedział na czas. Spróbuj ponownie za chwilę.", exception.Message);
        Assert.IsType<TaskCanceledException>(exception.InnerException);
    }

    [Fact]
    public async Task CancellationByCaller_IsNotWrappedInPaymentProviderException()
    {
        using var cancellation = new CancellationTokenSource();
        var started = new TaskCompletionSource();
        var client = CreateClient(new ScriptedHandler((_, _, token) =>
        {
            started.TrySetResult();
            return NeverAnswers(null!, null, token);
        }));

        var call = client.CaptureOrderAsync("ORDER", PaymentId, cancellation.Token);
        await started.Task;
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
    }

    // --- Odpowiedzi bez sensu ---

    [Theory]
    [InlineData("to nie jest json {", "Nie udało się odczytać odpowiedzi PayPala (utworzenie zamówienia).")]
    [InlineData("null", "PayPal zwrócił pustą odpowiedź (utworzenie zamówienia).")]
    public async Task SuccessfulResponseThatIsNotUsable_BecomesPaymentProviderException(string body, string expectedMessage)
    {
        var client = CreateClient(new ScriptedHandler((_, _, _) => Reply(HttpStatusCode.Created, body)));

        var exception = await Assert.ThrowsAsync<PaymentProviderException>(() => client.CreateOrderAsync(Order()));

        Assert.Equal(expectedMessage, exception.Message);
    }

    public static TheoryData<string, string, string> ResponsesWithMissingFields => new()
    {
        { "create", """{"status":"CREATED"}""", "id" },
        { "create", """{"id":"5O190127TN364715T"}""", "status" },
        { "capture", """{"status":"COMPLETED"}""", "id" },
        { "refund", """{"id":"1JU08902781691411"}""", "status" },
        { "refund", """{"status":"COMPLETED"}""", "id" }
    };

    [Theory]
    [MemberData(nameof(ResponsesWithMissingFields))]
    public async Task ResponseWithoutRequiredField_BecomesPaymentProviderException(string operation, string body, string missingField)
    {
        var client = CreateClient(new ScriptedHandler((_, _, _) => Reply(HttpStatusCode.Created, body)));

        var exception = await Assert.ThrowsAsync<PaymentProviderException>(() => Run(client, operation));

        Assert.Equal($"W odpowiedzi PayPala brakuje pola „{missingField}”.", exception.Message);
    }

    [Fact]
    public async Task TokenResponseWithoutAccessToken_BecomesPaymentProviderException()
    {
        var client = CreateClient(new ScriptedHandler((_, _, _) => Reply(HttpStatusCode.Created, CreatedOrderJson)) { TokenBody = """{"token_type":"Bearer"}""" });

        var exception = await Assert.ThrowsAsync<PaymentProviderException>(() => client.CreateOrderAsync(Order()));

        Assert.Equal("W odpowiedzi PayPala brakuje pola „access_token”.", exception.Message);
    }

    // --- Komunikaty dla użytkownika ---

    public static TheoryData<string, HttpStatusCode, string, string, string?> RefusalMessages => new()
    {
        { "create", HttpStatusCode.UnprocessableEntity, """{"details":[{"issue":"INSTRUMENT_DECLINED"}]}""", "PayPal odrzucił wybraną metodę płatności. Wybierz inną i spróbuj ponownie.", "INSTRUMENT_DECLINED" },
        { "capture", HttpStatusCode.NotFound, """{"name":"RESOURCE_NOT_FOUND"}""", "PayPal nie zna tego zamówienia.", "RESOURCE_NOT_FOUND" },
        { "capture", HttpStatusCode.NotFound, """{"name":"X","details":[{"issue":"INVALID_RESOURCE_ID"}]}""", "PayPal nie zna tego zamówienia.", "INVALID_RESOURCE_ID" },
        { "refund", HttpStatusCode.UnprocessableEntity, """{"details":[{"issue":"CAPTURE_FULLY_REFUNDED"}]}""", "Ta płatność została już zwrócona.", "CAPTURE_FULLY_REFUNDED" },
        { "create", HttpStatusCode.BadRequest, """{"details":[{"issue":"SOMETHING_ELSE"}]}""", "PayPal odrzucił operację: utworzenie zamówienia (HTTP 400, SOMETHING_ELSE).", "SOMETHING_ELSE" },
        { "capture", HttpStatusCode.ServiceUnavailable, "<html>Service Unavailable</html>", "PayPal odrzucił operację: potwierdzenie płatności (HTTP 503).", null },
        { "refund", HttpStatusCode.InternalServerError, "{}", "PayPal odrzucił operację: zwrot płatności (HTTP 500).", null }
    };

    [Theory]
    [MemberData(nameof(RefusalMessages))]
    public async Task Refusal_GetsUserMessageAndIssue_WithoutTechnicalBody(string operation, HttpStatusCode status, string body, string expectedMessage, string? expectedIssue)
    {
        var client = CreateClient(new ScriptedHandler((_, _, _) => Reply(status, body)));

        var exception = await Assert.ThrowsAsync<PaymentProviderException>(() => Run(client, operation));

        Assert.Equal(expectedMessage, exception.Message);
        Assert.Equal(expectedIssue, exception.ProviderIssue);
    }

    // --- Adresy i nagłówki ---

    [Fact]
    public async Task OrderAndCaptureIds_AreEscapedInTheUrl()
    {
        var handler = new ScriptedHandler((_, _, _) => Reply(HttpStatusCode.NotFound, "{}"));
        var client = CreateClient(handler);

        await Assert.ThrowsAsync<PaymentProviderException>(() => client.CaptureOrderAsync("A/B ?x=1#y", PaymentId));
        await Assert.ThrowsAsync<PaymentProviderException>(() => client.RefundCaptureAsync("C/../D", 100, "PLN", PaymentId));

        Assert.Contains(handler.Seen, r => r.AbsoluteUri.EndsWith("v2/checkout/orders/A%2FB%20%3Fx%3D1%23y/capture", StringComparison.Ordinal));
        Assert.Contains(handler.Seen, r => r.AbsoluteUri.EndsWith("v2/payments/captures/C%2F..%2FD/refund", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AlreadyCaptured_ReadsTheOrderWithGet_WithTokenAndWithoutIdempotencyKey()
    {
        var handler = new ScriptedHandler((request, _, _) => request.Method == HttpMethod.Get
            ? Reply(HttpStatusCode.OK, CapturedOrderJson)
            : Reply(HttpStatusCode.UnprocessableEntity, """{"details":[{"issue":"ORDER_ALREADY_CAPTURED"}]}"""));
        var client = CreateClient(handler);

        var capture = await client.CaptureOrderAsync("5O190127TN364715T", PaymentId);

        Assert.Equal(new PayPalCapture("5O190127TN364715T", "COMPLETED", "3C679366HH908993F", 5000, "PLN", TeamId), capture);
        var read = Assert.Single(handler.Seen, r => r.Method == "GET");
        Assert.Equal("v2/checkout/orders/5O190127TN364715T", read.Path);
        Assert.Equal("Bearer A21AAtest", read.Authorization);
        Assert.False(read.Headers.ContainsKey("PayPal-Request-Id"));
    }

    [Fact]
    public async Task AlreadyCaptured_WhenReadingTheOrderFails_ThrowsClearError()
    {
        var client = CreateClient(new ScriptedHandler((request, _, _) => request.Method == HttpMethod.Get
            ? Reply(HttpStatusCode.InternalServerError, "{}")
            : Reply(HttpStatusCode.UnprocessableEntity, """{"details":[{"issue":"ORDER_ALREADY_CAPTURED"}]}""")));

        var exception = await Assert.ThrowsAsync<PaymentProviderException>(() => client.CaptureOrderAsync("X", PaymentId));

        Assert.Equal("PayPal odrzucił operację: odczyt zamówienia (HTTP 500).", exception.Message);
    }

    // --- Kształty odpowiedzi z pobrania ---

    public static TheoryData<string, PayPalCapture> CaptureResponses => new()
    {
        // Zamówienie bez pobrania (np. tylko zatwierdzone): nic nie pobrano, więc nie ma kwoty ani numeru pobrania
        { """{"id":"ORDER","status":"APPROVED"}""", new PayPalCapture("ORDER", "APPROVED", null, 0, string.Empty, null) },

        // custom_id tylko na poziomie jednostki zakupu
        {
            """{"id":"ORDER","status":"COMPLETED","purchase_units":[{"custom_id":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee","payments":{"captures":[{"id":"C1","status":"COMPLETED","amount":{"currency_code":"PLN","value":"12.50"}}]}}]}""",
            new PayPalCapture("ORDER", "COMPLETED", "C1", 1250, "PLN", TeamId)
        },

        // custom_id, który nie jest identyfikatorem drużyny, nie daje drużyny (serwer odrzuci takie pobranie)
        {
            """{"id":"ORDER","status":"COMPLETED","purchase_units":[{"payments":{"captures":[{"id":"C1","status":"COMPLETED","amount":{"currency_code":"PLN","value":"50.00"},"custom_id":"nie-guid"}]}}]}""",
            new PayPalCapture("ORDER", "COMPLETED", "C1", 5000, "PLN", null)
        },

        // Zamówienie ukończone, ale samo pobranie odrzucone: liczy się status pobrania
        {
            """{"id":"ORDER","status":"COMPLETED","purchase_units":[{"payments":{"captures":[{"id":"C1","status":"DECLINED","amount":{"currency_code":"PLN","value":"50.00"},"custom_id":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"}]}}]}""",
            new PayPalCapture("ORDER", "DECLINED", "C1", 5000, "PLN", TeamId)
        }
    };

    [Theory]
    [MemberData(nameof(CaptureResponses))]
    public async Task CaptureResponse_IsReadAsPayPalDescribesIt(string body, PayPalCapture expected)
    {
        var client = CreateClient(new ScriptedHandler((_, _, _) => Reply(HttpStatusCode.Created, body)));

        var capture = await client.CaptureOrderAsync("ORDER", PaymentId);

        Assert.Equal(expected, capture);
    }

    // --- Token przy równoległych żądaniach ---

    [Fact]
    public async Task ParallelRequests_WaitForOneTokenInsteadOfFetchingManyAtOnce()
    {
        var tokenGate = new TaskCompletionSource();
        var handler = new ScriptedHandler((_, _, _) => Reply(HttpStatusCode.Created, CreatedOrderJson)) { TokenGate = tokenGate.Task };
        var client = CreateClient(handler);

        var calls = Enumerable.Range(0, 5).Select(_ => client.CreateOrderAsync(Order())).ToList();
        await Task.Delay(300); // wszystkie pięć żądań doszło do pobierania tokenu, a PayPal jeszcze nie odpowiedział
        tokenGate.SetResult();
        await Task.WhenAll(calls);

        Assert.Equal(1, handler.Seen.Count(r => r.Path == "v1/oauth2/token"));
        Assert.Equal(5, handler.Seen.Count(r => r.Path == "v2/checkout/orders"));
    }

    // --- Pomocnicze ---

    private static PayPalOrderRequest Order() => new(PaymentId, TeamId, 5000, "PLN", "Wpisowe");

    private static Task Run(PayPalClient client, string operation) => operation switch
    {
        "create" => client.CreateOrderAsync(Order()),
        "capture" => client.CaptureOrderAsync("5O190127TN364715T", PaymentId),
        "refund" => client.RefundCaptureAsync("3C679366HH908993F", 5000, "PLN", PaymentId),
        _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, "Nieznana operacja.")
    };

    private static async Task<HttpResponseMessage> NeverAnswers(HttpRequestMessage request, string? body, CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.Infinite, cancellationToken);

        throw new InvalidOperationException("Atrapa PayPala nie powinna nigdy odpowiedzieć.");
    }

    private static Task<HttpResponseMessage> Reply(HttpStatusCode status, string body) =>
        Task.FromResult(new HttpResponseMessage(status)
        {
            Content = new StringContent(body, Encoding.UTF8, new MediaTypeHeaderValue("application/json"))
        });

    private static PayPalClient CreateClient(ScriptedHandler handler, TimeSpan? timeout = null)
    {
        var options = Options.Create(new PayPalOptions { Mode = PayPalMode.Sandbox, ClientId = "client-id", Secret = "secret" });
        var http = new HttpClient(handler) { Timeout = timeout ?? TimeSpan.FromSeconds(30) };

        return new PayPalClient(http, options, new PayPalAccessTokenCache(TimeProvider.System), NullLogger<PayPalClient>.Instance);
    }

    private sealed record SeenRequest(string Method, string AbsoluteUri, string Path, string? Authorization, Dictionary<string, string> Headers);

    /// <summary>
    /// Atrapa HTTP: token OAuth obsługuje sama (z możliwością wstrzymania odpowiedzi), resztę zleca testowi.
    /// Żądania zapisuje bezpiecznie dla wątków, bo część testów wysyła je równolegle.
    /// </summary>
    private sealed class ScriptedHandler(Func<HttpRequestMessage, string?, CancellationToken, Task<HttpResponseMessage>> api) : HttpMessageHandler
    {
        private readonly ConcurrentQueue<SeenRequest> _seen = new();

        public Task? TokenGate { get; init; }

        public string TokenBody { get; init; } = TokenJson;

        public IReadOnlyCollection<SeenRequest> Seen => [.. _seen];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            var uri = request.RequestUri!;
            var path = uri.AbsolutePath.Trim('/');
            _seen.Enqueue(new SeenRequest(
                request.Method.Method,
                uri.AbsoluteUri,
                path,
                request.Headers.Authorization?.ToString(),
                request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase)));

            if (path == "v1/oauth2/token")
            {
                if (TokenGate is not null)
                {
                    await TokenGate.WaitAsync(cancellationToken);
                }

                return await Reply(HttpStatusCode.OK, TokenBody);
            }

            return await api(request, body, cancellationToken);
        }
    }
}
