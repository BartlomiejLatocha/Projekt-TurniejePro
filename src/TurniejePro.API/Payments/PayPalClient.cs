using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using TurniejePro.Domain.Exceptions;
using TurniejePro.Domain.Payments;

namespace TurniejePro.Api.Payments;

/// <summary>
/// Klient REST API PayPala (Orders v2 i Payments v2) w trybie sandbox. Każde żądanie ma token OAuth 2.0
/// (client credentials) i nagłówek <c>PayPal-Request-Id</c>, dzięki któremu powtórzone żądanie nie tworzy drugiego
/// zamówienia, pobrania ani zwrotu. Błędy PayPala i sieci zamienia na <see cref="PaymentProviderException"/>.
/// </summary>
public sealed partial class PayPalClient : IPayPalClient
{
    private const string OrderAlreadyCaptured = "ORDER_ALREADY_CAPTURED";

    private readonly HttpClient _http;
    private readonly PayPalOptions _options;
    private readonly PayPalAccessTokenCache _tokens;
    private readonly ILogger<PayPalClient> _logger;

    public PayPalClient(HttpClient http, IOptions<PayPalOptions> options, PayPalAccessTokenCache tokens, ILogger<PayPalClient> logger)
    {
        ArgumentNullException.ThrowIfNull(options);

        _http = http;
        _options = options.Value;
        _tokens = tokens;
        _logger = logger;
        _http.BaseAddress ??= _options.BaseUrl;
    }

    public async Task<PayPalOrder> CreateOrderAsync(PayPalOrderRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(request.Amount);

        var body = new
        {
            intent = "CAPTURE",
            purchase_units = new[]
            {
                new
                {
                    reference_id = request.TeamId.ToString(),
                    custom_id = request.TeamId.ToString(),
                    invoice_id = request.PaymentId.ToString(),
                    description = request.Description,
                    amount = new { currency_code = request.Currency, value = PayPalMoney.Format(request.Amount) }
                }
            },
            payment_source = new
            {
                paypal = new
                {
                    experience_context = new
                    {
                        brand_name = "TurniejePro",
                        locale = "pl-PL",
                        shipping_preference = "NO_SHIPPING",
                        user_action = "PAY_NOW"
                    }
                }
            }
        };

        var json = await SendAsync(HttpMethod.Post, "v2/checkout/orders", body, request.PaymentId, "utworzenie zamówienia", cancellationToken);
        return new PayPalOrder(Text(json, "id"), Text(json, "status"));
    }

    public async Task<PayPalCapture> CaptureOrderAsync(string orderId, Guid paymentId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(orderId);

        var path = $"v2/checkout/orders/{Uri.EscapeDataString(orderId)}";
        try
        {
            var json = await SendAsync(HttpMethod.Post, $"{path}/capture", new { }, paymentId, "potwierdzenie płatności", cancellationToken);
            return ReadCapture(json);
        }
        catch (PaymentProviderException exception) when (exception.ProviderIssue == OrderAlreadyCaptured)
        {
            // Zamówienie już opłacone (np. ponowione kliknięcie): odczytujemy jego stan zamiast zgłaszać błąd
            var json = await SendAsync(HttpMethod.Get, path, body: null, requestId: null, "odczyt zamówienia", cancellationToken);
            return ReadCapture(json);
        }
    }

