using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TurniejePro.Api.Payments;
using TurniejePro.Domain.Exceptions;
using TurniejePro.Domain.Payments;

namespace TurniejePro.Tests;

/// <summary>
/// Prawdziwy klient PayPala (KAN-288) na nagranych odpowiedziach z dokumentacji PayPal Orders v2 / Payments v2:
/// sprawdza wysyłane żądania (adresy, nagłówki, JSON) i odczyt odpowiedzi. Bez internetu i bez pieniędzy.
/// </summary>
public class PayPalClientTests
{
    private static readonly Guid PaymentId = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private static readonly Guid TeamId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");

    private const string TokenJson = """{"scope":"https://uri.paypal.com/services/payments","access_token":"A21AAtest","token_type":"Bearer","app_id":"APP-80W284485P519543T","expires_in":32400,"nonce":"2026-11-28T12:00:00Z"}""";

    private const string CreatedOrderJson = """
        {"id":"5O190127TN364715T","status":"PAYER_ACTION_REQUIRED",
         "links":[{"href":"https://www.sandbox.paypal.com/checkoutnow?token=5O190127TN364715T","rel":"payer-action","method":"GET"}]}
        """;

    private const string CapturedOrderJson = """
        {"id":"5O190127TN364715T","status":"COMPLETED",
         "purchase_units":[{"reference_id":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
           "payments":{"captures":[{"id":"3C679366HH908993F","status":"COMPLETED",
             "amount":{"currency_code":"PLN","value":"50.00"},
             "custom_id":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee","invoice_id":"11111111-2222-3333-4444-555555555555"}]}}]}
        """;

    private const string AlreadyCapturedJson = """
        {"name":"UNPROCESSABLE_ENTITY","details":[{"issue":"ORDER_ALREADY_CAPTURED","description":"Order already captured."}],
         "message":"The requested action could not be performed."}
        """;

    private const string RefundJson = """{"id":"1JU08902781691411","status":"COMPLETED"}""";

    [Fact]
    public async Task CreateOrder_SendsServerSideAmountTeamAndIdempotencyKey()
    {
        var (client, handler) = Create(
            ("POST", "v1/oauth2/token", HttpStatusCode.OK, TokenJson),
            ("POST", "v2/checkout/orders", HttpStatusCode.Created, CreatedOrderJson));

        var order = await client.CreateOrderAsync(new PayPalOrderRequest(PaymentId, TeamId, 5000, "PLN", "Wpisowe: Orły"));

        Assert.Equal(new PayPalOrder("5O190127TN364715T", "PAYER_ACTION_REQUIRED"), order);

        var request = handler.Requests.Single(r => r.Path == "v2/checkout/orders");
        Assert.Equal("Bearer A21AAtest", request.Authorization);
        Assert.Equal(PaymentId.ToString(), request.Headers["PayPal-Request-Id"]);
        Assert.Equal("return=representation", request.Headers["Prefer"]);

        var body = JsonNode.Parse(request.Body!)!;
        Assert.Equal("CAPTURE", (string?)body["intent"]);
        var unit = body["purchase_units"]![0]!;
        Assert.Equal("50.00", (string?)unit["amount"]!["value"]);
        Assert.Equal("PLN", (string?)unit["amount"]!["currency_code"]);
        Assert.Equal(TeamId.ToString(), (string?)unit["custom_id"]);
        Assert.Equal(PaymentId.ToString(), (string?)unit["invoice_id"]);
        Assert.Equal("NO_SHIPPING", (string?)body["payment_source"]!["paypal"]!["experience_context"]!["shipping_preference"]);
    }

