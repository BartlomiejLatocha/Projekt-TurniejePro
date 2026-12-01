using TurniejePro.Domain;
using TurniejePro.Domain.Enums;
using TurniejePro.Domain.Exceptions;
using TurniejePro.Domain.Payments;
using TurniejePro.Domain.Repositories;

namespace TurniejePro.Tests;

/// <summary>
/// <see cref="TeamPaymentService.CreateOrderAsync"/> (KAN-299) bez bazy i bez HTTP: co trafia do PayPala,
/// kiedy płatność jest zapisywana i co się dzieje, gdy PayPal odmówi.
/// </summary>
public class TeamPaymentServiceTests
{
    [Fact]
    public async Task SendsAmountFromTournament_AndSavesPaymentWithOrderId()
    {
        var (tournament, team) = Create(entryFee: 120.5m);
        var payPal = new RecordingPayPal();
        var unitOfWork = new SaveCounter();

        var order = await new TeamPaymentService(unitOfWork, payPal).CreateOrderAsync(team, tournament);

        var request = Assert.Single(payPal.Requests);
        var payment = Assert.Single(team.Payments);
        Assert.Equal(new PayPalOrderRequest(payment.Id, team.Id, 12050, "PLN", $"Wpisowe: {tournament.Name} – {team.Name}"), request);
        Assert.Equal(new PaymentOrder(payment.Id, "ORDER-1", 12050, "PLN"), order);
        Assert.Equal(("ORDER-1", PaymentStatus.Created), (payment.PayPalOrderId, payment.Status));
        Assert.Equal(1, unitOfWork.Saves);
    }

    [Fact]
    public async Task PayPalFailure_SavesNothing()
    {
        var (tournament, team) = Create(entryFee: 50m);
        var unitOfWork = new SaveCounter();
        var service = new TeamPaymentService(unitOfWork, new RecordingPayPal { Fail = true });

        var exception = await Assert.ThrowsAsync<PaymentProviderException>(() => service.CreateOrderAsync(team, tournament));

        Assert.Equal(0, unitOfWork.Saves);
        Assert.Equal("PayPal niedostępny (test).", exception.Message);
    }

    [Fact]
    public async Task Rules_AreCheckedBeforeCallingPayPal()
    {
        var payPal = new RecordingPayPal();
        var service = new TeamPaymentService(new SaveCounter(), payPal);

        var (free, freeTeam) = Create(entryFee: 0m);
        await Assert.ThrowsAsync<BusinessRuleException>(() => service.CreateOrderAsync(freeTeam, free));

        var (started, startedTeam) = Create(entryFee: 50m);
        started.Start();
        await Assert.ThrowsAsync<BusinessRuleException>(() => service.CreateOrderAsync(startedTeam, started));

        var (open, rejected) = Create(entryFee: 50m);
        rejected.Reject();
        await Assert.ThrowsAsync<BusinessRuleException>(() => service.CreateOrderAsync(rejected, open));

        var (paidTournament, paid) = Create(entryFee: 50m);
        paid.CreatePayment(5000).MarkAsCompleted("CAPTURE-1");
        await Assert.ThrowsAsync<ConflictException>(() => service.CreateOrderAsync(paid, paidTournament));

        var (other, _) = Create(entryFee: 50m);
        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateOrderAsync(paid, other));

