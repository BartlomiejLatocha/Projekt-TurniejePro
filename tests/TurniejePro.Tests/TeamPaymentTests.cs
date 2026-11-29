using TurniejePro.Domain;
using TurniejePro.Domain.Enums;
using TurniejePro.Domain.Exceptions;

namespace TurniejePro.Tests;

public class TeamPaymentTests
{
    [Fact]
    public void Constructor_ValidArguments_SetsPendingPayment()
    {
        var teamId = Guid.NewGuid();

        var payment = new TeamPayment(teamId, 49.99m, " ORDER-123 ", " pln ");

        Assert.NotEqual(Guid.Empty, payment.Id);
        Assert.Equal(teamId, payment.TeamId);
        Assert.Equal(49.99m, payment.Amount);
        Assert.Equal("PLN", payment.Currency);
        Assert.Equal("ORDER-123", payment.PayPalOrderId);
        Assert.Equal(PaymentStatus.Pending, payment.Status);
        Assert.Null(payment.PayPalCaptureId);
        Assert.Null(payment.PayPalRefundId);
        Assert.Null(payment.PaidAt);
        Assert.Null(payment.RefundedAt);
    }

    [Fact]
    public void Constructor_EmptyTeamId_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() => new TeamPayment(Guid.Empty, 50m, "ORDER-123"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Constructor_NonPositiveAmount_ThrowsArgumentOutOfRangeException(decimal invalidAmount)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TeamPayment(Guid.NewGuid(), invalidAmount, "ORDER-123"));
    }

    [Fact]
    public void Constructor_AmountWithMoreThanTwoDecimalPlaces_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() => new TeamPayment(Guid.NewGuid(), 10.125m, "ORDER-123"));
    }

    [Theory]
    [InlineData("EUR")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Constructor_UnsupportedCurrency_ThrowsArgumentException(string? invalidCurrency)
    {
        Assert.Throws<ArgumentException>(() => new TeamPayment(Guid.NewGuid(), 50m, "ORDER-123", invalidCurrency!));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Constructor_BlankOrderId_ThrowsArgumentException(string? invalidOrderId)
    {
        Assert.Throws<ArgumentException>(() => new TeamPayment(Guid.NewGuid(), 50m, invalidOrderId!));
    }

    [Fact]
    public void MarkAsPaid_WhenPending_SetsPaidStatusAndCaptureDetails()
    {
        var payment = new TeamPayment(Guid.NewGuid(), 50m, "ORDER-123");
        var paidAt = new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

        payment.MarkAsPaid(" CAP-456 ", paidAt);

        Assert.Equal(PaymentStatus.Paid, payment.Status);
        Assert.Equal("CAP-456", payment.PayPalCaptureId);
        Assert.Equal(paidAt, payment.PaidAt);
    }

    [Fact]
    public void MarkAsPaid_WhenAlreadyPaid_ThrowsBusinessRuleException()
    {
        var payment = new TeamPayment(Guid.NewGuid(), 50m, "ORDER-123");
        payment.MarkAsPaid("CAP-456");

        Assert.Throws<BusinessRuleException>(() => payment.MarkAsPaid("CAP-789"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void MarkAsPaid_BlankCaptureId_ThrowsArgumentException(string? invalidCaptureId)
    {
        var payment = new TeamPayment(Guid.NewGuid(), 50m, "ORDER-123");

        Assert.Throws<ArgumentException>(() => payment.MarkAsPaid(invalidCaptureId!));
    }

    [Fact]
    public void MarkAsFailed_WhenPending_SetsFailedStatus()
    {
        var payment = new TeamPayment(Guid.NewGuid(), 50m, "ORDER-123");

        payment.MarkAsFailed();

        Assert.Equal(PaymentStatus.Failed, payment.Status);
    }

    [Fact]
    public void MarkAsFailed_WhenPaid_ThrowsBusinessRuleException()
    {
        var payment = new TeamPayment(Guid.NewGuid(), 50m, "ORDER-123");
        payment.MarkAsPaid("CAP-456");

        Assert.Throws<BusinessRuleException>(() => payment.MarkAsFailed());
    }

    [Fact]
    public void MarkAsRefunded_WhenPaid_SetsRefundedStatusAndDetails()
    {
        var payment = new TeamPayment(Guid.NewGuid(), 50m, "ORDER-123");
        payment.MarkAsPaid("CAP-456");
        var refundedAt = new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

        payment.MarkAsRefunded(" REF-789 ", refundedAt);

        Assert.Equal(PaymentStatus.Refunded, payment.Status);
        Assert.Equal("REF-789", payment.PayPalRefundId);
        Assert.Equal(refundedAt, payment.RefundedAt);
    }

    [Fact]
    public void MarkAsRefunded_WhenPending_ThrowsBusinessRuleException()
    {
        var payment = new TeamPayment(Guid.NewGuid(), 50m, "ORDER-123");

        Assert.Throws<BusinessRuleException>(() => payment.MarkAsRefunded("REF-789"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void MarkAsRefunded_BlankRefundId_ThrowsArgumentException(string? invalidRefundId)
    {
        var payment = new TeamPayment(Guid.NewGuid(), 50m, "ORDER-123");
        payment.MarkAsPaid("CAP-456");

        Assert.Throws<ArgumentException>(() => payment.MarkAsRefunded(invalidRefundId!));
    }

    [Fact]
    public void SetOrder_WhenFailed_ReplacesOrderAndResetsToPending()
    {
        var payment = new TeamPayment(Guid.NewGuid(), 50m, "ORDER-1");
        payment.MarkAsFailed();

        payment.SetOrder(60m, "ORDER-2");

        Assert.Equal(PaymentStatus.Pending, payment.Status);
        Assert.Equal(60m, payment.Amount);
        Assert.Equal("ORDER-2", payment.PayPalOrderId);
    }

    [Fact]
    public void SetOrder_WhenPaid_ThrowsBusinessRuleException()
    {
        var payment = new TeamPayment(Guid.NewGuid(), 50m, "ORDER-1");
        payment.MarkAsPaid("CAP-1");

        Assert.Throws<BusinessRuleException>(() => payment.SetOrder(50m, "ORDER-2"));
    }
}
