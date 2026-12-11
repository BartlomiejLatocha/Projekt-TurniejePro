using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TurniejePro.Data;
using TurniejePro.Data.Identity;

namespace TurniejePro.Api.Auth;

/// <summary>
/// Refresh tokeny z rotacją (KAN-354, KAN-355). Każde odświeżenie unieważnia stary token i wydaje nowy.
/// Ponowne użycie już unieważnionego tokena oznacza kradzież, więc unieważniamy wszystkie tokeny użytkownika.
/// Wyjątek: token zamieniony przy rotacji chwilę wcześniej (<see cref="JwtOptions.RefreshTokenReuseGraceSeconds"/>),
/// bo kilka kart przeglądarki dzieli jedną sesję i odświeża ją prawie jednocześnie.
/// </summary>
public sealed class RefreshTokenService(TurniejeProDbContext db, IOptions<JwtOptions> options, TimeProvider timeProvider) : IRefreshTokenService
{
    public async Task<string> IssueAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var raw = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

        db.RefreshTokens.Add(new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            TokenHash = Hash(raw),
            ExpiresAt = timeProvider.GetUtcNow().AddDays(options.Value.RefreshTokenDays)
        });

        await db.SaveChangesAsync(cancellationToken);
        return raw;
    }

    public async Task<Guid?> RotateAsync(string rawToken, CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        var token = await db.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == Hash(rawToken), cancellationToken);
        if (token is null)
        {
            return null;
        }

        if (token.RevokedAt is not null)
        {
            if (WithinReuseGrace(token, now))
            {
                // Druga karta odświeża tę samą sesję: dostaje własny nowy token, pozostałe tokeny zostają ważne
                return token.UserId;
            }

            // Ponowne użycie zamienionego tokena: unieważniamy wszystkie aktywne tokeny tego użytkownika.
            await db.RefreshTokens
                .Where(t => t.UserId == token.UserId && t.RevokedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), cancellationToken);
            return null;
        }

        if (token.ExpiresAt <= now)
        {
            return null;
        }

        token.RevokedAt = now;
        token.ReplacedAt = now;
        await db.SaveChangesAsync(cancellationToken);
        return token.UserId;
    }

    public async Task RevokeAsync(string rawToken, CancellationToken cancellationToken = default)
    {
        var token = await db.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == Hash(rawToken), cancellationToken);
        if (token is null || (token.RevokedAt is not null && token.ReplacedAt is null))
        {
            return;
        }

        // Wylogowanie tokena zamienionego chwilę wcześniej odbiera mu też karencję
        token.RevokedAt ??= timeProvider.GetUtcNow();
        token.ReplacedAt = null;
        await db.SaveChangesAsync(cancellationToken);
    }

    private bool WithinReuseGrace(RefreshToken token, DateTimeOffset now) =>
        token.ReplacedAt is { } replacedAt
        && token.ExpiresAt > now
        && now - replacedAt <= TimeSpan.FromSeconds(options.Value.RefreshTokenReuseGraceSeconds);

    private static string Hash(string rawToken) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken)));
}
