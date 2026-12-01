using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using TurniejePro.Api.Payments;

namespace TurniejePro.Tests;

/// <summary>
/// Atrapa serwera PayPala (api-m.sandbox.paypal.com) z pamięcią stanu, podstawiana pod prawdziwy
/// <see cref="PayPalClient"/> zamiast sieci (KAN-309). W odróżnieniu od <c>FakePayPalClient</c> zwraca odpowiedzi
/// w formacie PayPal Orders v2 / Payments v2, więc przez API przechodzi cała droga: kontroler, serwis płatności,
/// klient HTTP, serializacja żądań i odczyt odpowiedzi.
/// <para>
/// Zachowuje się jak PayPal tam, gdzie ma to znaczenie dla testów: sprawdza dane aplikacji przy pobieraniu tokenu
/// i token przy każdym żądaniu, powtórzone <c>PayPal-Request-Id</c> nie tworzy drugiego zamówienia ani zwrotu,
/// pobrać można tylko zamówienie zatwierdzone przez kupującego (<see cref="Approve"/>), a pobrane drugi raz zgłasza
/// <c>ORDER_ALREADY_CAPTURED</c>. Kwota, waluta i <c>custom_id</c> zwracane przy pobraniu pochodzą z żądania utworzenia
/// zamówienia, więc potwierdzenie płatności po stronie serwera jest sprawdzane na prawdziwych, a nie zapisanych na sztywno danych.
/// </para>
/// </summary>
public sealed class PayPalSandboxStub(string clientId, string secret)
{
    private readonly object _gate = new();
    private readonly Dictionary<string, StubOrder> _orders = [];
    private readonly Dictionary<string, string> _ordersByRequestId = [];
    private readonly Dictionary<string, StubCapture> _captures = [];
    private readonly Dictionary<string, string> _refundsByRequestId = [];
    private readonly List<StubRule> _rules = [];
    private readonly List<StubRequest> _requests = [];
    private int _sequence;

    /// <summary>Wszystkie żądania, które dotarły do atrapy (kopia; kolejność zgodna z kolejnością odbioru).</summary>
    public IReadOnlyList<StubRequest> Requests
    {
        get
        {
            lock (_gate)
            {
                return [.. _requests];
            }
        }
    }

    /// <summary>Ile pobrań (capture) PayPal naprawdę wykonał, a nie ile razy o nie poproszono.</summary>
    public int CaptureCount
    {
        get
        {
            lock (_gate)
            {
                return _orders.Values.Count(order => order.Capture is not null);
            }
        }
    }

    /// <summary>Ile zwrotów PayPal naprawdę wykonał.</summary>
    public int RefundCount
    {
        get
        {
            lock (_gate)
            {
                return _captures.Values.Count(capture => capture.RefundId is not null);
            }
        }
    }

    /// <summary>
    /// Nowy uchwyt HTTP dla klienta. Każde wywołanie daje nową instancję ze wspólnym stanem, bo fabryka klientów HTTP
    /// co jakiś czas wymienia (i zwalnia) uchwyty, a stan atrapy nie może zniknąć razem z nimi.
    /// </summary>
    public HttpMessageHandler CreateHandler() => new StubHandler(this);

