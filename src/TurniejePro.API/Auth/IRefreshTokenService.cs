namespace TurniejePro.Api.Auth;

public interface IRefreshTokenService
{
    /// <summary>Wydaje nowy refresh token i zwraca jego wartość surową (zapisujemy tylko skrót).</summary>
    Task<string> IssueAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Unieważnia podany token i zwraca id użytkownika, albo null gdy token jest nieznany, wygasły lub już użyty.</summary>
    Task<Guid?> RotateAsync(string rawToken, CancellationToken cancellationToken = default);

    /// <summary>Unieważnia podany token i odbiera mu karencję po rotacji. Nieznany lub już unieważniony token jest ignorowany.</summary>
    Task RevokeAsync(string rawToken, CancellationToken cancellationToken = default);
}
