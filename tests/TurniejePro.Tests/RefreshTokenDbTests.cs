using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using TurniejePro.Data;
using TurniejePro.Data.Identity;

namespace TurniejePro.Tests;

/// <summary>
/// Testy encji, konfiguracji i migracji tabeli RefreshTokens w SQLite (KAN-353).
/// </summary>
public sealed class RefreshTokenDbTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<TurniejeProDbContext> _options;

    public RefreshTokenDbTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        _options = new DbContextOptionsBuilder<TurniejeProDbContext>()
            .UseSqlite(_connection)
            .Options;

        using var context = new TurniejeProDbContext(_options);
        context.Database.EnsureCreated();
    }

    public void Dispose() => _connection.Dispose();

    [Fact]
    public async Task CanPersistAndRetrieveRefreshToken()
    {
        var now = new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);
        var token = new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = Guid.NewGuid(),
            TokenHash = new string('A', 64),
            ExpiresAt = now.AddDays(30),
            RevokedAt = now.AddMinutes(5),
            ReplacedAt = now.AddMinutes(5)
        };

        await using (var context = new TurniejeProDbContext(_options))
        {
            context.RefreshTokens.Add(token);
            await context.SaveChangesAsync();
        }

        await using (var context = new TurniejeProDbContext(_options))
        {
            var saved = await context.RefreshTokens.SingleOrDefaultAsync(t => t.Id == token.Id);

            Assert.NotNull(saved);
            Assert.Equal(token.UserId, saved.UserId);
            Assert.Equal(token.TokenHash, saved.TokenHash);
            Assert.Equal(token.ExpiresAt, saved.ExpiresAt);
            Assert.Equal(token.RevokedAt, saved.RevokedAt);
            Assert.Equal(token.ReplacedAt, saved.ReplacedAt);
        }
    }

    [Fact]
    public async Task DuplicateTokenHash_ShouldThrowDbUpdateException()
    {
        var hash = new string('B', 64);
        var first = new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = Guid.NewGuid(),
            TokenHash = hash,
            ExpiresAt = DateTimeOffset.UtcNow.AddDays(30)
        };
        var second = new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = Guid.NewGuid(),
            TokenHash = hash,
            ExpiresAt = DateTimeOffset.UtcNow.AddDays(30)
        };

        await using var context = new TurniejeProDbContext(_options);
        context.RefreshTokens.AddRange(first, second);

        await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
    }

    [Fact]
    public async Task Migration_AddRefreshTokens_ShouldCreateTableIndexesAndReplacedAtColumn()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<TurniejeProDbContext>()
            .UseSqlite(connection)
            .Options;

        var userId = Guid.NewGuid();
        var tokenId = Guid.NewGuid();
        var tokenHash = new string('C', 64);
        var expiresAt = new DateTimeOffset(2027, 1, 15, 10, 0, 0, TimeSpan.Zero);

        await using (var context = new TurniejeProDbContext(options))
        {
            var migrator = context.Database.GetService<IMigrator>();
            await migrator.MigrateAsync("20261201144742_AddTournamentPlayerLimits");
            await migrator.MigrateAsync();

            Assert.Empty(await context.Database.GetPendingMigrationsAsync());

            context.RefreshTokens.Add(new RefreshToken
            {
                Id = tokenId,
                UserId = userId,
                TokenHash = tokenHash,
                ExpiresAt = expiresAt,
                RevokedAt = expiresAt.AddDays(-1),
                ReplacedAt = expiresAt.AddDays(-1)
            });
            await context.SaveChangesAsync();
        }

        await using (var context = new TurniejeProDbContext(options))
        {
            var saved = await context.RefreshTokens.SingleAsync(t => t.Id == tokenId);
            Assert.Equal(userId, saved.UserId);
            Assert.Equal(tokenHash, saved.TokenHash);
            Assert.NotNull(saved.ReplacedAt);
        }
    }
}
