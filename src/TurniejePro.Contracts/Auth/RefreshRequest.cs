using System.ComponentModel.DataAnnotations;

namespace TurniejePro.Contracts.Auth;

/// <summary>Żądanie odświeżenia tokena albo wylogowania (KAN-355).</summary>
public sealed class RefreshRequest
{
    // Klasa zamiast rekordu: walidacja [Required] na parametrze konstruktora rekordu nie działa w ASP.NET (wyjątek 500).
    public RefreshRequest()
    {
    }

    public RefreshRequest(string refreshToken)
    {
        RefreshToken = refreshToken;
    }

    [Required(ErrorMessage = "Brak refresh tokena.")]
    public string RefreshToken { get; set; } = string.Empty;
}
