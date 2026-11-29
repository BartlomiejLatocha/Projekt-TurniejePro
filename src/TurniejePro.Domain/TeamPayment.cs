using TurniejePro.Domain.Enums;
using TurniejePro.Domain.Exceptions;

namespace TurniejePro.Domain;

/// <summary>
/// Płatność wpisowego powiązana ze zgłoszeniem drużyny do turnieju.
/// </summary>
public class TeamPayment
{
    /// <summary>Domyślna waluta płatności.</summary>
    public const string DefaultCurrency = "PLN";

    public Guid Id { get; set; }
    public Guid TeamId { get; set; }
    public Team? Team { get; set; }
    public decimal Amount { get; private set; }
    public string Currency { get; private set; } = DefaultCurrency;
    public PaymentStatus Status { get; private set; } = PaymentStatus.Pending;
    public string PayPalOrderId { get; private set; } = string.Empty;
    public string? PayPalCaptureId { get; private set; }
    public string? PayPalRefundId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? PaidAt { get; private set; }
    public DateTimeOffset? RefundedAt { get; private set; }

    protected TeamPayment()
    {
    }

    public TeamPayment(Guid teamId, decimal amount, string payPalOrderId, string currency = DefaultCurrency)
    {
        if (teamId == Guid.Empty)
        {
            throw new ArgumentException("Identyfikator drużyny nie może być pusty.", nameof(teamId));
        }

        var (validatedAmount, normalizedCurrency) = ValidateAmountAndCurrency(amount, currency);
        var normalizedOrderId = ValidateIdentifier(payPalOrderId, nameof(payPalOrderId), "Identyfikator zamówienia PayPal nie może być pusty.");

        Id = Guid.NewGuid();
        TeamId = teamId;
        Amount = validatedAmount;
        Currency = normalizedCurrency;
        PayPalOrderId = normalizedOrderId;
        Status = PaymentStatus.Pending;
        CreatedAt = DateTimeOffset.UtcNow;
    }

    /// <summary>
    /// Przypisuje nowe zamówienie PayPal dla nieopłaconego zgłoszenia (np. po anulowaniu poprzedniej próby).
    /// </summary>
    public void SetOrder(decimal amount, string payPalOrderId, string currency = DefaultCurrency)
    {
        if (Status is PaymentStatus.Paid or PaymentStatus.Refunded)
        {
            throw new BusinessRuleException("Nie można utworzyć nowego zamówienia dla opłaconego lub zwróconego zgłoszenia.");
        }

        var (validatedAmount, normalizedCurrency) = ValidateAmountAndCurrency(amount, currency);
        var normalizedOrderId = ValidateIdentifier(payPalOrderId, nameof(payPalOrderId), "Identyfikator zamówienia PayPal nie może być pusty.");

        Amount = validatedAmount;
        Currency = normalizedCurrency;
        PayPalOrderId = normalizedOrderId;
        Status = PaymentStatus.Pending;
        PayPalCaptureId = null;
        PaidAt = null;
    }

    /// <summary>
    /// Oznacza płatność jako opłaconą po potwierdzeniu (capture) w PayPal.
    /// </summary>
    public void MarkAsPaid(string payPalCaptureId, DateTimeOffset? paidAt = null)
    {
        if (Status != PaymentStatus.Pending)
        {
            throw new BusinessRuleException("Potwierdzić można wyłącznie płatność oczekującą na realizację.");
        }

        PayPalCaptureId = ValidateIdentifier(payPalCaptureId, nameof(payPalCaptureId), "Identyfikator potwierdzenia PayPal nie może być pusty.");
        Status = PaymentStatus.Paid;
        PaidAt = paidAt ?? DateTimeOffset.UtcNow;
    }

    /// <summary>
    /// Oznacza oczekującą płatność jako nieudaną lub anulowaną.
    /// </summary>
    public void MarkAsFailed()
    {
        if (Status != PaymentStatus.Pending)
        {
            throw new BusinessRuleException("Oznaczyć jako nieudaną można wyłącznie płatność oczekującą.");
        }

        Status = PaymentStatus.Failed;
    }

    /// <summary>
    /// Oznacza opłaconą płatność jako zwróconą (np. po odrzuceniu zgłoszenia).
    /// </summary>
    public void MarkAsRefunded(string payPalRefundId, DateTimeOffset? refundedAt = null)
    {
        if (Status != PaymentStatus.Paid)
        {
            throw new BusinessRuleException("Zwrócić można wyłącznie opłaconą płatność.");
        }

        PayPalRefundId = ValidateIdentifier(payPalRefundId, nameof(payPalRefundId), "Identyfikator zwrotu PayPal nie może być pusty.");
        Status = PaymentStatus.Refunded;
        RefundedAt = refundedAt ?? DateTimeOffset.UtcNow;
    }

    private static (decimal Amount, string Currency) ValidateAmountAndCurrency(decimal amount, string currency)
    {
        if (amount <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(amount), "Kwota płatności musi być większa od zera.");
        }

        if (decimal.Round(amount, 2) != amount)
        {
            throw new ArgumentException("Kwota płatności może mieć najwyżej dwie cyfry po przecinku.", nameof(amount));
        }

        if (string.IsNullOrWhiteSpace(currency))
        {
            throw new ArgumentException($"Obsługiwana jest wyłącznie waluta {DefaultCurrency}.", nameof(currency));
        }

        var normalizedCurrency = currency.Trim().ToUpperInvariant();
        if (!string.Equals(normalizedCurrency, DefaultCurrency, StringComparison.Ordinal))
        {
            throw new ArgumentException($"Obsługiwana jest wyłącznie waluta {DefaultCurrency}.", nameof(currency));
        }

        return (amount, normalizedCurrency);
    }

    private static string ValidateIdentifier(string value, string paramName, string errorMessage)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException(errorMessage, paramName);
        }

        return value.Trim();
    }
}
