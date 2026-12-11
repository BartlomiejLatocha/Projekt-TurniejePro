using System.Net;
using System.Net.Http.Headers;
using System.Text;
using TurniejePro.Blazor.Services;
using TurniejePro.Contracts.Payments;
using TurniejePro.Contracts.Teams;
using TurniejePro.Contracts.Tournaments;

namespace TurniejePro.Blazor.Tests;

// KAN-367: przycisk „Wycofaj zgłoszenie” w „Moje drużyny” i wywołanie endpointu wycofania.
public class TeamWithdrawalTests
{
    [Theory]
    [InlineData(TeamRegistrationStatus.Pending, TournamentStatus.Draft, true)]
    [InlineData(TeamRegistrationStatus.Pending, TournamentStatus.RegistrationOpen, true)]
    [InlineData(TeamRegistrationStatus.Accepted, TournamentStatus.RegistrationOpen, true)]
    [InlineData(TeamRegistrationStatus.Accepted, TournamentStatus.InProgress, false)]
    [InlineData(TeamRegistrationStatus.Pending, TournamentStatus.InProgress, false)]
    [InlineData(TeamRegistrationStatus.Pending, TournamentStatus.Finished, false)]
    [InlineData(TeamRegistrationStatus.Rejected, TournamentStatus.Draft, false)]
    [InlineData(TeamRegistrationStatus.Withdrawn, TournamentStatus.Draft, false)]
    public void CanWithdraw_OnlyPendingOrAcceptedBeforeStart(TeamRegistrationStatus status, TournamentStatus tournament, bool expected)
    {
        Assert.Equal(expected, TeamWithdrawalRules.CanWithdraw(status, tournament));
    }

    [Fact]
    public void RefundNotice_PaidTeam_NamesAmountAndPayPal()
    {
        var notice = TeamWithdrawalRules.RefundNotice(TeamPaymentStatus.Paid, 20m);

        Assert.Equal($"Opłacone wpisowe ({20m:0.00} zł) zostanie zwrócone przez PayPal.", notice);
    }

    [Theory]
    [InlineData(TeamPaymentStatus.Unpaid)]
    [InlineData(TeamPaymentStatus.NotRequired)]
    public void RefundNotice_UnpaidTeam_SaysNothingIsReturned(TeamPaymentStatus status)
    {
        Assert.Equal("Wpisowe nie zostało opłacone, więc nic nie zostanie zwrócone.", TeamWithdrawalRules.RefundNotice(status, 0m));
    }

    [Fact]
    public async Task WithdrawTeamAsync_SendsPatchToWithdrawEndpointWithBearerToken()
    {
        var teamId = Guid.NewGuid();
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        var client = new TeamApiClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") });

        await client.WithdrawTeamAsync(teamId, "token-123");

        var call = Assert.Single(handler.Calls);
        Assert.Equal(HttpMethod.Patch, call.Method);
        Assert.Equal($"/api/v1/teams/{teamId}/withdraw", call.Path);
        Assert.Equal("Bearer", call.Authorization?.Scheme);
        Assert.Equal("token-123", call.Authorization?.Parameter);
    }

    [Fact]
    public async Task WithdrawTeamAsync_BadRequest_ReturnsProblemDetail()
    {
        var handler = new StubHandler(_ => Problem(HttpStatusCode.BadRequest, "Nie można wycofać zgłoszenia w rozpoczętym turnieju."));
        var client = new TeamApiClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") });

        var result = await client.WithdrawTeamAsync(Guid.NewGuid(), "token");

        Assert.Null(result.Team);
        Assert.Equal("Nie można wycofać zgłoszenia w rozpoczętym turnieju.", result.ErrorMessage);
    }

    [Fact]
    public async Task WithdrawTeamAsync_Forbidden_ReturnsPermissionMessage()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden));
        var client = new TeamApiClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") });

        var result = await client.WithdrawTeamAsync(Guid.NewGuid(), "token");

        Assert.Equal("Brak uprawnień do wykonania tej operacji.", result.ErrorMessage);
    }

    private static HttpResponseMessage Problem(HttpStatusCode status, string detail) =>
        new(status)
        {
            Content = new StringContent($"{{\"title\":\"Operacja niedozwolona\",\"detail\":\"{detail}\"}}", Encoding.UTF8, "application/problem+json")
        };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Call> Calls { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls.Add(new Call(request.Method, request.RequestUri!.AbsolutePath, request.Headers.Authorization));
            return Task.FromResult(respond(request));
        }

        public sealed record Call(HttpMethod Method, string Path, AuthenticationHeaderValue? Authorization);
    }
}