    [Fact]
    public async Task Token_IsRequestedWithBasicAuthOnce_AndReused()
    {
        var (client, handler) = Create(
            ("POST", "v1/oauth2/token", HttpStatusCode.OK, TokenJson),
            ("POST", "v2/checkout/orders", HttpStatusCode.Created, CreatedOrderJson));

        await client.CreateOrderAsync(new PayPalOrderRequest(PaymentId, TeamId, 5000, "PLN", "x"));
        await client.CreateOrderAsync(new PayPalOrderRequest(Guid.NewGuid(), TeamId, 5000, "PLN", "x"));

        var token = Assert.Single(handler.Requests, r => r.Path == "v1/oauth2/token");
        Assert.Equal("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("client-id:secret")), token.Authorization);
        Assert.Equal("grant_type=client_credentials", token.Body);
    }

    [Fact]
    public async Task CaptureOrder_ReadsResultFromPayPal()
    {
        var (client, handler) = Create(
            ("POST", "v1/oauth2/token", HttpStatusCode.OK, TokenJson),
            ("POST", "v2/checkout/orders/5O190127TN364715T/capture", HttpStatusCode.Created, CapturedOrderJson));

        var capture = await client.CaptureOrderAsync("5O190127TN364715T", PaymentId);

        Assert.True(capture.IsCompleted);
        Assert.Equal(new PayPalCapture("5O190127TN364715T", "COMPLETED", "3C679366HH908993F", 5000, "PLN", TeamId), capture);
        Assert.Equal(PaymentId.ToString(), handler.Requests.Last().Headers["PayPal-Request-Id"]);
    }

    [Fact]
    public async Task CaptureOrder_AlreadyCaptured_ReadsOrderInsteadOfFailing()
    {
        var (client, handler) = Create(
            ("POST", "v1/oauth2/token", HttpStatusCode.OK, TokenJson),
            ("POST", "v2/checkout/orders/5O190127TN364715T/capture", HttpStatusCode.UnprocessableEntity, AlreadyCapturedJson),
            ("GET", "v2/checkout/orders/5O190127TN364715T", HttpStatusCode.OK, CapturedOrderJson));

        var capture = await client.CaptureOrderAsync("5O190127TN364715T", PaymentId);

        Assert.True(capture.IsCompleted);
        Assert.Equal("3C679366HH908993F", capture.CaptureId);
        Assert.Contains(handler.Requests, r => r.Method == "GET");
    }

    [Fact]
    public async Task CaptureOrder_NotApproved_ThrowsWithUserMessageAndIssue()
    {
        var (client, _) = Create(
            ("POST", "v1/oauth2/token", HttpStatusCode.OK, TokenJson),
            ("POST", "v2/checkout/orders/X/capture", HttpStatusCode.UnprocessableEntity,
                """{"name":"UNPROCESSABLE_ENTITY","details":[{"issue":"ORDER_NOT_APPROVED"}]}"""));

        var exception = await Assert.ThrowsAsync<PaymentProviderException>(() => client.CaptureOrderAsync("X", PaymentId));

        Assert.Equal("ORDER_NOT_APPROVED", exception.ProviderIssue);
        Assert.Equal("Płatność nie została zatwierdzona w okienku PayPal.", exception.Message);
    }

    [Fact]
    public async Task Refund_SendsAmountAndReturnsRefund()
    {
        var (client, handler) = Create(
            ("POST", "v1/oauth2/token", HttpStatusCode.OK, TokenJson),
            ("POST", "v2/payments/captures/3C679366HH908993F/refund", HttpStatusCode.Created, RefundJson));

        var refund = await client.RefundCaptureAsync("3C679366HH908993F", 5000, "PLN", PaymentId);

        Assert.Equal(new PayPalRefund("1JU08902781691411", "COMPLETED"), refund);
        var body = JsonNode.Parse(handler.Requests.Last().Body!)!;
        Assert.Equal("50.00", (string?)body["amount"]!["value"]);
        Assert.Equal(PaymentId.ToString(), (string?)body["invoice_id"]);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, """{"name":"INTERNAL_SERVER_ERROR"}""")]
    [InlineData(HttpStatusCode.BadRequest, "nie-json")]
    public async Task PayPalError_BecomesPaymentProviderException(HttpStatusCode status, string body)
    {
        var (client, _) = Create(
            ("POST", "v1/oauth2/token", HttpStatusCode.OK, TokenJson),
            ("POST", "v2/checkout/orders", status, body));

        var exception = await Assert.ThrowsAsync<PaymentProviderException>(() =>
            client.CreateOrderAsync(new PayPalOrderRequest(PaymentId, TeamId, 5000, "PLN", "x")));

        Assert.StartsWith("PayPal odrzucił operację: utworzenie zamówienia", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WrongCredentials_GiveClearMessage()
    {
        var (client, _) = Create(("POST", "v1/oauth2/token", HttpStatusCode.Unauthorized, """{"error":"invalid_client"}"""));

        var exception = await Assert.ThrowsAsync<PaymentProviderException>(() => client.CaptureOrderAsync("X", PaymentId));

        Assert.Contains("PayPal:ClientId", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NetworkError_BecomesPaymentProviderException()
    {
        var handler = new StubHandler([]) { ThrowNetworkError = true };
        var client = CreateClient(handler);

        var exception = await Assert.ThrowsAsync<PaymentProviderException>(() => client.CaptureOrderAsync("X", PaymentId));

        Assert.Contains("połączyć z PayPalem", exception.Message, StringComparison.Ordinal);
        Assert.IsType<HttpRequestException>(exception.InnerException);
    }

    [Fact]
    public async Task UnauthorizedResponse_InvalidatesCachedToken()
    {
        var (client, handler) = Create(
            ("POST", "v1/oauth2/token", HttpStatusCode.OK, TokenJson),
            ("POST", "v2/checkout/orders/X/capture", HttpStatusCode.Unauthorized, """{"name":"AUTHENTICATION_FAILURE"}"""));

        await Assert.ThrowsAsync<PaymentProviderException>(() => client.CaptureOrderAsync("X", PaymentId));
        await Assert.ThrowsAsync<PaymentProviderException>(() => client.CaptureOrderAsync("X", PaymentId));

        Assert.Equal(2, handler.Requests.Count(r => r.Path == "v1/oauth2/token"));
    }

    [Fact]
    public async Task InvalidArguments_Throw()
    {
        var (client, _) = Create();

        await Assert.ThrowsAsync<ArgumentNullException>(() => client.CreateOrderAsync(null!));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.CreateOrderAsync(new PayPalOrderRequest(PaymentId, TeamId, 0, "PLN", "x")));
        await Assert.ThrowsAsync<ArgumentException>(() => client.CaptureOrderAsync(" ", PaymentId));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.RefundCaptureAsync("C", -1, "PLN", PaymentId));
    }

    // --- Odpowiedzi PayPala o nieoczekiwanym kształcie: zawsze PaymentProviderException (502), nigdy zwykły wyjątek (500) ---

    private static readonly string[] NonObjectJson = ["[]", """[{"id":"5O190127TN364715T","status":"COMPLETED"}]""", "\"tekst\"", "42", "true"];

    public static TheoryData<string, string> OperationsAndNonObjectBodies
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var operation in new[] { "create", "capture", "refund" })
            {
                foreach (var body in NonObjectJson)
                {
                    data.Add(operation, body);
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(OperationsAndNonObjectBodies))]
    public async Task SuccessfulResponseThatIsNotAJsonObject_BecomesPaymentProviderException(string operation, string body)
    {
        var (client, _) = Create(("POST", "v1/oauth2/token", HttpStatusCode.OK, TokenJson), (Operation(operation).Method, Operation(operation).Path, HttpStatusCode.OK, body));

        var exception = await Assert.ThrowsAsync<PaymentProviderException>(() => Run(client, operation));

        Assert.Equal($"Nie udało się odczytać odpowiedzi PayPala ({Operation(operation).Name}).", exception.Message);
    }

    [Theory]
    [MemberData(nameof(OperationsAndNonObjectBodies))]
    public async Task ErrorResponseThatIsNotAJsonObject_StillBecomesPaymentProviderException(string operation, string body)
    {
        var (client, _) = Create(("POST", "v1/oauth2/token", HttpStatusCode.OK, TokenJson), (Operation(operation).Method, Operation(operation).Path, HttpStatusCode.InternalServerError, body));

        var exception = await Assert.ThrowsAsync<PaymentProviderException>(() => Run(client, operation));

        Assert.Equal($"PayPal odrzucił operację: {Operation(operation).Name} (HTTP 500).", exception.Message);
        Assert.Null(exception.ProviderIssue);
    }

    [Theory]
    [InlineData("""{"details":{"issue":"INSTRUMENT_DECLINED"}}""")]
    [InlineData("""{"details":"INSTRUMENT_DECLINED"}""")]
    [InlineData("""{"details":[5]}""")]
    [InlineData("""{"details":[{"issue":5}]}""")]
    [InlineData("""{"details":[{"issue":{"code":"INSTRUMENT_DECLINED"}}]}""")]
    [InlineData("""{"name":7}""")]
    [InlineData("""{"name":["RESOURCE_NOT_FOUND"]}""")]
    public async Task ErrorResponseWithFieldsOfWrongType_GivesNoProviderIssue(string body)
    {
        var (client, _) = Create(
            ("POST", "v1/oauth2/token", HttpStatusCode.OK, TokenJson),
            ("POST", "v2/checkout/orders", HttpStatusCode.BadRequest, body));

        var exception = await Assert.ThrowsAsync<PaymentProviderException>(() =>
            client.CreateOrderAsync(new PayPalOrderRequest(PaymentId, TeamId, 5000, "PLN", "x")));

        Assert.Equal("PayPal odrzucił operację: utworzenie zamówienia (HTTP 400).", exception.Message);
        Assert.Null(exception.ProviderIssue);
    }

    [Fact]
    public async Task OrderReadAfterAlreadyCaptured_ThatIsNotAJsonObject_BecomesPaymentProviderException()
    {
        var (client, _) = Create(
            ("POST", "v1/oauth2/token", HttpStatusCode.OK, TokenJson),
            ("POST", "v2/checkout/orders/X/capture", HttpStatusCode.UnprocessableEntity, AlreadyCapturedJson),
            ("GET", "v2/checkout/orders/X", HttpStatusCode.OK, "[]"));

        var exception = await Assert.ThrowsAsync<PaymentProviderException>(() => client.CaptureOrderAsync("X", PaymentId));

        Assert.Equal("Nie udało się odczytać odpowiedzi PayPala (odczyt zamówienia).", exception.Message);
    }

    [Theory]
    [InlineData("[]", "Nie udało się odczytać odpowiedzi PayPala (potwierdzenie płatności).")]
    [InlineData("\"tekst\"", "Nie udało się odczytać odpowiedzi PayPala (potwierdzenie płatności).")]
    [InlineData("""{"access_token":5}""", "W odpowiedzi PayPala brakuje pola „access_token”.")]
    [InlineData("""{"access_token":{"value":"A21AAtest"}}""", "W odpowiedzi PayPala brakuje pola „access_token”.")]
    public async Task TokenResponseThatIsNotUsable_BecomesPaymentProviderException(string tokenBody, string expectedMessage)
    {
        var (client, _) = Create(("POST", "v1/oauth2/token", HttpStatusCode.OK, tokenBody));

        var exception = await Assert.ThrowsAsync<PaymentProviderException>(() => client.CaptureOrderAsync("X", PaymentId));

        Assert.Equal(expectedMessage, exception.Message);
    }

    [Theory]
    [InlineData("""{"access_token":"A21AAtest","expires_in":"32400"}""")]
    [InlineData("""{"access_token":"A21AAtest","expires_in":null}""")]
    public async Task TokenWithUnusableExpiry_IsUsedButNotCached(string tokenBody)
    {
        var (client, handler) = Create(
            ("POST", "v1/oauth2/token", HttpStatusCode.OK, tokenBody),
            ("POST", "v2/checkout/orders", HttpStatusCode.Created, CreatedOrderJson));

        await client.CreateOrderAsync(new PayPalOrderRequest(PaymentId, TeamId, 5000, "PLN", "x"));
        await client.CreateOrderAsync(new PayPalOrderRequest(Guid.NewGuid(), TeamId, 5000, "PLN", "x"));

        Assert.Equal(2, handler.Requests.Count(r => r.Path == "v1/oauth2/token"));
    }

    [Theory]
    [InlineData("""{"id":5,"status":"CREATED"}""", "create", "id")]
    [InlineData("""{"id":"5O190127TN364715T","status":{"code":"CREATED"}}""", "create", "status")]
    [InlineData("""{"id":["x"],"status":"COMPLETED"}""", "capture", "id")]
    [InlineData("""{"id":"1JU08902781691411","status":true}""", "refund", "status")]
    public async Task RequiredFieldOfWrongType_IsReportedAsMissing(string body, string operation, string field)
    {
        var (client, _) = Create(("POST", "v1/oauth2/token", HttpStatusCode.OK, TokenJson), (Operation(operation).Method, Operation(operation).Path, HttpStatusCode.OK, body));

        var exception = await Assert.ThrowsAsync<PaymentProviderException>(() => Run(client, operation));

        Assert.Equal($"W odpowiedzi PayPala brakuje pola „{field}”.", exception.Message);
    }

    [Theory]
    [InlineData("""{"id":"X","status":"COMPLETED","purchase_units":{}}""")]
    [InlineData("""{"id":"X","status":"COMPLETED","purchase_units":[5]}""")]
    [InlineData("""{"id":"X","status":"COMPLETED","purchase_units":["x"]}""")]
    [InlineData("""{"id":"X","status":"COMPLETED","purchase_units":[{"payments":[]}]}""")]
    [InlineData("""{"id":"X","status":"COMPLETED","purchase_units":[{"payments":{"captures":{"id":"C"}}}]}""")]
    [InlineData("""{"id":"X","status":"COMPLETED","purchase_units":[{"payments":{"captures":[5]}}]}""")]
    [InlineData("""{"id":"X","status":"COMPLETED","purchase_units":[{"payments":{"captures":[{"id":"C","status":"COMPLETED","amount":"50.00"}]}}]}""")]
    [InlineData("""{"id":"X","status":"COMPLETED","purchase_units":[{"payments":{"captures":[{"id":"C","status":"COMPLETED","amount":{"currency_code":"PLN"}}]}}]}""")]
    [InlineData("""{"id":"X","status":"COMPLETED","purchase_units":[{"payments":{"captures":[{"id":"C","status":"COMPLETED","amount":{"currency_code":"PLN","value":50}}]}}]}""")]
    [InlineData("""{"id":"X","status":"COMPLETED","purchase_units":[{"payments":{"captures":[{"id":"C","status":"COMPLETED","amount":{"currency_code":"PLN","value":"pięćdziesiąt"}}]}}]}""")]
    [InlineData("""{"id":"X","status":"COMPLETED","purchase_units":[{"payments":{"captures":[{"id":"C","status":"COMPLETED","amount":{"currency_code":"PLN","value":"99999999999.00"}}]}}]}""")]
    [InlineData("""{"id":"X","status":"COMPLETED","purchase_units":[{"payments":{"captures":[{"id":"C","status":"COMPLETED","amount":{"currency_code":"PLN","value":"50.00"},"custom_id":{"team":"x"}}]}}]}""")]
    public async Task CaptureResponseWithWrongShape_BecomesPaymentProviderException(string body)
    {
        var (client, _) = Create(
            ("POST", "v1/oauth2/token", HttpStatusCode.OK, TokenJson),
            ("POST", "v2/checkout/orders/X/capture", HttpStatusCode.OK, body));

        var exception = await Assert.ThrowsAsync<PaymentProviderException>(() => client.CaptureOrderAsync("X", PaymentId));

        Assert.Equal("Nie udało się odczytać odpowiedzi PayPala (potwierdzenie płatności).", exception.Message);
    }

    [Theory]
    [InlineData("""{"id":"X","status":"APPROVED"}""")]
    [InlineData("""{"id":"X","status":"APPROVED","purchase_units":[]}""")]
    [InlineData("""{"id":"X","status":"APPROVED","purchase_units":[{}]}""")]
    [InlineData("""{"id":"X","status":"APPROVED","purchase_units":[{"payments":{}}]}""")]
    [InlineData("""{"id":"X","status":"APPROVED","purchase_units":[{"payments":{"captures":[]}}]}""")]
    public async Task CaptureResponseWithoutCapture_IsReportedWithOrderStatus(string body)
    {
        var (client, _) = Create(
            ("POST", "v1/oauth2/token", HttpStatusCode.OK, TokenJson),
            ("POST", "v2/checkout/orders/X/capture", HttpStatusCode.OK, body));

        var capture = await client.CaptureOrderAsync("X", PaymentId);

        Assert.Equal(new PayPalCapture("X", "APPROVED", null, 0, string.Empty, null), capture);
    }

    // --- Kwoty ---

    [Theory]
    [InlineData(5000, "50.00")]
    [InlineData(1, "0.01")]
    [InlineData(123456, "1234.56")]
    [InlineData(0, "0.00")]
    public void Money_FormatsAndParsesBothWays(int grosze, string text)
    {
        Assert.Equal(text, PayPalMoney.Format(grosze));
        Assert.Equal(grosze, PayPalMoney.Parse(text));
    }

    [Fact]
    public void Money_InvalidValues_Throw()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PayPalMoney.Format(-1));
        Assert.Throws<FormatException>(() => PayPalMoney.Parse("50,00 zł"));
        Assert.Throws<FormatException>(() => PayPalMoney.Parse(null));
    }

    // --- Pomocnicze ---

    private static (string Method, string Path, string Name) Operation(string operation) => operation switch
    {
        "create" => ("POST", "v2/checkout/orders", "utworzenie zamówienia"),
        "capture" => ("POST", "v2/checkout/orders/X/capture", "potwierdzenie płatności"),
        "refund" => ("POST", "v2/payments/captures/C/refund", "zwrot płatności"),
        _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, null)
    };

    private static Task Run(PayPalClient client, string operation) => operation switch
    {
        "create" => client.CreateOrderAsync(new PayPalOrderRequest(PaymentId, TeamId, 5000, "PLN", "x")),
        "capture" => client.CaptureOrderAsync("X", PaymentId),
        "refund" => client.RefundCaptureAsync("C", 5000, "PLN", PaymentId),
        _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, null)
    };

    private static (PayPalClient Client, StubHandler Handler) Create(params (string Method, string Path, HttpStatusCode Status, string Body)[] responses)
    {
        var handler = new StubHandler(responses);
        return (CreateClient(handler), handler);
    }

    private static PayPalClient CreateClient(StubHandler handler)
    {
        var options = Options.Create(new PayPalOptions { Mode = PayPalMode.Sandbox, ClientId = "client-id", Secret = "secret" });
        return new PayPalClient(new HttpClient(handler), options, new PayPalAccessTokenCache(TimeProvider.System), NullLogger<PayPalClient>.Instance);
    }

    private sealed record RecordedRequest(string Method, string Path, string? Authorization, Dictionary<string, string> Headers, string? Body);

    private sealed class StubHandler((string Method, string Path, HttpStatusCode Status, string Body)[] responses) : HttpMessageHandler
    {
        public List<RecordedRequest> Requests { get; } = [];

        public bool ThrowNetworkError { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (ThrowNetworkError)
            {
                throw new HttpRequestException("Brak połączenia (test).");
            }

            var path = request.RequestUri!.AbsolutePath.TrimStart('/');
            Requests.Add(new RecordedRequest(
                request.Method.Method,
                path,
                request.Headers.Authorization?.ToString(),
                request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value)),
                request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken)));

            var match = responses.FirstOrDefault(r => r.Method == request.Method.Method && r.Path == path);
            if (match == default)
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("""{"name":"RESOURCE_NOT_FOUND"}""") };
            }

            return new HttpResponseMessage(match.Status)
            {
                Content = new StringContent(match.Body, Encoding.UTF8, new MediaTypeHeaderValue("application/json"))
            };
        }
    }
}
