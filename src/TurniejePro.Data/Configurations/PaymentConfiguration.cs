using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TurniejePro.Domain;

namespace TurniejePro.Data.Configurations;

public class PaymentConfiguration : IEntityTypeConfiguration<Payment>
{
    public void Configure(EntityTypeBuilder<Payment> builder)
    {
        builder.HasKey(p => p.Id);

        builder.Property(p => p.Id)
            .ValueGeneratedNever();

        builder.Property(p => p.Amount)
            .IsRequired();

        builder.Property(p => p.Currency)
            .IsRequired()
            .HasMaxLength(3)
            .HasDefaultValue(Payment.DefaultCurrency);

        builder.Property(p => p.Status)
            .IsRequired();

        builder.Property(p => p.PayPalOrderId)
            .HasMaxLength(100);

        builder.HasIndex(p => p.PayPalOrderId)
            .IsUnique();

        builder.Property(p => p.PayPalCaptureId)
            .HasMaxLength(100);

        builder.Property(p => p.PayPalRefundId)
            .HasMaxLength(100);

        builder.Property(p => p.CreatedAt)
            .IsRequired();

        builder.HasOne(p => p.Team)
            .WithMany(t => t.Payments)
            .HasForeignKey(p => p.TeamId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
