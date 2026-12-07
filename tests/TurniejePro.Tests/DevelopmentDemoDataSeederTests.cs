using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TurniejePro.Api.Startup;
using TurniejePro.Contracts.Standings;
using TurniejePro.Data;
using TurniejePro.Data.Identity;
using TurniejePro.Domain.Enums;
using TurniejePro.Domain.Scheduling;

namespace TurniejePro.Tests;

/// <summary>
/// Seed danych demo (liga i puchar, drużyny, wyniki) wyłącznie w środowisku Development (KAN-316).
/// </summary>
public class DevelopmentDemoDataSeederTests
{
    private const string SeedEmail = "organizer@example.com";
    private const string SeedPassword = "Organizer123";

    [Fact]
    public async Task Development_WithSeedDemoDataEnabled_SeedsLeagueAndCupWithTeamsAndResults()
    {
        await using var factory = new DemoSeedFactory("Development", seedDemoData: true, SeedPassword);
        using var client = factory.CreateClient();
        using var scope = factory.Services.CreateScope();

        var db = scope.ServiceProvider.GetRequiredService<TurniejeProDbContext>();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var organizer = await userManager.FindByEmailAsync(SeedEmail);
        Assert.NotNull(organizer);

        var tournaments = await db.Tournaments
            .Where(t => t.Id != Guid.Empty)
            .Include(t => t.Teams)
                .ThenInclude(team => team.Players)
            .Include(t => t.Matches)
            .ToListAsync();

        Assert.Equal(2, tournaments.Count);

        var league = Assert.Single(tournaments, t => t.Format == TournamentFormat.League);
        Assert.Equal(TournamentStatus.InProgress, league.Status);
        Assert.Equal(organizer.Id, league.OrganizerId);
        Assert.Equal(4, league.Teams.Count);
        Assert.All(league.Teams, team =>
        {
            Assert.Equal(TeamRegistrationStatus.Accepted, team.Status);
            Assert.Equal(3, team.Players.Count);
        });
        Assert.Equal(6, league.Matches.Count);
        Assert.Equal(4, league.Matches.Count(m => m.Status == MatchStatus.Finished));
        Assert.Equal(2, league.Matches.Count(m => m.Status == MatchStatus.Scheduled));
        Assert.All(league.Matches, m => Assert.NotNull(m.ScheduledAt));

        var standingsResponse = await client.GetAsync($"/api/v1/tournaments/{league.Id}/standings");
        Assert.Equal(HttpStatusCode.OK, standingsResponse.StatusCode);
        var standings = await standingsResponse.Content.ReadFromJsonAsync<StandingsResponse>();
        Assert.NotNull(standings);
        Assert.Equal(4, standings.Rows.Count);
        Assert.Contains(standings.Rows, row => row.Points > 0 && row.Played == 2);

        var cup = Assert.Single(tournaments, t => t.Format == TournamentFormat.Cup);
        Assert.Equal(TournamentStatus.InProgress, cup.Status);
        Assert.Equal(organizer.Id, cup.OrganizerId);
        Assert.Equal(4, cup.Teams.Count);
        Assert.All(cup.Teams, team =>
        {
            Assert.Equal(TeamRegistrationStatus.Accepted, team.Status);
            Assert.Equal(3, team.Players.Count);
        });
        Assert.Equal(3, cup.Matches.Count);
        Assert.Equal(2, cup.Matches.Count(m => m.Round == 1 && m.Status == MatchStatus.Finished));
        var finalMatch = Assert.Single(cup.Matches, m => m.Round == 2);
        Assert.Equal(MatchStatus.Scheduled, finalMatch.Status);
        Assert.NotNull(finalMatch.HomeTeamId);
        Assert.NotNull(finalMatch.AwayTeamId);
    }

    [Fact]
    public async Task Development_WithoutOrganizerPassword_StillSeedsDemoDataWithNullOrganizer()
    {
        await using var factory = new DemoSeedFactory("Development", seedDemoData: true, seedPassword: null);
        using var scope = factory.Services.CreateScope();

        var db = scope.ServiceProvider.GetRequiredService<TurniejeProDbContext>();
        var tournaments = await db.Tournaments.Where(t => t.Id != Guid.Empty).ToListAsync();

        Assert.Equal(2, tournaments.Count);
        Assert.All(tournaments, t => Assert.Null(t.OrganizerId));
    }

    [Fact]
    public async Task Development_WithSeedDemoDataDisabled_DoesNotSeedDemoTournaments()
    {
        await using var factory = new DemoSeedFactory("Development", seedDemoData: false, SeedPassword);
        using var scope = factory.Services.CreateScope();

        var db = scope.ServiceProvider.GetRequiredService<TurniejeProDbContext>();

        Assert.Empty(await db.Tournaments.Where(t => t.Id != Guid.Empty).ToListAsync());
    }