    /// <summary>Czyści stan i zaprogramowane odpowiedzi; każdy test zaczyna od czystej atrapy.</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _orders.Clear();
            _ordersByRequestId.Clear();
            _captures.Clear();
            _refundsByRequestId.Clear();
            _rules.Clear();
            _requests.Clear();
        }
    }

    /// <summary>Kupujący zatwierdził zamówienie w okienku PayPal; dopiero wtedy można pobrać pieniądze.</summary>
    public void Approve(string orderId)
    {
        lock (_gate)
        {
            Order(orderId).Approved = true;
        }
    }

    /// <summary>
    /// Pieniądze zostały pobrane w PayPalu bez wiedzy naszego API (np. serwer padł po pobraniu, a przed zapisem w bazie).
    /// Zwraca identyfikator pobrania.
    /// </summary>
    public string CaptureBehindOurBack(string orderId)
    {
        lock (_gate)
        {
            var order = Order(orderId);
            order.Approved = true;

            return Capture(order).Id;
        }
    }

    /// <summary>Identyfikator pobrania zamówienia (null, gdy jeszcze nie pobrano).</summary>
    public string? CaptureIdOf(string orderId)
    {
        lock (_gate)
        {
            return Order(orderId).Capture?.Id;
        }
    }

    /// <summary>
    /// Sprawia, że przy pobraniu PayPal odpowie czymś innym niż zamówiono (inny status, kwota, waluta albo drużyna),
    /// czyli dokładnie tym, przed czym ma chronić potwierdzenie płatności po stronie serwera.
    /// </summary>
    public void Tamper(string orderId, string? status = null, string? amount = null, string? currency = null, string? customId = null)
    {
        lock (_gate)
        {
            var order = Order(orderId);
            order.TamperedStatus = status;
            order.TamperedAmount = amount;
            order.TamperedCurrency = currency;
            order.TamperedCustomId = customId;
        }
    }

    /// <summary>Najbliższe <paramref name="times"/> pasujące żądań dostanie podaną odpowiedź zamiast normalnej obsługi.</summary>
    public void RespondNext(string method, Func<string, bool> path, HttpStatusCode status, string body, int times = 1)
    {
        lock (_gate)
        {
            _rules.Add(new StubRule(method, path, status, body, null, times));
        }
    }

    /// <summary>Najbliższe <paramref name="times"/> pasujące żądań zakończy się błędem sieci (wyjątkiem klienta HTTP).</summary>
    public void FailNext(string method, Func<string, bool> path, Exception failure, int times = 1)
    {
        lock (_gate)
        {
            _rules.Add(new StubRule(method, path, HttpStatusCode.OK, string.Empty, failure, times));
        }
    }

    private HttpResponseMessage Handle(HttpRequestMessage request, string? body)
    {
        var uri = request.RequestUri!;
        var recorded = new StubRequest(
            request.Method.Method,
            uri.Scheme,
            uri.Host,
            uri.AbsolutePath.Trim('/'),
            request.Headers.Authorization?.ToString(),
            request.Headers.ToDictionary(header => header.Key, header => string.Join(",", header.Value), StringComparer.OrdinalIgnoreCase),
            body);

        lock (_gate)
        {
            _requests.Add(recorded);

            var rule = _rules.Find(candidate => candidate.Remaining > 0 && candidate.Method == recorded.Method && candidate.Path(recorded.Path));
            if (rule is not null)
            {
                rule.Remaining--;

                return rule.Failure is null ? Json(rule.Status, rule.Body) : throw rule.Failure;
            }

            return Route(recorded);
        }
    }

    private HttpResponseMessage Route(StubRequest request)
    {
        var path = request.Path.Split('/').Select(Uri.UnescapeDataString).ToArray();

        if (request.Method == "POST" && request.Path == "v1/oauth2/token")
        {
            return IssueToken(request);
        }

        var hasToken = request.Authorization?.StartsWith("Bearer STUB-TOKEN-", StringComparison.Ordinal) == true;
        if (!hasToken)
        {
            return Json(HttpStatusCode.Unauthorized, Error("AUTHENTICATION_FAILURE", "AUTHENTICATION_FAILURE"));
        }

        return (request.Method, path) switch
        {
            ("POST", ["v2", "checkout", "orders"]) => CreateOrder(request),
            ("POST", ["v2", "checkout", "orders", var orderId, "capture"]) => CaptureOrder(orderId),
            ("GET", ["v2", "checkout", "orders", var orderId]) => ReadOrder(orderId),
            ("POST", ["v2", "payments", "captures", var captureId, "refund"]) => RefundCapture(captureId, request),
            _ => Json(HttpStatusCode.NotFound, Error("RESOURCE_NOT_FOUND", "INVALID_RESOURCE_ID"))
        };
    }

    private HttpResponseMessage IssueToken(StubRequest request)
    {
        var expected = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{clientId}:{secret}"));
        if (request.Authorization != expected || request.Body != "grant_type=client_credentials")
        {
            return Json(HttpStatusCode.Unauthorized, new JsonObject { ["error"] = "invalid_client" }.ToJsonString());
        }

        var token = new JsonObject
        {
            ["scope"] = "https://uri.paypal.com/services/payments",
            ["access_token"] = $"STUB-TOKEN-{++_sequence}",
            ["token_type"] = "Bearer",
            ["expires_in"] = 32400
        };

        return Json(HttpStatusCode.OK, token.ToJsonString());
    }

    private HttpResponseMessage CreateOrder(StubRequest request)
    {
        request.Headers.TryGetValue("PayPal-Request-Id", out var requestId);
        if (requestId is not null && _ordersByRequestId.TryGetValue(requestId, out var existingId))
        {
            return Json(HttpStatusCode.OK, CreatedOrderJson(_orders[existingId]));
        }

        var unit = JsonNode.Parse(request.Body!)!["purchase_units"]![0]!;
        var order = new StubOrder(
            $"STUB-ORDER-{++_sequence}",
            (string)unit["amount"]!["value"]!,
            (string)unit["amount"]!["currency_code"]!,
            (string)unit["custom_id"]!,
            (string)unit["invoice_id"]!);
        _orders[order.Id] = order;

        if (requestId is not null)
        {
            _ordersByRequestId[requestId] = order.Id;
        }

        return Json(HttpStatusCode.Created, CreatedOrderJson(order));
    }

    private HttpResponseMessage CaptureOrder(string orderId)
    {
        if (!_orders.TryGetValue(orderId, out var order))
        {
            return Json(HttpStatusCode.NotFound, Error("RESOURCE_NOT_FOUND", "INVALID_RESOURCE_ID"));
        }

        if (order.Capture is not null)
        {
            return Json(HttpStatusCode.UnprocessableEntity, Error("UNPROCESSABLE_ENTITY", "ORDER_ALREADY_CAPTURED"));
        }

        if (!order.Approved)
        {
            return Json(HttpStatusCode.UnprocessableEntity, Error("UNPROCESSABLE_ENTITY", "ORDER_NOT_APPROVED"));
        }

        Capture(order);

        return Json(HttpStatusCode.Created, CapturedOrderJson(order));
    }

    private HttpResponseMessage ReadOrder(string orderId)
    {
        if (!_orders.TryGetValue(orderId, out var order))
        {
            return Json(HttpStatusCode.NotFound, Error("RESOURCE_NOT_FOUND", "INVALID_RESOURCE_ID"));
        }

        return Json(HttpStatusCode.OK, order.Capture is null ? CreatedOrderJson(order) : CapturedOrderJson(order));
    }

    private HttpResponseMessage RefundCapture(string captureId, StubRequest request)
    {
        if (!_captures.TryGetValue(captureId, out var capture))
        {
            return Json(HttpStatusCode.NotFound, Error("RESOURCE_NOT_FOUND", "INVALID_RESOURCE_ID"));
        }

        request.Headers.TryGetValue("PayPal-Request-Id", out var requestId);
        if (requestId is not null && _refundsByRequestId.TryGetValue(requestId, out var existingRefundId))
        {
            return Json(HttpStatusCode.OK, RefundJson(existingRefundId));
        }

        if (capture.RefundId is not null)
        {
            return Json(HttpStatusCode.UnprocessableEntity, Error("UNPROCESSABLE_ENTITY", "CAPTURE_FULLY_REFUNDED"));
        }

        capture.RefundId = $"STUB-REFUND-{++_sequence}";
        if (requestId is not null)
        {
            _refundsByRequestId[requestId] = capture.RefundId;
        }

        return Json(HttpStatusCode.Created, RefundJson(capture.RefundId));
    }

    private StubCapture Capture(StubOrder order)
    {
        var capture = order.Capture ?? new StubCapture($"STUB-CAPTURE-{++_sequence}");
        order.Capture = capture;
        _captures[capture.Id] = capture;

        return capture;
    }

    private StubOrder Order(string orderId) =>
        _orders.TryGetValue(orderId, out var order) ? order : throw new InvalidOperationException($"Atrapa PayPala nie zna zamówienia „{orderId}”.");

    private static string CreatedOrderJson(StubOrder order) => new JsonObject
    {
        ["id"] = order.Id,
        ["status"] = "PAYER_ACTION_REQUIRED",
        ["links"] = new JsonArray(new JsonObject
        {
            ["href"] = $"https://www.sandbox.paypal.com/checkoutnow?token={order.Id}",
            ["rel"] = "payer-action",
            ["method"] = "GET"
        })
    }.ToJsonString();

    private static string CapturedOrderJson(StubOrder order) => new JsonObject
    {
        ["id"] = order.Id,
        ["status"] = "COMPLETED",
        ["purchase_units"] = new JsonArray(new JsonObject
        {
            ["reference_id"] = order.CustomId,
            ["payments"] = new JsonObject
            {
                ["captures"] = new JsonArray(new JsonObject
                {
                    ["id"] = order.Capture!.Id,
                    ["status"] = order.TamperedStatus ?? "COMPLETED",
                    ["amount"] = new JsonObject
                    {
                        ["currency_code"] = order.TamperedCurrency ?? order.Currency,
                        ["value"] = order.TamperedAmount ?? order.Amount
                    },
                    ["custom_id"] = order.TamperedCustomId ?? order.CustomId,
                    ["invoice_id"] = order.InvoiceId
                })
            }
        })
    }.ToJsonString();

    private static string RefundJson(string refundId) => new JsonObject { ["id"] = refundId, ["status"] = "COMPLETED" }.ToJsonString();

    private static string Error(string name, string issue) => new JsonObject
    {
        ["name"] = name,
        ["message"] = "Atrapa PayPala: operacja odrzucona.",
        ["details"] = new JsonArray(new JsonObject { ["issue"] = issue })
    }.ToJsonString();

    private static HttpResponseMessage Json(HttpStatusCode status, string body) => new(status)
    {
        Content = new StringContent(body, Encoding.UTF8, new MediaTypeHeaderValue("application/json"))
    };

    private sealed class StubOrder(string id, string amount, string currency, string customId, string invoiceId)
    {
        public string Id { get; } = id;

        public string Amount { get; } = amount;

        public string Currency { get; } = currency;

        public string CustomId { get; } = customId;

        public string InvoiceId { get; } = invoiceId;

        public bool Approved { get; set; }

        public StubCapture? Capture { get; set; }

        public string? TamperedStatus { get; set; }

        public string? TamperedAmount { get; set; }

        public string? TamperedCurrency { get; set; }

        public string? TamperedCustomId { get; set; }
    }

    private sealed class StubCapture(string id)
    {
        public string Id { get; } = id;

        public string? RefundId { get; set; }
    }

    private sealed class StubRule(string method, Func<string, bool> path, HttpStatusCode status, string body, Exception? failure, int remaining)
    {
        public string Method { get; } = method;

        public Func<string, bool> Path { get; } = path;

        public HttpStatusCode Status { get; } = status;

        public string Body { get; } = body;

        public Exception? Failure { get; } = failure;

        public int Remaining { get; set; } = remaining;
    }

    private sealed class StubHandler(PayPalSandboxStub stub) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);

            return stub.Handle(request, body);
        }
    }
}

