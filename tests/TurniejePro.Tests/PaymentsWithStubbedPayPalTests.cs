using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TurniejePro.Contracts.Payments;
using TurniejePro.Contracts.Teams;
using PaymentStatus = TurniejePro.Domain.Enums.PaymentStatus;

namespace TurniejePro.Tests;

/// <summary>
/// Płatności przez całe API z prawdziwym <c>PayPalClient</c>, któremu zamiast internetu podstawiono atrapę serwera
/// PayPala (<see cref="PayPalSandboxStub"/>, KAN-309). Tryb <c>Fake</c> sprawdza logikę, a te testy dodatkowo to,
/// co dzieje się na styku z PayPalem: jakie żądania wychodzą (kwota z bazy, identyfikatory, klucz idempotencji,
/// dane aplikacji), jak serwer reaguje na odpowiedzi PayPala (odmowa, awaria, inna kwota niż zamówiona, token,
/// który wygasł) i że błąd operatora kończy się <c>502</c> bez zmiany stanu i bez wycieku szczegółów.
/// </summary>
public class PaymentsWithStubbedPayPalTests : PaymentIntegrationTestsBase, IClassFixture<PayPalStubFactory>
{
    /// <summary>Tekst, który PayPal wkłada do swoich błędów, a który nigdy nie może trafić do odpowiedzi API.</summary>
    private const string TechnicalDetail = "DEBUG-ID-9f3a1c-nie-dla-uzytkownika";

    private readonly PayPalSandboxStub _paypal;

    public PaymentsWithStubbedPayPalTests(PayPalStubFactory factory)
        : base(factory)
    {
        factory.Reset();
        _paypal = factory.Stub;
    }

    // --- Cała droga: zamówienie → zatwierdzenie → capture → akceptacja ---

    [Fact]
    public async Task Payment_FromOrderToAcceptance_SendsServerSideAmountAndConfirmsAtPayPal()
    {
        var (_, teamId) = await SetupAsync(entryFee: 50m);
        AuthenticateAs(OrganizerId);
        Assert.Equal(HttpStatusCode.Conflict, (await Client.PatchAsync($"/api/v1/teams/{teamId}/accept", null)).StatusCode);

        var orderId = await CreateOrderAsync(teamId);

        var payment = await QueryAsync(db => db.Payments.SingleAsync(p => p.TeamId == teamId));
        Assert.Equal((PaymentStatus.Created, orderId), (payment.Status, payment.PayPalOrderId));
        var create = Assert.Single(_paypal.Requests, r => r.Method == "POST" && r.Path == "v2/checkout/orders");
        var unit = JsonNode.Parse(create.Body!)!["purchase_units"]![0]!;
        Assert.Equal("50.00", (string?)unit["amount"]!["value"]);
        Assert.Equal("PLN", (string?)unit["amount"]!["currency_code"]);
        Assert.Equal(teamId.ToString(), (string?)unit["custom_id"]);
        Assert.Equal(payment.Id.ToString(), (string?)unit["invoice_id"]);
        Assert.Equal(payment.Id.ToString(), create.Headers["PayPal-Request-Id"]);

        // Kupujący zatwierdza zamówienie w okienku PayPal, a przeglądarka woła capture z orderId
        _paypal.Approve(orderId);
        var captured = await CaptureAsync(teamId, orderId);

        Assert.Equal(HttpStatusCode.OK, captured.StatusCode);
        var state = await captured.Content.ReadFromJsonAsync<TeamPaymentResponse>();
        Assert.Equal((TeamPaymentStatus.Paid, 50m, "PLN"), (state!.Status, state.Amount, state.Currency));
        var saved = await QueryAsync(db => db.Payments.SingleAsync(p => p.TeamId == teamId));
        Assert.Equal((PaymentStatus.Completed, _paypal.CaptureIdOf(orderId)), (saved.Status, saved.PayPalCaptureId));
        Assert.Equal(1, _paypal.CaptureCount);

        AuthenticateAs(OrganizerId);
        var accepted = await Client.PatchAsync($"/api/v1/teams/{teamId}/accept", null);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        var team = await accepted.Content.ReadFromJsonAsync<TeamResponse>();
        Assert.Equal((TeamRegistrationStatus.Accepted, TeamPaymentStatus.Paid), (team!.Status, team.PaymentStatus));

        AssertOnlySandboxTrafficWithAppCredentials();
    }

