namespace TurniejePro.Domain.Enums;

/// <summary>
/// Status płatności wpisowego za zgłoszenie drużyny do turnieju.
/// </summary>
public enum PaymentStatus
{
    /// <summary>Zamówienie płatności zostało utworzone i oczekuje na potwierdzenie.</summary>
    Pending = 1,

    /// <summary>Płatność została potwierdzona i zaksięgowana.</summary>
    Paid = 2,

    /// <summary>Płatność nie powiodła się lub została anulowana.</summary>
    Failed = 3,

    /// <summary>Płatność została zwrócona po odrzuceniu zgłoszenia.</summary>
    Refunded = 4
}
