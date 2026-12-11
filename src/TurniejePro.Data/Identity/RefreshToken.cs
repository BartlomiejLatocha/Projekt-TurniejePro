namespace TurniejePro.Data.Identity;

/// <summary>
/// Refresh token użytkownika (KAN-355). W bazie zapisujemy wyłącznie skrót SHA-256 wartości, nigdy wartość surową.
/// Token zostaje unieważniony przy odświeżeniu (rotacja) albo wylogowaniu.
/// </summary>
public class RefreshToken
{
    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    public string TokenHash { get; set; } = string.Empty;

    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset? RevokedAt { get; set; }

    /// <summary>
    /// Kiedy token zamieniono na nowy przy odświeżeniu (rotacja). Puste, gdy token unieważniono wylogowaniem
    /// albo po wykryciu kradzieży. Odróżnia rotację od wylogowania przy okresie karencji (KAN-354).
    /// </summary>
    public DateTimeOffset? ReplacedAt { get; set; }
}
