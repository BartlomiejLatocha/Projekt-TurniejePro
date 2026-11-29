using TurniejePro.Domain.Enums;
using TurniejePro.Domain.Exceptions;

namespace TurniejePro.Domain;

/// <summary>
/// Próba płatności wpisowego powiązana ze zgłoszeniem drużyny do turnieju.
/// </summary>
public class Payment
{
    /// <summary>Domyślna waluta płatności.</summary>
    public const string DefaultCurrency = "PLN";

    public Guid Id { get; set; }
    public Guid TeamId { get; set; }
    public Team? Team { get; set; }

    /// <summary>Kwota płatności w groszach (np. 5000 oznacza 50,00 PLN).</summary>
    public int Amount { get; private set; }

    /// <summary>Waluta płatności (PLN).</summary>
    public string Currency { get; private set; } = DefaultCurrency;

    public PaymentStatus Status { get; private set; } = PaymentStatus.Created;
    public string? PayPalOrderId { get; private set; }
    public string? PayPalCaptureId { get; private set; }
    public string? PayPalRefundId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }
    public DateTimeOffset? RefundedAt { get; private set; }

    protected Payment()
    {
    }

    public Payment(Guid teamId, int amount, string currency = DefaultCurrency, string? payPalOrderId = null)
    {
        if (teamId == Guid.Empty)
        {
            throw new ArgumentException("Identyfikator drużyny nie może być pusty.", nameof(teamId));
        }

        if (amount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(amount), "Kwota płatności musi być większa od zera.");
        }

        var normalizedCurrency = ValidateCurrency(currency);
        var normalizedOrderId = payPalOrderId is null
            ? null
            : ValidateIdentifier(payPalOrderId, nameof(payPalOrderId), "Identyfikator zamówienia PayPal nie może być pusty.");

        Id = Guid.NewGuid();
        TeamId = teamId;
        Amount = amount;
        Currency = normalizedCurrency;
        PayPalOrderId = normalizedOrderId;
        Status = PaymentStatus.Created;
        CreatedAt = DateTimeOffset.UtcNow;
    }

    /// <summary>
    /// Zapisuje identyfikator zamówienia zwrócony przez PayPal Orders API v2.
    /// </summary>
    public void SetPayPalOrderId(string payPalOrderId)
    {
        if (Status != PaymentStatus.Created)
        {
            throw new BusinessRuleException("Identyfikator zamówienia można przypisać wyłącznie do nowej płatności.");
        }

        PayPalOrderId = ValidateIdentifier(payPalOrderId, nameof(payPalOrderId), "Identyfikator zamówienia PayPal nie może być pusty.");
    }

    /// <summary>
    /// Oznacza płatność jako opłaconą po potwierdzeniu (capture) w PayPal.
    /// </summary>
    public void MarkAsCompleted(string payPalCaptureId, DateTimeOffset? completedAt = null)
    {
        if (Status != PaymentStatus.Created)
        {
            throw new BusinessRuleException("Potwierdzić można wyłącznie płatność oczekującą na realizację.");
        }

        PayPalCaptureId = ValidateIdentifier(payPalCaptureId, nameof(payPalCaptureId), "Identyfikator potwierdzenia PayPal nie może być pusty.");
        Status = PaymentStatus.Completed;
        CompletedAt = completedAt ?? DateTimeOffset.UtcNow;
    }

    /// <summary>
    /// Oznacza nieudaną lub odrzuconą próbę płatności.
    /// </summary>
    public void MarkAsFailed()
    {
        if (Status != PaymentStatus.Created)
        {
            throw new BusinessRuleException("Oznaczyć jako nieudaną można wyłącznie płatność oczekującą.");
        }

        Status = PaymentStatus.Failed;
    }

    /// <summary>
    /// Oznacza opłaconą płatność jako zwróconą (np. po odrzuceniu zgłoszenia).
    /// </summary>
    public void MarkAsRefunded(string? payPalRefundId = null, DateTimeOffset? refundedAt = null)
    {
        if (Status != PaymentStatus.Completed)
        {
            throw new BusinessRuleException("Zwrócić można wyłącznie opłaconą płatność.");
        }

        PayPalRefundId = payPalRefundId is null
            ? null
            : ValidateIdentifier(payPalRefundId, nameof(payPalRefundId), "Identyfikator zwrotu PayPal nie może być pusty.");
        Status = PaymentStatus.Refunded;
        RefundedAt = refundedAt ?? DateTimeOffset.UtcNow;
    }

    private static string ValidateCurrency(string currency)
    {
        if (string.IsNullOrWhiteSpace(currency))
        {
            throw new ArgumentException($"Obsługiwana jest wyłącznie waluta {DefaultCurrency}.", nameof(currency));
        }

        var normalizedCurrency = currency.Trim().ToUpperInvariant();
        if (!string.Equals(normalizedCurrency, DefaultCurrency, StringComparison.Ordinal))
        {
            throw new ArgumentException($"Obsługiwana jest wyłącznie waluta {DefaultCurrency}.", nameof(currency));
        }

        return normalizedCurrency;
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