        Assert.Empty(payPal.Requests);
    }

    [Fact]
    public async Task FailedOrPendingAttempts_DoNotBlockNewOrder()
    {
        var (tournament, team) = Create(entryFee: 50m);
        team.CreatePayment(5000, payPalOrderId: "OLD").MarkAsFailed();
        team.CreatePayment(5000, payPalOrderId: "PENDING");

        await new TeamPaymentService(new SaveCounter(), new RecordingPayPal()).CreateOrderAsync(team, tournament);

        Assert.Equal(3, team.Payments.Count);
    }

    [Theory]
    [InlineData("50", 5000)]
    [InlineData("0.01", 1)]
    [InlineData("49.99", 4999)]
    [InlineData("1000.00", 100000)]
    public void ToMinorUnits_ConvertsZlotyToGrosze(string zloty, int grosze)
    {
        Assert.Equal(grosze, TeamPaymentService.ToMinorUnits(decimal.Parse(zloty, System.Globalization.CultureInfo.InvariantCulture)));
    }

    [Fact]
    public void Describe_IsTrimmedToPayPalLimit()
    {
        var (tournament, team) = Create(entryFee: 50m);
        tournament.Name = new string('T', 100);
        team.Name = new string('D', 60);

        var description = TeamPaymentService.Describe(tournament, team);

        Assert.Equal(TeamPaymentService.MaxDescriptionLength, description.Length);
        Assert.EndsWith("…", description, StringComparison.Ordinal);
    }

    // --- Potwierdzenie płatności (KAN-306) ---

    [Fact]
    public async Task Capture_Completed_MarksPaymentAsPaid()
    {
        var (tournament, team) = Create(entryFee: 50m);
        var payment = team.CreatePayment(5000, payPalOrderId: "ORDER-1");
        var payPal = new RecordingPayPal { Capture = id => new PayPalCapture(id, "COMPLETED", "CAPTURE-1", 5000, "PLN", team.Id) };
        var unitOfWork = new SaveCounter();

        var state = await new TeamPaymentService(unitOfWork, payPal).CaptureAsync(team, tournament, " ORDER-1 ");

        Assert.Equal((TeamPaymentStatus.Paid, 5000, "PLN"), (state.Status, state.Amount, state.Currency));
        Assert.Equal(("CAPTURE-1", PaymentStatus.Completed), (payment.PayPalCaptureId, payment.Status));
        Assert.Equal(1, unitOfWork.Saves);
    }

    public static TheoryData<string, string?, int, string, bool> NotConfirmedCaptures => new()
    {
        { "PENDING", "CAPTURE-1", 5000, "PLN", true },
        { "DECLINED", "CAPTURE-1", 5000, "PLN", true },
        { "COMPLETED", null, 5000, "PLN", true },
        { "COMPLETED", "CAPTURE-1", 4000, "PLN", true },
        { "COMPLETED", "CAPTURE-1", 5000, "EUR", true },
        { "COMPLETED", "CAPTURE-1", 5000, "PLN", false },
    };

    [Theory]
    [MemberData(nameof(NotConfirmedCaptures))]
    public async Task Capture_NotConfirmedByPayPal_MarksAttemptFailed(string status, string? captureId, int amount, string currency, bool sameTeam)
    {
        var (tournament, team) = Create(entryFee: 50m);
        var payment = team.CreatePayment(5000, payPalOrderId: "ORDER-1");
        var payPal = new RecordingPayPal { Capture = id => new PayPalCapture(id, status, captureId, amount, currency, sameTeam ? team.Id : Guid.NewGuid()) };
        var unitOfWork = new SaveCounter();

        var exception = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            new TeamPaymentService(unitOfWork, payPal).CaptureAsync(team, tournament, "ORDER-1"));

        Assert.Contains(status, exception.Message, StringComparison.Ordinal);
        Assert.Equal(PaymentStatus.Failed, payment.Status);
        Assert.Equal(1, unitOfWork.Saves);
        Assert.Equal(TeamPaymentStatus.Unpaid, TeamPaymentState.For(team, tournament).Status);
    }

    [Fact]
    public async Task Capture_DoesNotCallPayPal_WhenNotAllowed()
    {
        var payPal = new RecordingPayPal { Capture = _ => throw new InvalidOperationException("Nie powinno dojść do PayPala.") };
        var service = new TeamPaymentService(new SaveCounter(), payPal);
        var (tournament, team) = Create(entryFee: 50m);
        team.CreatePayment(5000, payPalOrderId: "ORDER-1");

        await Assert.ThrowsAsync<ConflictException>(() => service.CaptureAsync(team, tournament, "OBCE"));
        await Assert.ThrowsAsync<ArgumentException>(() => service.CaptureAsync(team, tournament, " "));

        tournament.Start();
        await Assert.ThrowsAsync<BusinessRuleException>(() => service.CaptureAsync(team, tournament, "ORDER-1"));

        Assert.Equal(0, payPal.Captures);
    }

    [Fact]
    public async Task Capture_RefundedPayment_ReturnsStateWithoutPayPal()
    {
        var (tournament, team) = Create(entryFee: 50m);
        var payment = team.CreatePayment(5000, payPalOrderId: "ORDER-1");
        payment.MarkAsCompleted("CAPTURE-1");
        payment.MarkAsRefunded("REFUND-1");
        team.Reject();
        var payPal = new RecordingPayPal();

        var state = await new TeamPaymentService(new SaveCounter(), payPal).CaptureAsync(team, tournament, "ORDER-1");

        Assert.Equal(TeamPaymentStatus.Refunded, state.Status);
        Assert.NotNull(state.RefundedAt);
        Assert.Equal(0, payPal.Captures);
    }

    // --- Zwrot (KAN-308) ---

    [Theory]
    [InlineData("COMPLETED")]
    [InlineData("PENDING")]
    public async Task Refund_ReturnsEveryCompletedPayment(string status)
    {
        var (_, team) = Create(entryFee: 50m);
        team.CreatePayment(5000, payPalOrderId: "OLD").MarkAsFailed();
        var first = team.CreatePayment(5000, payPalOrderId: "A");
        first.MarkAsCompleted("CAPTURE-A");
        team.Payments.Add(CompletedPayment(team.Id, "B", "CAPTURE-B"));
        var payPal = new RecordingPayPal { Refund = id => new PayPalRefund("REFUND-" + id, status) };

        var count = await new TeamPaymentService(new SaveCounter(), payPal).RefundAsync(team);

        Assert.Equal(2, count);
        Assert.Equal(("CAPTURE-A", 5000, "PLN", first.Id), payPal.Refunds[0]);
        Assert.All(team.Payments.Where(p => p.PayPalOrderId != "OLD"), p => Assert.Equal(PaymentStatus.Refunded, p.Status));
        Assert.Equal("REFUND-CAPTURE-A", first.PayPalRefundId);
    }

    [Fact]
    public async Task Refund_NothingPaid_DoesNotCallPayPal()
    {
        var (_, team) = Create(entryFee: 50m);
        team.CreatePayment(5000, payPalOrderId: "A");
        var payPal = new RecordingPayPal();

        Assert.Equal(0, await new TeamPaymentService(new SaveCounter(), payPal).RefundAsync(team));
        Assert.Empty(payPal.Refunds);
    }

    [Theory]
    [InlineData("FAILED")]
    [InlineData("CANCELLED")]
    public async Task Refund_RejectedByPayPal_ChangesNothing(string status)
    {
        var (_, team) = Create(entryFee: 50m);
        var payment = team.CreatePayment(5000, payPalOrderId: "A");
        payment.MarkAsCompleted("CAPTURE-A");
        var payPal = new RecordingPayPal { Refund = _ => new PayPalRefund("R", status) };

        var exception = await Assert.ThrowsAsync<PaymentProviderException>(() => new TeamPaymentService(new SaveCounter(), payPal).RefundAsync(team));

        Assert.Contains(status, exception.Message, StringComparison.Ordinal);
        Assert.Equal(PaymentStatus.Completed, payment.Status);
    }

    [Fact]
    public async Task Refund_SecondFails_FirstIsNotMarked()
    {
        var (_, team) = Create(entryFee: 50m);
        var first = team.CreatePayment(5000, payPalOrderId: "A");
        first.MarkAsCompleted("CAPTURE-A");
        team.Payments.Add(CompletedPayment(team.Id, "B", "CAPTURE-B"));
        var payPal = new RecordingPayPal { Refund = id => id == "CAPTURE-B" ? throw new PaymentProviderException("x") : new PayPalRefund("R", "COMPLETED") };

        await Assert.ThrowsAsync<PaymentProviderException>(() => new TeamPaymentService(new SaveCounter(), payPal).RefundAsync(team));

        Assert.Equal(PaymentStatus.Completed, first.Status);
    }

    private static Payment CompletedPayment(Guid teamId, string orderId, string captureId)
    {
        var payment = new Payment(teamId, 5000, payPalOrderId: orderId);
        payment.MarkAsCompleted(captureId);
        return payment;
    }

    // --- Stan opłaty ---

    [Fact]
    public void State_FollowsPaymentsAndEntryFee()
    {
        var (free, freeTeam) = Create(entryFee: 0m);
        Assert.Equal(new TeamPaymentState(TeamPaymentStatus.NotRequired, 0, "PLN", null, null), TeamPaymentState.For(freeTeam, free));

        var (paid, team) = Create(entryFee: 30m);
        Assert.Equal(new TeamPaymentState(TeamPaymentStatus.Unpaid, 3000, "PLN", null, null), TeamPaymentState.For(team, paid));

        team.CreatePayment(3000, payPalOrderId: "A").MarkAsFailed();
        Assert.Equal(TeamPaymentStatus.Unpaid, TeamPaymentState.For(team, paid).Status);

        var completed = team.CreatePayment(3000, payPalOrderId: "B");
        completed.MarkAsCompleted("CAPTURE-B");
        var state = TeamPaymentState.For(team, paid);
        Assert.Equal((TeamPaymentStatus.Paid, 3000, completed.CompletedAt), (state.Status, state.Amount, state.PaidAt));

        completed.MarkAsRefunded();
        team.Reject();
        Assert.Equal(TeamPaymentStatus.Refunded, TeamPaymentState.For(team, paid).Status);

        // Przywrócone zgłoszenie (z powrotem „Oczekuje”) znów jest do opłacenia
        team.ResetToPending();
        Assert.Equal(new TeamPaymentState(TeamPaymentStatus.Unpaid, 3000, "PLN", null, null), TeamPaymentState.For(team, paid));
    }

    private static (Tournament Tournament, Team Team) Create(decimal entryFee)
    {
        var tournament = new Tournament("Puchar Wiosny", "volleyball", TournamentFormat.Cup, DateTimeOffset.UtcNow.AddDays(7), 8, entryFee: entryFee);
        var team = new Team("Orły", tournament.Id, captainId: Guid.NewGuid()) { Id = Guid.NewGuid() };
        return (tournament, team);
    }

    private sealed class RecordingPayPal : IPayPalClient
    {
        public List<PayPalOrderRequest> Requests { get; } = [];

        public bool Fail { get; init; }

        public Task<PayPalOrder> CreateOrderAsync(PayPalOrderRequest request, CancellationToken cancellationToken = default)
        {
            if (Fail)
            {
                throw new PaymentProviderException("PayPal niedostępny (test).");
            }

            Requests.Add(request);
            return Task.FromResult(new PayPalOrder($"ORDER-{Requests.Count}", "CREATED"));
        }

        public Func<string, PayPalCapture>? Capture { get; init; }

        public int Captures { get; private set; }

        public Task<PayPalCapture> CaptureOrderAsync(string orderId, Guid paymentId, CancellationToken cancellationToken = default)
        {
            Captures++;
            return Task.FromResult(Capture!(orderId));
        }

        public Func<string, PayPalRefund>? Refund { get; init; }

        public List<(string CaptureId, int Amount, string Currency, Guid PaymentId)> Refunds { get; } = [];

        public Task<PayPalRefund> RefundCaptureAsync(string captureId, int amount, string currency, Guid paymentId, CancellationToken cancellationToken = default)
        {
            Refunds.Add((captureId, amount, currency, paymentId));
            return Task.FromResult(Refund!(captureId));
        }
    }

    private sealed class SaveCounter : IUnitOfWork
    {
        public int Saves { get; private set; }

        public ITournamentRepository Tournaments => throw new NotSupportedException();
        public ITeamRepository Teams => throw new NotSupportedException();
        public IMatchRepository Matches => throw new NotSupportedException();
        public IRepository<CollectibleToken> Tokens => throw new NotSupportedException();

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            Saves++;
            return Task.FromResult(1);
        }
    }
}
