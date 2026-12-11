using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using TurniejePro.Contracts.Teams;
using TurniejePro.Domain;

namespace TurniejePro.Tests;

// KAN-348 / FE-17.1: e-mail kontaktowy i ID kapitana są publiczne w API, więc zwracamy je tylko organizatorowi, adminowi i kapitanowi drużyny
public class TeamContactVisibilityIntegrationTests(CustomWebApplicationFactory factory) : PaymentIntegrationTestsBase(factory)
{
    private const string ContactEmail = "kapitan@example.com";

    [Fact]
    public async Task GetTeam_Anonymous_HidesContactEmailAndCaptainId()
    {
        var (_, teamId) = await SetupAsync(entryFee: 0m);
        UseToken(null);

        var team = await Client.GetFromJsonAsync<TeamResponse>($"/api/v1/teams/{teamId}");

        Assert.NotNull(team);
        Assert.Null(team!.ContactEmail);
        Assert.Null(team.CaptainId);
    }

    [Fact]
    public async Task GetTeam_LoggedInStranger_HidesContactEmailAndCaptainId()
    {
        var (_, teamId) = await SetupAsync(entryFee: 0m);
        AuthenticateAs(Guid.NewGuid());

        var team = await Client.GetFromJsonAsync<TeamResponse>($"/api/v1/teams/{teamId}");

        Assert.Null(team!.ContactEmail);
        Assert.Null(team.CaptainId);
    }

    [Fact]
    public async Task GetTeam_Captain_SeesContactEmailAndCaptainId()
    {
        var (_, teamId) = await SetupAsync(entryFee: 0m);
        AuthenticateAs(CaptainId);

        var team = await Client.GetFromJsonAsync<TeamResponse>($"/api/v1/teams/{teamId}");

        Assert.Equal(ContactEmail, team!.ContactEmail);
        Assert.Equal(CaptainId, team.CaptainId);
    }

    [Fact]
    public async Task GetTeam_Organizer_SeesContactEmailAndCaptainId()
    {
        var (_, teamId) = await SetupAsync(entryFee: 0m);
        AuthenticateAs(OrganizerId);

        var team = await Client.GetFromJsonAsync<TeamResponse>($"/api/v1/teams/{teamId}");

        Assert.Equal(ContactEmail, team!.ContactEmail);
        Assert.Equal(CaptainId, team.CaptainId);
    }

    [Fact]
    public async Task GetTeam_Admin_SeesContactEmailAndCaptainId()
    {
        var (_, teamId) = await SetupAsync(entryFee: 0m);
        UseToken(AdminToken());

        var team = await Client.GetFromJsonAsync<TeamResponse>($"/api/v1/teams/{teamId}");

        Assert.Equal(ContactEmail, team!.ContactEmail);
        Assert.Equal(CaptainId, team.CaptainId);
    }

    [Fact]
    public async Task GetTeamsOfTournament_Anonymous_HidesContactEmailAndCaptainId()
    {
        var (tournamentId, _) = await SetupAsync(entryFee: 0m);
        UseToken(null);

        var teams = await Client.GetFromJsonAsync<List<TeamResponse>>($"/api/v1/teams/tournament/{tournamentId}");

        Assert.NotEmpty(teams!);
        Assert.All(teams!, team =>
        {
            Assert.Null(team.ContactEmail);
            Assert.Null(team.CaptainId);
        });
    }

    [Fact]
    public async Task GetTeamsOfTournament_Organizer_SeesContactEmailAndCaptainId()
    {
        var (tournamentId, _) = await SetupAsync(entryFee: 0m);
        AuthenticateAs(OrganizerId);

        var teams = await Client.GetFromJsonAsync<List<TeamResponse>>($"/api/v1/teams/tournament/{tournamentId}");

        Assert.Contains(teams!, team => team.ContactEmail == ContactEmail && team.CaptainId == CaptainId);
    }

    [Fact]
    public async Task GetTeamsOfTournament_CaptainSeesOwnTeamButNotOthers()
    {
        var (tournamentId, _) = await SetupAsync(entryFee: 0m);
        // Kapitan drugiej drużyny nie powinien widzieć e-maila pierwszej
        var otherCaptain = Guid.NewGuid();
        AuthenticateAs(otherCaptain);
        var created = await Client.PostAsJsonAsync("/api/v1/teams", new CreateTeamRequest(
            TournamentId: tournamentId,
            Name: $"Inna {Guid.NewGuid():N}"[..10],
            ContactEmail: "inna@example.com",
            Players: TeamTestData.OnePlayer()));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var otherTeam = await created.Content.ReadFromJsonAsync<TeamResponse>();

        var teams = await Client.GetFromJsonAsync<List<TeamResponse>>($"/api/v1/teams/tournament/{tournamentId}");

        var own = teams!.Single(t => t.Id == otherTeam!.Id);
        Assert.Equal("inna@example.com", own.ContactEmail);
        Assert.Equal(otherCaptain, own.CaptainId);

        var foreign = teams!.Single(t => t.Id != otherTeam!.Id);
        Assert.Null(foreign.ContactEmail);
        Assert.Null(foreign.CaptainId);
    }

    [Fact]
    public async Task GetTeamsOfTournament_LoggedInStranger_HidesContactEmailAndCaptainId()
    {
        var (tournamentId, _) = await SetupAsync(entryFee: 0m);
        AuthenticateAs(Guid.NewGuid());

        var teams = await Client.GetFromJsonAsync<List<TeamResponse>>($"/api/v1/teams/tournament/{tournamentId}");

        Assert.NotEmpty(teams!);
        Assert.All(teams!, team =>
        {
            Assert.Null(team.ContactEmail);
            Assert.Null(team.CaptainId);
        });
    }

    [Fact]
    public async Task GetTeamsOfTournament_Admin_SeesContactEmailAndCaptainId()
    {
        var (tournamentId, _) = await SetupAsync(entryFee: 0m);
        UseToken(AdminToken());

        var teams = await Client.GetFromJsonAsync<List<TeamResponse>>($"/api/v1/teams/tournament/{tournamentId}");

        Assert.Contains(teams!, team => team.ContactEmail == ContactEmail && team.CaptainId == CaptainId);
    }

    [Fact]
    public async Task GetTeam_AnonymousJson_DoesNotContainEmailAnywhere()
    {
        var (_, teamId) = await SetupAsync(entryFee: 0m);
        UseToken(null);

        var json = await Client.GetStringAsync($"/api/v1/teams/{teamId}");

        Assert.DoesNotContain(ContactEmail, json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(CaptainId.ToString(), json, StringComparison.OrdinalIgnoreCase);
    }
}