    public async Task<PayPalRefund> RefundCaptureAsync(string captureId, int amount, string currency, Guid paymentId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(captureId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(amount);

        var body = new
        {
            amount = new { currency_code = currency, value = PayPalMoney.Format(amount) },
            invoice_id = paymentId.ToString(),
            note_to_payer = "Zwrot opłaty wpisowej TurniejePro: zgłoszenie odrzucone przez organizatora."
        };

        var json = await SendAsync(
            HttpMethod.Post,
            $"v2/payments/captures/{Uri.EscapeDataString(captureId)}/refund",
            body,
            paymentId,
            "zwrot płatności",
            cancellationToken);

        return new PayPalRefund(Text(json, "id"), Text(json, "status"));
    }

    private async Task<JsonNode> SendAsync(HttpMethod method, string path, object? body, Guid? requestId, string operation, CancellationToken cancellationToken)
    {
        try
        {
            var token = await _tokens.GetAsync(FetchTokenAsync, cancellationToken);

            using var request = new HttpRequestMessage(method, path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Headers.Add("Prefer", "return=representation");
            if (requestId is { } id)
            {
                request.Headers.Add("PayPal-Request-Id", id.ToString());
            }

            if (body is not null)
            {
                request.Content = JsonContent.Create(body);
            }

            using var response = await _http.SendAsync(request, cancellationToken);
            var text = await response.Content.ReadAsStringAsync(cancellationToken);

            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                _tokens.Invalidate();
            }

            if (!response.IsSuccessStatusCode)
            {
                var issue = ReadIssue(text);
                LogPayPalError(_logger, operation, (int)response.StatusCode, issue ?? "-", text);
                throw new PaymentProviderException(UserMessage(operation, response.StatusCode, issue)) { ProviderIssue = issue };
            }

            return JsonNode.Parse(text) ?? throw new PaymentProviderException($"PayPal zwrócił pustą odpowiedź ({operation}).");
        }
        catch (HttpRequestException exception)
        {
            LogNetworkError(_logger, operation, exception);
            throw new PaymentProviderException("Nie udało się połączyć z PayPalem. Spróbuj ponownie za chwilę.", exception);
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            LogNetworkError(_logger, operation, exception);
            throw new PaymentProviderException("PayPal nie odpowiedział na czas. Spróbuj ponownie za chwilę.", exception);
        }
        catch (JsonException exception)
        {
            LogNetworkError(_logger, operation, exception);
            throw new PaymentProviderException($"Nie udało się odczytać odpowiedzi PayPala ({operation}).", exception);
        }
    }

    private async Task<(string Token, int ExpiresInSeconds)> FetchTokenAsync(CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "v1/oauth2/token")
        {
            Content = new FormUrlEncodedContent([new KeyValuePair<string, string>("grant_type", "client_credentials")])
        };
        var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{_options.ClientId}:{_options.Secret}"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", credentials);

        using var response = await _http.SendAsync(request, cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            LogPayPalError(_logger, "token OAuth", (int)response.StatusCode, "-", text);
            throw new PaymentProviderException("PayPal odrzucił dane aplikacji. Sprawdź PayPal:ClientId i PayPal:Secret w User Secrets.");
        }

        var json = JsonNode.Parse(text) ?? throw new PaymentProviderException("PayPal zwrócił pusty token.");
        return (Text(json, "access_token"), json["expires_in"]?.GetValue<int>() ?? 0);
    }

    private static PayPalCapture ReadCapture(JsonNode order)
    {
        var unit = order["purchase_units"]?[0];
        var capture = unit?["payments"]?["captures"]?[0];
        var amount = capture?["amount"];
        var customId = capture?["custom_id"]?.GetValue<string>() ?? unit?["custom_id"]?.GetValue<string>();

        return new PayPalCapture(
            OrderId: Text(order, "id"),
            Status: capture?["status"]?.GetValue<string>() ?? Text(order, "status"),
            CaptureId: capture?["id"]?.GetValue<string>(),
            Amount: amount is null ? 0 : PayPalMoney.Parse(amount["value"]?.GetValue<string>()),
            Currency: amount?["currency_code"]?.GetValue<string>() ?? string.Empty,
            TeamId: Guid.TryParse(customId, out var teamId) ? teamId : null);
    }

    private static string Text(JsonNode node, string property) =>
        node[property]?.GetValue<string>() ?? throw new PaymentProviderException($"W odpowiedzi PayPala brakuje pola „{property}”.");

    private static string? ReadIssue(string body)
    {
        try
        {
            var json = JsonNode.Parse(body);
            return json?["details"]?[0]?["issue"]?.GetValue<string>() ?? json?["name"]?.GetValue<string>();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "PayPal odrzucił operację „{Operation}”: HTTP {Status}, {Issue}. Odpowiedź: {Body}")]
    private static partial void LogPayPalError(ILogger logger, string operation, int status, string issue, string body);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Błąd komunikacji z PayPalem przy operacji „{Operation}”.")]
    private static partial void LogNetworkError(ILogger logger, string operation, Exception exception);

    /// <summary>Komunikat dla użytkownika dla odmowy PayPala; szczegóły techniczne idą do logów.</summary>
    private static string UserMessage(string operation, HttpStatusCode status, string? issue) => issue switch
    {
        "ORDER_NOT_APPROVED" => "Płatność nie została zatwierdzona w okienku PayPal.",
        "INSTRUMENT_DECLINED" => "PayPal odrzucił wybraną metodę płatności. Wybierz inną i spróbuj ponownie.",
        "RESOURCE_NOT_FOUND" or "INVALID_RESOURCE_ID" => "PayPal nie zna tego zamówienia.",
        "CAPTURE_FULLY_REFUNDED" => "Ta płatność została już zwrócona.",
        _ => string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"PayPal odrzucił operację: {operation} (HTTP {(int)status}{(issue is null ? string.Empty : ", " + issue)}).")
    };
}
