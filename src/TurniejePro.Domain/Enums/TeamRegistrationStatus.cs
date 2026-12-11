namespace TurniejePro.Domain.Enums;

public enum TeamRegistrationStatus
{
    Pending = 1,
    Accepted = 2,
    Rejected = 3,
    /// <summary>Kapitan wycofał zgłoszenie przed startem turnieju (KAN-367).</summary>
    Withdrawn = 4
}