    [Fact]
    public async Task RejectingPaidTeam_RefundsFullAmountAtPayPal()
    {
        var (_, teamId) = await SetupAsync(entryFee: 50m);
        var orderId = await PayAsync(teamId);
        var payment = await QueryAsync(db => db.Payments.SingleAsync(p => p.TeamId == teamId));

        var response = await RejectAsync(teamId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var team = await response.Content.ReadFromJsonAsync<TeamResponse>();
        Assert.Equal((TeamRegistrationStatus.Rejected, TeamPaymentStatus.Refunded), (team!.Status, team.PaymentStatus));

        var refund = Assert.Single(_paypal.Requests, r => r.Path.EndsWith("/refund", StringComparison.Ordinal));
        Assert.Equal($"v2/payments/captures/{_paypal.CaptureIdOf(orderId)}/refund", refund.Path);
        var body = JsonNode.Parse(refund.Body!)!;
        Assert.Equal(("50.00", "PLN"), ((string?)body["amount"]!["value"], (string?)body["amount"]!["currency_code"]));
        Assert.Equal(payment.Id.ToString(), refund.Headers["PayPal-Request-Id"]);

        var saved = await QueryAsync(db => db.Payments.SingleAsync(p => p.TeamId == teamId));
        Assert.Equal(PaymentStatus.Refunded, saved.Status);
        Assert.StartsWith("STUB-REFUND-", saved.PayPalRefundId, StringComparison.Ordinal);
        Assert.Equal(1, _paypal.RefundCount);
    }

    [Fact]
    public async Task EpicScenario_TwoPaidTeams_OneAccepted_OtherRejectedAndRefunded()
    {
        // Scenariusz ręcznego testu z docs/payments.md (kroki 2-5) na atrapie serwera PayPala
        var (tournamentId, firstTeamId) = await SetupAsync(entryFee: 50m);
        var secondCaptainId = Guid.NewGuid();
        var secondTeamId = await RegisterTeamAsync(tournamentId, secondCaptainId);

        await PayAsync(firstTeamId);
        await PayAsync(secondTeamId, secondCaptainId);
        AuthenticateAs(OrganizerId);
        Assert.Equal(HttpStatusCode.OK, (await Client.PatchAsync($"/api/v1/teams/{firstTeamId}/accept", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Client.PatchAsync($"/api/v1/teams/{secondTeamId}/reject", null)).StatusCode);

        var teams = await Client.GetFromJsonAsync<List<TeamResponse>>($"/api/v1/teams/tournament/{tournamentId}");
        Assert.Equal(
            new[] { (TeamRegistrationStatus.Accepted, TeamPaymentStatus.Paid), (TeamRegistrationStatus.Rejected, TeamPaymentStatus.Refunded) },
            teams!.OrderBy(t => t.Id == firstTeamId ? 0 : 1).Select(t => (t.Status, t.PaymentStatus)).ToArray());
        Assert.Equal((2, 1), (_paypal.CaptureCount, _paypal.RefundCount));
    }

    // --- Capture: PayPal nie zatwierdził, zmienił dane albo już pobrał ---

    [Fact]
    public async Task Capture_BeforeBuyerApproves_Gets502_PaymentStaysCreated_AndCanBeRetried()
    {
        var (_, teamId) = await SetupAsync(entryFee: 50m);
        var orderId = await CreateOrderAsync(teamId);

        var problem = await PostExpectingAsync(CaptureUrl(teamId), new CapturePaymentRequest(orderId), HttpStatusCode.BadGateway);

        Assert.Equal("Płatność nie została zatwierdzona w okienku PayPal.", problem.Detail);
        Assert.Equal(PaymentStatus.Created, (await QueryAsync(db => db.Payments.SingleAsync(p => p.TeamId == teamId))).Status);
        AuthenticateAs(CaptainId);
        Assert.Equal(TeamPaymentStatus.Unpaid, (await Client.GetFromJsonAsync<TeamPaymentResponse>(PaymentUrl(teamId)))!.Status);

        _paypal.Approve(orderId);
        var retry = await CaptureAsync(teamId, orderId);

        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal(TeamPaymentStatus.Paid, (await retry.Content.ReadFromJsonAsync<TeamPaymentResponse>())!.Status);
    }

    [Theory]
    [InlineData("DECLINED", null, null, false)]
    [InlineData("PENDING", null, null, false)]
    [InlineData(null, "1.00", null, false)]
    [InlineData(null, null, "EUR", false)]
    [InlineData(null, null, null, true)]
    public async Task Capture_WhenPayPalReportsSomethingElseThanOrdered_Gets400_AndPaymentFails(string? status, string? amount, string? currency, bool otherTeam)
    {
        var (_, teamId) = await SetupAsync(entryFee: 50m);
        var orderId = await CreateOrderAsync(teamId);
        _paypal.Approve(orderId);
        _paypal.Tamper(orderId, status, amount, currency, customId: otherTeam ? Guid.NewGuid().ToString() : null);

        var response = await CaptureAsync(teamId, orderId);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.Contains("PayPal nie potwierdził płatności", problem!.Detail, StringComparison.Ordinal);
        var saved = await QueryAsync(db => db.Payments.SingleAsync(p => p.TeamId == teamId));
        Assert.Equal((PaymentStatus.Failed, (string?)null), (saved.Status, saved.PayPalCaptureId));
        AuthenticateAs(CaptainId);
        Assert.Equal(TeamPaymentStatus.Unpaid, (await Client.GetFromJsonAsync<TeamPaymentResponse>(PaymentUrl(teamId)))!.Status);
    }

    [Fact]
    public async Task Capture_Twice_ChargesOnlyOnce_AndSecondCallDoesNotTouchPayPal()
    {
        var (_, teamId) = await SetupAsync(entryFee: 50m);
        var orderId = await CreateOrderAsync(teamId);
        _paypal.Approve(orderId);
        var first = await (await CaptureAsync(teamId, orderId)).Content.ReadFromJsonAsync<TeamPaymentResponse>();

        var second = await CaptureAsync(teamId, orderId);

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(first, await second.Content.ReadFromJsonAsync<TeamPaymentResponse>());
        Assert.Single(_paypal.Requests, r => r.Path.EndsWith("/capture", StringComparison.Ordinal));
        Assert.Equal(1, _paypal.CaptureCount);
    }

    [Fact]
    public async Task Capture_WhenPayPalAlreadyTookTheMoneyButWeDidNotSaveIt_RecoversToPaid()
    {
        // Serwer padł po pobraniu pieniędzy, a przed zapisem w bazie: ponowne kliknięcie ma domknąć płatność, nie pobierać drugi raz
        var (_, teamId) = await SetupAsync(entryFee: 50m);
        var orderId = await CreateOrderAsync(teamId);
        var captureId = _paypal.CaptureBehindOurBack(orderId);

        var response = await CaptureAsync(teamId, orderId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(TeamPaymentStatus.Paid, (await response.Content.ReadFromJsonAsync<TeamPaymentResponse>())!.Status);
        var saved = await QueryAsync(db => db.Payments.SingleAsync(p => p.TeamId == teamId));
        Assert.Equal((PaymentStatus.Completed, captureId), (saved.Status, saved.PayPalCaptureId));
        Assert.Equal(1, _paypal.CaptureCount);
        Assert.Contains(_paypal.Requests, r => r.Method == "GET" && r.Path == $"v2/checkout/orders/{orderId}");
    }

    // --- Awarie PayPala ---

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.BadRequest)]
    public async Task CreateOrder_WhenPayPalFails_Gets502_SavesNoPayment_AndHidesTechnicalDetails(HttpStatusCode status)
    {
        var (_, teamId) = await SetupAsync(entryFee: 50m);
        _paypal.RespondNext("POST", path => path == "v2/checkout/orders", status, $$"""{"name":"SERVER_ERROR","message":"{{TechnicalDetail}}","debug_id":"{{TechnicalDetail}}"}""");
        AuthenticateAs(CaptainId);

        var response = await Client.PostAsync(OrderUrl(teamId), null);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        AssertNothingTechnicalLeaked(await response.Content.ReadAsStringAsync());
        Assert.Equal(0, await CountPaymentsAsync(teamId));
    }

    [Fact]
    public async Task CreateOrder_WhenPayPalIsUnreachable_Gets502WithFriendlyMessage()
    {
        var (_, teamId) = await SetupAsync(entryFee: 50m);
        _paypal.FailNext("POST", path => path == "v2/checkout/orders", new HttpRequestException(TechnicalDetail));
        AuthenticateAs(CaptainId);

        var problem = await PostExpectingAsync(teamId, HttpStatusCode.BadGateway);

        Assert.Equal("Płatność chwilowo niedostępna", problem.Title);
        Assert.Equal("Nie udało się połączyć z PayPalem. Spróbuj ponownie za chwilę.", problem.Detail);
        Assert.Equal(0, await CountPaymentsAsync(teamId));
    }

    [Fact]
    public async Task Capture_WhenTokenExpiredAtPayPal_Gets502_AndNextAttemptUsesNewToken()
    {
        var (_, teamId) = await SetupAsync(entryFee: 50m);
        var orderId = await CreateOrderAsync(teamId);
        _paypal.Approve(orderId);
        _paypal.RespondNext("POST", path => path.EndsWith("/capture", StringComparison.Ordinal), HttpStatusCode.Unauthorized, """{"name":"AUTHENTICATION_FAILURE"}""");

        var first = await CaptureAsync(teamId, orderId);
        var second = await CaptureAsync(teamId, orderId);

        Assert.Equal(HttpStatusCode.BadGateway, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var captures = _paypal.Requests.Where(r => r.Path.EndsWith("/capture", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, captures.Count);
        Assert.NotEqual(captures[0].Authorization, captures[1].Authorization);
        Assert.Equal(2, _paypal.Requests.Count(r => r.Path == "v1/oauth2/token"));
    }

    [Fact]
    public async Task Reject_WhenRefundFails_Gets502_AndRetryRefundsOnceWithTheSameIdempotencyKey()
    {
        var (_, teamId) = await SetupAsync(entryFee: 50m);
        await PayAsync(teamId);
        _paypal.RespondNext("POST", path => path.EndsWith("/refund", StringComparison.Ordinal), HttpStatusCode.InternalServerError, $$"""{"message":"{{TechnicalDetail}}"}""");

        var failed = await RejectAsync(teamId);

        Assert.Equal(HttpStatusCode.BadGateway, failed.StatusCode);
        AssertNothingTechnicalLeaked(await failed.Content.ReadAsStringAsync());
        var unchanged = await Client.GetFromJsonAsync<TeamResponse>($"/api/v1/teams/{teamId}");
        Assert.Equal((TeamRegistrationStatus.Pending, TeamPaymentStatus.Paid), (unchanged!.Status, unchanged.PaymentStatus));

        var retry = await RejectAsync(teamId);

        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal(TeamPaymentStatus.Refunded, (await retry.Content.ReadFromJsonAsync<TeamResponse>())!.PaymentStatus);
        var refunds = _paypal.Requests.Where(r => r.Path.EndsWith("/refund", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, refunds.Count);
        Assert.Equal(refunds[0].Headers["PayPal-Request-Id"], refunds[1].Headers["PayPal-Request-Id"]);
        Assert.Equal(1, _paypal.RefundCount);
    }

    // --- Pomocnicze ---

    /// <summary>Kapitan tworzy zamówienie, kupujący je zatwierdza, przeglądarka woła capture. Zwraca identyfikator zamówienia.</summary>
    private async Task<string> PayAsync(Guid teamId, Guid? captainId = null)
    {
        var captain = captainId ?? CaptainId;
        AuthenticateAs(captain);
        var order = await Client.PostAsync(OrderUrl(teamId), null);
        Assert.Equal(HttpStatusCode.OK, order.StatusCode);
        var orderId = (await order.Content.ReadFromJsonAsync<PaymentOrderResponse>())!.OrderId;

        _paypal.Approve(orderId);
        var capture = await Client.PostAsJsonAsync(CaptureUrl(teamId), new CapturePaymentRequest(orderId));
        Assert.Equal(HttpStatusCode.OK, capture.StatusCode);

        return orderId;
    }

    private async Task<Guid> RegisterTeamAsync(Guid tournamentId, Guid captainId)
    {
        AuthenticateAs(captainId);
        var response = await Client.PostAsJsonAsync("/api/v1/teams", new CreateTeamRequest(
            TournamentId: tournamentId,
            Name: $"Sokoły {Guid.NewGuid():N}"[..12],
            ContactEmail: "drugi@example.com",
            Players: TeamTestData.OnePlayer()));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        return (await response.Content.ReadFromJsonAsync<TeamResponse>())!.Id;
    }

    private async Task<HttpResponseMessage> RejectAsync(Guid teamId)
    {
        AuthenticateAs(OrganizerId);
        return await Client.PatchAsync($"/api/v1/teams/{teamId}/reject", null);
    }

    /// <summary>Każde żądanie poszło do sandboxa PayPala po https, a token pobrano danymi aplikacji z konfiguracji.</summary>
    private void AssertOnlySandboxTrafficWithAppCredentials()
    {
        var requests = _paypal.Requests;
        Assert.NotEmpty(requests);
        Assert.All(requests, request => Assert.Equal(("https", "api-m.sandbox.paypal.com"), (request.Scheme, request.Host)));

        var token = Assert.Single(requests, r => r.Path == "v1/oauth2/token");
        Assert.Equal(
            "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{PayPalStubFactory.ClientId}:{PayPalStubFactory.Secret}")),
            token.Authorization);
    }

    private static void AssertNothingTechnicalLeaked(string responseBody)
    {
        Assert.DoesNotContain(TechnicalDetail, responseBody, StringComparison.Ordinal);
        Assert.DoesNotContain(PayPalStubFactory.Secret, responseBody, StringComparison.Ordinal);
    }
}