    [Fact]
    public async Task Production_WithSeedDemoDataEnabled_DoesNotSeedDemoTournaments()
    {
        await using var factory = new DemoSeedFactory("Production", seedDemoData: true, SeedPassword);
        using var scope = factory.Services.CreateScope();

        var db = scope.ServiceProvider.GetRequiredService<TurniejeProDbContext>();

        Assert.Empty(await db.Tournaments.Where(t => t.Id != Guid.Empty).ToListAsync());
    }

    [Fact]
    public async Task SeedAsync_CalledTwice_SeedsThenReportsExisting()
    {
        await using var factory = new DemoSeedFactory("Development", seedDemoData: false, seedPassword: null);
        using var scope = factory.Services.CreateScope();

        var db = scope.ServiceProvider.GetRequiredService<TurniejeProDbContext>();
        await db.Tournaments.Where(t => t.Id == Guid.Empty).ExecuteDeleteAsync();

        var scheduleService = scope.ServiceProvider.GetRequiredService<ScheduleService>();
        var matchResultService = scope.ServiceProvider.GetRequiredService<MatchResultService>();
        var options = new DevSeedOptions { SeedDemoData = true };

        var first = await DevelopmentDemoDataSeeder.SeedAsync(db, scheduleService, matchResultService, options, null, NullLogger.Instance);
        var second = await DevelopmentDemoDataSeeder.SeedAsync(db, scheduleService, matchResultService, options, null, NullLogger.Instance);

        Assert.Equal(DemoSeedResult.Seeded, first);
        Assert.Equal(DemoSeedResult.AlreadyExists, second);
        Assert.Equal(2, await db.Tournaments.CountAsync());
    }

    [Fact]
    public async Task SeedAsync_WhenDisabled_ReturnsDisabledAndLeavesDatabaseEmpty()
    {
        await using var factory = new DemoSeedFactory("Development", seedDemoData: false, seedPassword: null);
        using var scope = factory.Services.CreateScope();

        var db = scope.ServiceProvider.GetRequiredService<TurniejeProDbContext>();
        await db.Tournaments.Where(t => t.Id == Guid.Empty).ExecuteDeleteAsync();

        var scheduleService = scope.ServiceProvider.GetRequiredService<ScheduleService>();
        var matchResultService = scope.ServiceProvider.GetRequiredService<MatchResultService>();
        var options = new DevSeedOptions { SeedDemoData = false };

        var result = await DevelopmentDemoDataSeeder.SeedAsync(db, scheduleService, matchResultService, options, null, NullLogger.Instance);

        Assert.Equal(DemoSeedResult.Disabled, result);
        Assert.Empty(await db.Tournaments.ToListAsync());
    }

    [Fact]
    public async Task SeedAsync_NullArguments_Throw()
    {
        await using var factory = new DemoSeedFactory("Development", seedDemoData: false, seedPassword: null);
        using var scope = factory.Services.CreateScope();

        var db = scope.ServiceProvider.GetRequiredService<TurniejeProDbContext>();
        var scheduleService = scope.ServiceProvider.GetRequiredService<ScheduleService>();
        var matchResultService = scope.ServiceProvider.GetRequiredService<MatchResultService>();
        var options = new DevSeedOptions();

        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            DevelopmentDemoDataSeeder.SeedAsync(null!, scheduleService, matchResultService, options, null, NullLogger.Instance));
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            DevelopmentDemoDataSeeder.SeedAsync(db, null!, matchResultService, options, null, NullLogger.Instance));
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            DevelopmentDemoDataSeeder.SeedAsync(db, scheduleService, null!, options, null, NullLogger.Instance));
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            DevelopmentDemoDataSeeder.SeedAsync(db, scheduleService, matchResultService, null!, null, NullLogger.Instance));
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            DevelopmentDemoDataSeeder.SeedAsync(db, scheduleService, matchResultService, options, null, null!));
    }

    private sealed class DemoSeedFactory(string environment, bool seedDemoData, string? seedPassword)
        : CustomWebApplicationFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);

            builder.UseEnvironment(environment);
            builder.UseSetting("DevSeed:OrganizerEmail", SeedEmail);
            builder.UseSetting("DevSeed:OrganizerPassword", seedPassword ?? string.Empty);
            builder.UseSetting("DevSeed:SeedDemoData", seedDemoData ? "true" : "false");
        }
    }
}
