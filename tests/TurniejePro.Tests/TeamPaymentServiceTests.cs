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

        public Task<PayPalCapture> CaptureOrderAsync(string orderId, Guid paymentId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<PayPalRefund> RefundCaptureAsync(string captureId, int amount, string currency, Guid paymentId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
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
