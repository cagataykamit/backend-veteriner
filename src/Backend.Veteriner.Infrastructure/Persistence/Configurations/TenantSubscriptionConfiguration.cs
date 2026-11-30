using Backend.Veteriner.Domain.Tenants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Backend.Veteriner.Infrastructure.Persistence.Configurations;

public sealed class TenantSubscriptionConfiguration : IEntityTypeConfiguration<TenantSubscription>
{
    public void Configure(EntityTypeBuilder<TenantSubscription> b)
    {
        b.ToTable("TenantSubscriptions");

        b.HasKey(x => x.TenantId);

        b.Property(x => x.PlanCode)
            .IsRequired()
            .HasConversion<int>();

        b.Property(x => x.Status)
            .IsRequired()
            .HasConversion<int>();

        // Ödenen dönem türü (BILL-001); mevcut satırlar migration'da aylık (1) doldurulur.
        b.Property(x => x.BillingPeriod)
            .IsRequired()
            .HasConversion<int>();

        b.Property(x => x.TrialStartsAtUtc);
        b.Property(x => x.TrialEndsAtUtc);
        b.Property(x => x.ActivatedAtUtc);
        b.Property(x => x.CancelledAtUtc);

        b.Property(x => x.CreatedAtUtc).IsRequired();
        b.Property(x => x.UpdatedAtUtc);

        // Kurucu klinik (2026-11-30): ödemesiz etkin dönem ve fiyat kilidi.
        b.Property(x => x.ComplimentaryUntilUtc);
        b.Property(x => x.PriceLockUntilUtc);
        b.Property(x => x.LockedMonthlyPrices).HasMaxLength(200);

        // Deneme kohortu dönem filtresi (TRIAL-008).
        b.HasIndex(x => x.TrialStartsAtUtc);

        b.HasOne<Tenant>()
            .WithOne()
            .HasForeignKey<TenantSubscription>(x => x.TenantId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
