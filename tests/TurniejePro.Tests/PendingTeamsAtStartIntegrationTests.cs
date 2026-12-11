using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TurniejePro.Contracts.Tournaments;
using TurniejePro.Domain;
using PaymentStatus = TurniejePro.Domain.Enums.PaymentStatus;
using TeamRegistrationStatus = TurniejePro.Domain.Enums.TeamRegistrationStatus;

namespace TurniejePro.Tests;

/// <summary>
/// KAN-346: start turnieju (wygenerowanie terminarza albo ręczny start) zamyka rozpatrywanie zgłoszeń, więc jest
/// zablokowany, dopóki są oczekujące zgłoszenia. Inaczej opłacona drużyna zostałaby bez miejsca i bez zwrotu.
/// </summary>
public class PendingTeamsAtStartIntegrationTests(CustomWebApplicationFactory factory) : PaymentIntegrationTestsBase(factory)
{
    [Fact]
    public async Task GenerateSchedule_WithPaidPendingTeam_Returns400_CountsPaid_AndChangesNothing()
    {
        var (tournamentId, pending) = await TournamentWithTwoAcceptedAndPaidPendingAsync();

        var response = await GenerateAsync(tournamentId);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.Contains("zgłoszenia czekające na decyzję: 1 (w tym opłaconych: 1)", problem!.Detail, StringComparison.Ordinal);
        Assert.Equal(TournamentStatus.RegistrationOpen, (await GetTournamentAsync(tournamentId)).Status);
        Assert.Equal(TeamRegistrationStatus.Pending, await QueryAsync(db => db.Teams.Where(t => t.Id == pending).Select(t => t.Status).SingleAsync()));
        Assert.Equal(0, await QueryAsync(db => db.Matches.CountAsync(m => m.TournamentId == tournamentId)));
    }

    [Fact]
    public async Task RejectingPaidPendingTeam_RefundsIt_AndThenScheduleCanBeGenerated()
    {
        var (tournamentId, pending) = await TournamentWithTwoAcceptedAndPaidPendingAsync();

        AuthenticateAs(OrganizerId);
        Assert.Equal(HttpStatusCode.OK, (await Client.PatchAsync($"/api/v1/teams/{pending}/reject", null)).StatusCode);
        var response = await GenerateAsync(tournamentId);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(TournamentStatus.InProgress, (await GetTournamentAsync(tournamentId)).Status);
        Assert.Equal(PaymentStatus.Refunded, await PaidPaymentStatusAsync(pending));
        // DoD: po starcie żadna opłacona drużyna nie czeka na decyzję
        Assert.False(await QueryAsync(db => db.Teams.AnyAsync(t =>
            t.TournamentId == tournamentId && t.Status == TeamRegistrationStatus.Pending
            && t.Payments.Any(p => p.Status == PaymentStatus.Completed))));
    }

    [Fact]
    public async Task AcceptingPaidPendingTeam_LetsItIntoTheSchedule()
    {
        var (tournamentId, pending) = await TournamentWithTwoAcceptedAndPaidPendingAsync();

        AuthenticateAs(OrganizerId);
        Assert.Equal(HttpStatusCode.OK, (await Client.PatchAsync($"/api/v1/teams/{pending}/accept", null)).StatusCode);
        var response = await GenerateAsync(tournamentId);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.True(await QueryAsync(db => db.Matches.AnyAsync(m => m.HomeTeamId == pending || m.AwayTeamId == pending)));
        Assert.Equal(PaymentStatus.Completed, await PaidPaymentStatusAsync(pending));
    }

    [Fact]
    public async Task ManualStart_WithScheduleAndPendingTeam_Returns400_AndTournamentStaysInRegistration()
    {
        var (tournamentId, _) = await TournamentWithTwoAcceptedAndPaidPendingAsync();
        // Terminarz sprzed blokady (np. wygenerowany wcześniej) w turnieju, który wciąż ma zapisy
        await ChangeAsync(db =>
        {
            var accepted = db.Teams.Where(t => t.TournamentId == tournamentId && t.Status == TeamRegistrationStatus.Accepted)
                .Select(t => t.Id).ToList();
            db.Matches.Add(new Match(tournamentId, 1, 1, accepted[0], accepted[1]));
        });

        AuthenticateAs(OrganizerId);
        var response = await Client.PatchAsync($"/api/v1/tournaments/{tournamentId}/start", null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.Contains("w tym opłaconych: 1", problem!.Detail, StringComparison.Ordinal);
        Assert.Equal(TournamentStatus.RegistrationOpen, (await GetTournamentAsync(tournamentId)).Status);
    }

    [Fact]
    public async Task GenerateSchedule_WithUnpaidPendingTeam_IsAlsoBlocked()
    {
        var (tournamentId, _) = await TournamentWithTwoAcceptedAndPaidPendingAsync(payPending: false);

        var response = await GenerateAsync(tournamentId);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.Contains("(w tym opłaconych: 0)", problem!.Detail, StringComparison.Ordinal);
    }

    private async Task<(Guid TournamentId, Guid PendingTeamId)> TournamentWithTwoAcceptedAndPaidPendingAsync(bool payPending = true)
    {
        var (tournamentId, first) = await SetupAsync(entryFee: 20m);
        await PayAsync(first, CaptainId);
        var (second, secondCaptain) = await AddTeamAsync(tournamentId);
        await PayAsync(second, secondCaptain);
        var (pending, pendingCaptain) = await AddTeamAsync(tournamentId);
        if (payPending)
        {
            await PayAsync(pending, pendingCaptain);
        }

        AuthenticateAs(OrganizerId);
        Assert.Equal(HttpStatusCode.OK, (await Client.PatchAsync($"/api/v1/tournaments/{tournamentId}/open-registration", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Client.PatchAsync($"/api/v1/teams/{first}/accept", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Client.PatchAsync($"/api/v1/teams/{second}/accept", null)).StatusCode);
        return (tournamentId, pending);
    }

    private async Task<HttpResponseMessage> GenerateAsync(Guid tournamentId)
    {
        AuthenticateAs(OrganizerId);
        return await Client.PostAsync($"/api/v1/tournaments/{tournamentId}/schedule", null);
    }

    private async Task<TournamentDetailsResponse> GetTournamentAsync(Guid tournamentId) =>
        (await Client.GetFromJsonAsync<TournamentDetailsResponse>($"/api/v1/tournaments/{tournamentId}"))!;

    private Task<PaymentStatus> PaidPaymentStatusAsync(Guid teamId) =>
        QueryAsync(db => db.Payments.Where(p => p.TeamId == teamId && p.Status != PaymentStatus.Created)
            .Select(p => p.Status).SingleAsync());
}
