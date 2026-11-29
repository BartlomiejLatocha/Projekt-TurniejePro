namespace TurniejePro.Domain.Enums;

/// <summary>
/// Status próby płatności wpisowego za zgłoszenie drużyny do turnieju.
/// </summary>
public enum PaymentStatus
{
    /// <summary>Płatność utworzona (przed lub po utworzeniu zamówienia w PayPal).</summary>
    Created = 1,

    /// <summary>Płatność potwierdzona i zaksięgowana (capture).</summary>
    Completed = 2,

    /// <summary>Płatność nie powiodła się lub została odrzucona.</summary>
    Failed = 3,

    /// <summary>Płatność została zwrócona po odrzuceniu zgłoszenia.</summary>
    Refunded = 4
}
