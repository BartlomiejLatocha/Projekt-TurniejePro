using System.Collections.Concurrent;
using TurniejePro.Domain.Exceptions;
using TurniejePro.Domain.Payments;

namespace TurniejePro.Api.Payments;

/// <summary>
/// Atrapa PayPala w pamięci (tryb <see cref="PayPalMode.Fake"/>): bez internetu, bez konta PayPal, bez pieniędzy.
/// Zachowuje się jak PayPal w najważniejszych sprawach: ten sam <c>PayPal-Request-Id</c> nie tworzy drugiego
/// zamówienia, ponowne pobranie zwraca ten sam wynik, a zwrot można zrobić raz. Kupujący „zatwierdza” zamówienie
/// automatycznie (w UI zamiast okienka PayPal jest przycisk symulujący płatność). Stan znika po restarcie API.
/// </summary>
public sealed class FakePayPalClient : IPayPalClient
{
    private readonly ConcurrentDictionary<string, FakeOrder> _orders = new();
    private readonly ConcurrentDictionary<Guid, string> _ordersByRequest = new();
    private readonly ConcurrentDictionary<string, string> _refundsByCapture = new();

    public Task<PayPalOrder> CreateOrderAsync(PayPalOrderRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(request.Amount);

        var orderId = _ordersByRequest.GetOrAdd(request.PaymentId, _ =>
        {
            var id = NewId("FAKE-ORDER");
            _orders[id] = new FakeOrder(id, request.TeamId, request.Amount, request.Currency);
            return id;
        });

        return Task.FromResult(new PayPalOrder(orderId, "CREATED"));
    }

    public Task<PayPalCapture> CaptureOrderAsync(string orderId, Guid paymentId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(orderId);

        if (!_orders.TryGetValue(orderId, out var order))
        {
            throw new PaymentProviderException("PayPal nie zna tego zamówienia.");
        }

        lock (order)
        {
            order.CaptureId ??= NewId("FAKE-CAPTURE");
        }

        return Task.FromResult(new PayPalCapture(order.OrderId, "COMPLETED", order.CaptureId, order.Amount, order.Currency, order.TeamId));
    }

    public Task<PayPalRefund> RefundCaptureAsync(string captureId, int amount, string currency, Guid paymentId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(captureId);

        if (!_orders.Values.Any(order => order.CaptureId == captureId))
        {
            throw new PaymentProviderException("PayPal nie zna tej płatności.");
        }

        var refundId = _refundsByCapture.GetOrAdd(captureId, _ => NewId("FAKE-REFUND"));
        return Task.FromResult(new PayPalRefund(refundId, "COMPLETED"));
    }

    private static string NewId(string prefix) => $"{prefix}-{Guid.NewGuid().ToString("N")[..12].ToUpperInvariant()}";

    private sealed class FakeOrder(string orderId, Guid teamId, int amount, string currency)
    {
        public string OrderId { get; } = orderId;

        public Guid TeamId { get; } = teamId;

        public int Amount { get; } = amount;

        public string Currency { get; } = currency;

        public string? CaptureId { get; set; }
    }
}
