using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TurniejePro.Domain;

namespace TurniejePro.Data.Configurations;

public class TeamPaymentConfiguration : IEntityTypeConfiguration<TeamPayment>
{
    public void Configure(EntityTypeBuilder<TeamPayment> builder)
    {
        builder.HasKey(p => p.Id);

        builder.Property(p => p.Id)
            .ValueGeneratedNever();

        builder.Property(p => p.Amount)
            .IsRequired()
            .HasPrecision(10, 2);

        builder.Property(p => p.Currency)
            .IsRequired()
            .HasMaxLength(3)
            .HasDefaultValue(TeamPayment.DefaultCurrency);

        builder.Property(p => p.Status)
            .IsRequired();

        builder.Property(p => p.PayPalOrderId)
            .IsRequired()
            .HasMaxLength(100);

        builder.HasIndex(p => p.PayPalOrderId)
            .IsUnique();

        builder.Property(p => p.PayPalCaptureId)
            .HasMaxLength(100);

        builder.Property(p => p.PayPalRefundId)
            .HasMaxLength(100);

        builder.Property(p => p.CreatedAt)
            .IsRequired();

        builder.HasIndex(p => p.TeamId)
            .IsUnique();

        builder.HasOne(p => p.Team)
            .WithOne(t => t.Payment)
            .HasForeignKey<TeamPayment>(p => p.TeamId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