/// <summary>Żądanie, które dotarło do <see cref="PayPalSandboxStub"/> (adres bez początkowego i końcowego ukośnika).</summary>
public sealed record StubRequest(
    string Method,
    string Scheme,
    string Host,
    string Path,
    string? Authorization,
    IReadOnlyDictionary<string, string> Headers,
    string? Body);

/// <summary>
/// Aplikacja z <c>PayPal:Mode=Sandbox</c> i prawdziwym <see cref="PayPalClient"/>, któremu zamiast sieci podstawiono
/// <see cref="PayPalSandboxStub"/>. Dane aplikacji są wymyślone na potrzeby testów i nie dają dostępu do niczego.
/// </summary>
public sealed class PayPalStubFactory : CustomWebApplicationFactory
{
    public const string ClientId = "test-client-id";

    public const string Secret = "test-secret-not-a-real-credential";

    public PayPalSandboxStub Stub { get; } = new(ClientId, Secret);

    /// <summary>Czyści atrapę i token zapamiętany przez klienta, więc test nie zależy od poprzednich.</summary>
    public void Reset()
    {
        Stub.Reset();
        Services.GetRequiredService<PayPalAccessTokenCache>().Invalidate();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);

        builder.UseSetting("PayPal:Mode", "Sandbox");
        builder.UseSetting("PayPal:ClientId", ClientId);
        builder.UseSetting("PayPal:Secret", Secret);
        builder.ConfigureTestServices(services =>
            services.AddHttpClient<TurniejePro.Domain.Payments.IPayPalClient, PayPalClient>()
                .ConfigurePrimaryHttpMessageHandler(Stub.CreateHandler));
    }
}
