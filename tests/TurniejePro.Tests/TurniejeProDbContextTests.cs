using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using TurniejePro.Data;
using TurniejePro.Domain;
using TurniejePro.Domain.Enums;
using Xunit;

namespace TurniejePro.Tests;

public class TurniejeProDbContextTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<TurniejeProDbContext> _options;

    public TurniejeProDbContextTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        _options = new DbContextOptionsBuilder<TurniejeProDbContext>()
            .UseSqlite(_connection)
            .Options;

        using var context = new TurniejeProDbContext(_options);
        context.Database.EnsureCreated();
    }

    public void Dispose()
    {
        _connection.Dispose();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task CanInsertAndRetrieveTournamentWithRelatedEntities()
    {
        // Arrange
        var tournament = new Tournament("Turniej Zimowy", "Siatkówka", TournamentFormat.League, DateTimeOffset.UtcNow, 8);
        var team = new Team("Sparta", tournament.Id, Guid.NewGuid(), "sparta@turniej.pl");
        var player = team.AddPlayer("Piotr Zieliński", 8);
        var match = new Match(tournament.Id, 1, 1, team.Id, null);
        var token = new CollectibleToken("ZIMA2026", "Zimowy Medal", tournament.Id, "Token za udział");

        await using (var context = new TurniejeProDbContext(_options))
        {
            context.Tournaments.Add(tournament);
            context.Teams.Add(team);
            context.Matches.Add(match);
            context.CollectibleTokens.Add(token);
            await context.SaveChangesAsync();
        }

        // Act & Assert
        await using (var context = new TurniejeProDbContext(_options))
        {
            var savedTournament = await context.Tournaments
                .Include(t => t.Teams)
                    .ThenInclude(tm => tm.Players)
                .Include(t => t.Matches)
                .Include(t => t.Tokens)
                .FirstOrDefaultAsync(t => t.Id == tournament.Id);

            Assert.NotNull(savedTournament);
            Assert.Equal("Turniej Zimowy", savedTournament.Name);
            Assert.Single(savedTournament.Teams);
            Assert.Single(savedTournament.Teams.First().Players);
            Assert.Equal("Piotr Zieliński", savedTournament.Teams.First().Players.First().FullName);
            Assert.Single(savedTournament.Matches);
            Assert.Single(savedTournament.Tokens);
            Assert.Equal("ZIMA2026", savedTournament.Tokens.First().Code);
        }
    }

    [Fact]
    public async Task DeletingTournament_ShouldCascadeDeleteTeamsMatchesAndTokens()
    {
        // Arrange
        var tournament = new Tournament("Turniej do usunięcia", "Koszykówka", TournamentFormat.Cup, DateTimeOffset.UtcNow, 4);
        var team = new Team("Delfiny", tournament.Id);
        team.AddPlayer("Marek Nowak", 12);
        var match = new Match(tournament.Id, 1, 1, team.Id, null);
        var token = new CollectibleToken("DELF2026", "Delfin", tournament.Id);

        await using (var context = new TurniejeProDbContext(_options))
        {
            context.Tournaments.Add(tournament);
            context.Teams.Add(team);
            context.Matches.Add(match);
            context.CollectibleTokens.Add(token);
            await context.SaveChangesAsync();
        }

        // Act
        await using (var context = new TurniejeProDbContext(_options))
        {
            var savedTournament = await context.Tournaments.FindAsync(tournament.Id);
            Assert.NotNull(savedTournament);
            context.Tournaments.Remove(savedTournament);
            await context.SaveChangesAsync();
        }

        // Assert
        await using (var context = new TurniejeProDbContext(_options))
        {
            Assert.Empty(await context.Tournaments.ToListAsync());
            Assert.Empty(await context.Teams.ToListAsync());
            Assert.Empty(await context.Players.ToListAsync());
            Assert.Empty(await context.Matches.ToListAsync());
            Assert.Empty(await context.CollectibleTokens.ToListAsync());
        }
    }

    [Fact]
    public async Task DuplicateTokenCodeInSameTournament_ShouldThrowDbUpdateException()
    {
        // Arrange
        var tournament = new Tournament("Turniej Tokenowy");
        var token1 = new CollectibleToken("UNIKALNY", "Token 1", tournament.Id);
        var token2 = new CollectibleToken("UNIKALNY", "Token 2", tournament.Id);

        await using var context = new TurniejeProDbContext(_options);
        context.Tournaments.Add(tournament);
        context.CollectibleTokens.AddRange(token1, token2);

        // Act & Assert
        await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
    }

    [Fact]
    public async Task CanPersistAndRetrieveTournamentScoringRules()
    {
        var rules = new ScoringRules(2, 0, 1, false);
        var tournament = new Tournament("Turniej Koszykówki", "Koszykówka", TournamentFormat.League, DateTimeOffset.UtcNow, 8, null, rules);

        await using (var context = new TurniejeProDbContext(_options))
        {
            context.Tournaments.Add(tournament);
            await context.SaveChangesAsync();
        }

        await using (var context = new TurniejeProDbContext(_options))
        {
            var saved = await context.Tournaments.FirstOrDefaultAsync(t => t.Id == tournament.Id);

            Assert.NotNull(saved);
            Assert.Equal(2, saved.ScoringRules.PointsForWin);
            Assert.Equal(0, saved.ScoringRules.PointsForDraw);
            Assert.Equal(1, saved.ScoringRules.PointsForLoss);
            Assert.False(saved.ScoringRules.AllowDraws);
        }
    }

    [Fact]
    public async Task Migration_RemoveTeamIsAccepted_ShouldDropColumnAndPreserveTeamStatus()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<TurniejeProDbContext>()
            .UseSqlite(connection)
            .Options;

        var tournamentId = Guid.NewGuid();
        var teamId = Guid.NewGuid();

        await using (var context = new TurniejeProDbContext(options))
        {
            var migrator = context.Database.GetService<IMigrator>();
            await migrator.MigrateAsync("20261116153041_ReplaceIsStartedWithStatus");

            await context.Database.ExecuteSqlRawAsync(
                """
                INSERT INTO Tournaments (Id, Name, Discipline, Format, StartsAt, MaxTeams, Status)
                VALUES ({0}, 'Turniej Migracji', 'Szachy', 1, '2030-01-01T00:00:00+00:00', 8, 1);
                INSERT INTO Teams (Id, TournamentId, Name, IsAccepted, Status, RegisteredAt)
                VALUES ({1}, {0}, 'Drużyna', 1, 2, '2026-01-01T00:00:00+00:00');
                """,
                tournamentId,
                teamId);

            await migrator.MigrateAsync();
        }

        await using (var context = new TurniejeProDbContext(options))
        {
            var team = await context.Teams.FindAsync(teamId);

            Assert.NotNull(team);
            Assert.Equal(TeamRegistrationStatus.Accepted, team.Status);
            Assert.Empty(await context.Database.GetPendingMigrationsAsync());
        }
    }

    [Fact]
    public async Task CanPersistAndRetrieveTeamPayment()
    {
        var tournament = new Tournament("Turniej Płatny", "Piłka nożna", TournamentFormat.Cup, DateTimeOffset.UtcNow.AddDays(5), 8);
        var team = new Team("Orły", tournament.Id, Guid.NewGuid(), "orly@example.com");
        var payment = team.RegisterPaymentOrder(75.50m, "ORDER-123");
        payment.MarkAsPaid("CAP-456");

        await using (var context = new TurniejeProDbContext(_options))
        {
            context.Tournaments.Add(tournament);
            context.Teams.Add(team);
            await context.SaveChangesAsync();
        }

        await using (var context = new TurniejeProDbContext(_options))
        {
            var repo = new TurniejePro.Data.Repositories.TeamRepository(context);
            var saved = await repo.GetWithPlayersAsync(team.Id);

            Assert.NotNull(saved);
            Assert.NotNull(saved.Payment);
            Assert.True(saved.IsPaid);
            Assert.Equal(75.50m, saved.Payment.Amount);
            Assert.Equal("PLN", saved.Payment.Currency);
            Assert.Equal(PaymentStatus.Paid, saved.Payment.Status);
            Assert.Equal("ORDER-123", saved.Payment.PayPalOrderId);
            Assert.Equal("CAP-456", saved.Payment.PayPalCaptureId);
        }
    }

    [Fact]
    public async Task DeletingTeam_ShouldCascadeDeleteTeamPayment()
    {
        var tournament = new Tournament("Turniej");
        var team = new Team("Orły", tournament.Id);
        team.RegisterPaymentOrder(50m, "ORDER-DEL");

        await using (var context = new TurniejeProDbContext(_options))
        {
            context.Tournaments.Add(tournament);
            context.Teams.Add(team);
            await context.SaveChangesAsync();
        }

        await using (var context = new TurniejeProDbContext(_options))
        {
            var savedTeam = await context.Teams.FindAsync(team.Id);
            Assert.NotNull(savedTeam);
            context.Teams.Remove(savedTeam);
            await context.SaveChangesAsync();
        }

        await using (var context = new TurniejeProDbContext(_options))
        {
            Assert.Empty(await context.TeamPayments.ToListAsync());
        }
    }

    [Fact]
    public async Task DuplicatePayPalOrderId_ShouldThrowDbUpdateException()
    {
        var tournament = new Tournament("Turniej");
        var team1 = new Team("Orły", tournament.Id);
        var team2 = new Team("Sokoły", tournament.Id);
        team1.RegisterPaymentOrder(50m, "ORDER-DUP");
        team2.RegisterPaymentOrder(50m, "ORDER-DUP");

        await using var context = new TurniejeProDbContext(_options);
        context.Tournaments.Add(tournament);
        context.Teams.AddRange(team1, team2);

        await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
    }

    [Fact]
    public async Task DuplicateTeamPaymentForSameTeam_ShouldThrowDbUpdateException()
    {
        var tournament = new Tournament("Turniej");
        var team = new Team("Orły", tournament.Id);
        team.RegisterPaymentOrder(50m, "ORDER-1");

        await using (var context = new TurniejeProDbContext(_options))
        {
            context.Tournaments.Add(tournament);
            context.Teams.Add(team);
            await context.SaveChangesAsync();
        }

        await using (var context = new TurniejeProDbContext(_options))
        {
            var duplicatePayment = new TeamPayment(team.Id, 50m, "ORDER-2");
            context.TeamPayments.Add(duplicatePayment);

            await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
        }
    }

    [Fact]
    public async Task Migration_AddTeamPayment_ShouldCreateTableAndPreserveExistingTeams()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<TurniejeProDbContext>()
            .UseSqlite(connection)
            .Options;

        var tournamentId = Guid.NewGuid();
        var teamId = Guid.NewGuid();

        await using (var context = new TurniejeProDbContext(options))
        {
            var migrator = context.Database.GetService<IMigrator>();
            await migrator.MigrateAsync("20261122165428_RemoveTeamIsAccepted");

            await context.Database.ExecuteSqlRawAsync(
                """
                INSERT INTO Tournaments (Id, Name, Discipline, Format, StartsAt, MaxTeams, Status)
                VALUES ({0}, 'Turniej Migracji', 'Szachy', 1, '2030-01-01T00:00:00+00:00', 8, 1);
                INSERT INTO Teams (Id, TournamentId, Name, Status, RegisteredAt)
                VALUES ({1}, {0}, 'Drużyna', 1, '2026-01-01T00:00:00+00:00');
                """,
                tournamentId,
                teamId);

            await migrator.MigrateAsync();
        }

        await using (var context = new TurniejeProDbContext(options))
        {
            var team = await context.Teams.Include(t => t.Payment).FirstOrDefaultAsync(t => t.Id == teamId);

            Assert.NotNull(team);
            Assert.Null(team.Payment);
            Assert.False(team.IsPaid);
            Assert.Empty(await context.Database.GetPendingMigrationsAsync());

            var payment = team.RegisterPaymentOrder(100m, "ORDER-MIG");
            await context.SaveChangesAsync();
            Assert.Equal(PaymentStatus.Pending, payment.Status);
        }
    }
}
