using TurniejePro.Domain;
using TurniejePro.Domain.Enums;
using TurniejePro.Domain.Exceptions;

namespace TurniejePro.Tests;

public class PaymentTests
{
    [Fact]
    public void Constructor_ValidArguments_SetsCreatedPaymentInGrosze()
    {
        var teamId = Guid.NewGuid();

        var payment = new Payment(teamId, 5000, " pln ", " ORDER-123 ");

        Assert.NotEqual(Guid.Empty, payment.Id);
        Assert.Equal(teamId, payment.TeamId);
        Assert.Equal(5000, payment.Amount);
        Assert.Equal("PLN", payment.Currency);
        Assert.Equal("ORDER-123", payment.PayPalOrderId);
        Assert.Equal(PaymentStatus.Created, payment.Status);
        Assert.Null(payment.PayPalCaptureId);
        Assert.Null(payment.PayPalRefundId);
        Assert.Null(payment.CompletedAt);
        Assert.Null(payment.RefundedAt);
    }

    [Fact]
    public void Constructor_WithoutOrderId_LeavesOrderIdNull()
    {
        var payment = new Payment(Guid.NewGuid(), 5000);

        Assert.Null(payment.PayPalOrderId);
        Assert.Equal(PaymentStatus.Created, payment.Status);
    }

    [Fact]
    public void Constructor_EmptyTeamId_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() => new Payment(Guid.Empty, 5000));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-100)]
    public void Constructor_NonPositiveAmount_ThrowsArgumentOutOfRangeException(int invalidAmount)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Payment(Guid.NewGuid(), invalidAmount));
    }

    [Theory]
    [InlineData("EUR")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Constructor_UnsupportedCurrency_ThrowsArgumentException(string? invalidCurrency)
    {
        Assert.Throws<ArgumentException>(() => new Payment(Guid.NewGuid(), 5000, invalidCurrency!));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Constructor_BlankOrderId_ThrowsArgumentException(string invalidOrderId)
    {
        Assert.Throws<ArgumentException>(() => new Payment(Guid.NewGuid(), 5000, Payment.DefaultCurrency, invalidOrderId));
    }

    [Fact]
    public void SetPayPalOrderId_WhenCreated_SetsTrimmedOrderId()
    {
        var payment = new Payment(Guid.NewGuid(), 5000);

        payment.SetPayPalOrderId(" ORDER-999 ");

        Assert.Equal("ORDER-999", payment.PayPalOrderId);
    }

    [Fact]
    public void SetPayPalOrderId_WhenCompleted_ThrowsBusinessRuleException()
    {
        var payment = new Payment(Guid.NewGuid(), 5000);
        payment.MarkAsCompleted("CAP-1");

        Assert.Throws<BusinessRuleException>(() => payment.SetPayPalOrderId("ORDER-2"));
    }

    [Fact]
    public void MarkAsCompleted_WhenCreated_SetsCompletedStatusAndCaptureDetails()
    {
        var payment = new Payment(Guid.NewGuid(), 5000, payPalOrderId: "ORDER-123");
        var completedAt = new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

        payment.MarkAsCompleted(" CAP-456 ", completedAt);

        Assert.Equal(PaymentStatus.Completed, payment.Status);
        Assert.Equal("CAP-456", payment.PayPalCaptureId);
        Assert.Equal(completedAt, payment.CompletedAt);
    }

    [Fact]
    public void MarkAsCompleted_WhenAlreadyCompleted_ThrowsBusinessRuleException()
    {
        var payment = new Payment(Guid.NewGuid(), 5000);
        payment.MarkAsCompleted("CAP-456");

        Assert.Throws<BusinessRuleException>(() => payment.MarkAsCompleted("CAP-789"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void MarkAsCompleted_BlankCaptureId_ThrowsArgumentException(string? invalidCaptureId)
    {
        var payment = new Payment(Guid.NewGuid(), 5000);

        Assert.Throws<ArgumentException>(() => payment.MarkAsCompleted(invalidCaptureId!));
    }

    [Fact]
    public void MarkAsFailed_WhenCreated_SetsFailedStatus()
    {
        var payment = new Payment(Guid.NewGuid(), 5000);

        payment.MarkAsFailed();

        Assert.Equal(PaymentStatus.Failed, payment.Status);
    }

    [Fact]
    public void MarkAsFailed_WhenCompleted_ThrowsBusinessRuleException()
    {
        var payment = new Payment(Guid.NewGuid(), 5000);
        payment.MarkAsCompleted("CAP-456");

        Assert.Throws<BusinessRuleException>(() => payment.MarkAsFailed());
    }

    [Fact]
    public void MarkAsRefunded_WhenCompleted_SetsRefundedStatusAndDetails()
    {
        var payment = new Payment(Guid.NewGuid(), 5000);
        payment.MarkAsCompleted("CAP-456");
        var refundedAt = new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

        payment.MarkAsRefunded(" REF-789 ", refundedAt);

        Assert.Equal(PaymentStatus.Refunded, payment.Status);
        Assert.Equal("REF-789", payment.PayPalRefundId);
        Assert.Equal(refundedAt, payment.RefundedAt);
    }

    [Fact]
    public void MarkAsRefunded_WhenCreated_ThrowsBusinessRuleException()
    {
        var payment = new Payment(Guid.NewGuid(), 5000);

        Assert.Throws<BusinessRuleException>(() => payment.MarkAsRefunded("REF-789"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void MarkAsRefunded_BlankNonNullRefundId_ThrowsArgumentException(string invalidRefundId)
    {
        var payment = new Payment(Guid.NewGuid(), 5000);
        payment.MarkAsCompleted("CAP-456");

        Assert.Throws<ArgumentException>(() => payment.MarkAsRefunded(invalidRefundId));
    }
}
