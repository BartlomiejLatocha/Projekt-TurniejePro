using System;
using System.Collections.Generic;
using System.Text;
using System.ComponentModel.DataAnnotations;

namespace TurniejePro.Api.Auth;

public sealed class JwtOptions
{
    [Required]
    public string Issuer { get; init; } = string.Empty;

    [Required]
    public string Audience { get; init; } = string.Empty;

    [Required, MinLength(32)]
    public string Key { get; init; } = string.Empty;

    [Required]
    public int ExpiresMinutes { get; init; }

    /// <summary>Czas życia refresh tokena w dniach (KAN-355). Domyślnie 30 dni.</summary>
    [Range(1, 365)]
    public int RefreshTokenDays { get; init; } = 30;

    /// <summary>
    /// Ile sekund po rotacji stary refresh token może być użyty jeszcze raz bez uznania tego za kradzież (KAN-354).
    /// Karty przeglądarki dzielą jedną sesję i odświeżają token prawie w tej samej chwili. 0 wyłącza karencję.
    /// </summary>
    [Range(0, 600)]
    public int RefreshTokenReuseGraceSeconds { get; init; } = 60;
}
