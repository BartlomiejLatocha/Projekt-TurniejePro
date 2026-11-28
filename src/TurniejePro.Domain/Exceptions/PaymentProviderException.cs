namespace TurniejePro.Domain.Exceptions;

/// <summary>
/// Operator płatności (PayPal) odmówił operacji albo jest niedostępny. API zwraca <c>502 Bad Gateway</c>
/// z komunikatem dla użytkownika; szczegóły techniczne trafiają tylko do logów.
/// </summary>
public class PaymentProviderException : DomainException
{
    public PaymentProviderException()
    {
    }

    public PaymentProviderException(string? message)
        : base(message)
    {
    }

    public PaymentProviderException(string? message, Exception? innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Kod problemu od operatora (np. PayPal „ORDER_NOT_APPROVED”), gdy go podał.</summary>
    public string? ProviderIssue { get; init; }
}
