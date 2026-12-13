using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using TurniejePro.Data;
using TurniejePro.Data.Repositories;
using TurniejePro.Domain;
using TurniejePro.Domain.Enums;

namespace TurniejePro.Tests;

/// <summary>
/// Testy trwałości statusu zgłoszenia „Wycofane” (Withdrawn = 4) i spójności modelu EF Core z migracjami (KAN-365).
/// </summary>
public sealed class TeamWithdrawnDbTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<TurniejeProDbContext> _options;

    public TeamWithdrawnDbTests()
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
    public async Task CanPersistAndRetrieveWithdrawnTeamStatus()
    {
        var tournament = new Tournament("Turniej Testowy", "football", TournamentFormat.League, DateTimeOffset.UtcNow.AddDays(5), 8);
        var team = new Team("Wycofana Drużyna", tournament.Id);
        team.Withdraw();

        await using (var context = new TurniejeProDbContext(_options))
        {
            context.Tournaments.Add(tournament);
            context.Teams.Add(team);
            await context.SaveChangesAsync();
        }

        await using (var context = new TurniejeProDbContext(_options))
        {
            var saved = await context.Teams.SingleOrDefaultAsync(t => t.Id == team.Id);

            Assert.NotNull(saved);
            Assert.Equal(TeamRegistrationStatus.Withdrawn, saved.Status);
            Assert.Equal(4, (int)saved.Status);
        }
    }

    [Fact]
    public async Task TeamRepository_GetByStatusAsync_And_ExistsByName_HandleWithdrawnStatus()
    {
        var tournament = new Tournament("Turniej Statusów", "football", TournamentFormat.League, DateTimeOffset.UtcNow.AddDays(5), 8);
        var pending = new Team("Oczekująca", tournament.Id);
        var withdrawn = new Team("Wycofana", tournament.Id);
        withdrawn.Withdraw();

        await using (var context = new TurniejeProDbContext(_options))
        {
            context.Tournaments.Add(tournament);
            context.Teams.AddRange(pending, withdrawn);
            await context.SaveChangesAsync();
        }

        await using (var context = new TurniejeProDbContext(_options))
        {
            var repository = new TeamRepository(context);

            var withdrawnTeams = await repository.GetByStatusAsync(tournament.Id, TeamRegistrationStatus.Withdrawn);

            var item = Assert.Single(withdrawnTeams);
            Assert.Equal(withdrawn.Id, item.Id);
            Assert.True(await repository.ExistsByNameInTournamentAsync(tournament.Id, "Oczekująca"));
            Assert.False(await repository.ExistsByNameInTournamentAsync(tournament.Id, "Wycofana"));
        }
    }

    [Fact]
    public async Task Migrations_SupportWithdrawnStatus_WithNoPendingModelChanges()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<TurniejeProDbContext>()
            .UseSqlite(connection)
            .Options;

        var tournament = new Tournament("Turniej Migracji", "chess", TournamentFormat.Cup, DateTimeOffset.UtcNow.AddDays(5), 8);
        var team = new Team("Wycofani", tournament.Id);
        team.Withdraw();

        await using (var context = new TurniejeProDbContext(options))
        {
            var migrator = context.Database.GetService<IMigrator>();
            await migrator.MigrateAsync();
            Assert.Empty(await context.Database.GetPendingMigrationsAsync());

            context.Tournaments.Add(tournament);
            context.Teams.Add(team);
            await context.SaveChangesAsync();
        }

        await using (var context = new TurniejeProDbContext(options))
        {
            var saved = await context.Teams.SingleAsync(t => t.Id == team.Id);
            Assert.Equal(TeamRegistrationStatus.Withdrawn, saved.Status);
        }
    }
}
