using Backend.Veteriner.Domain.Tenants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Backend.Veteriner.Infrastructure.Persistence.Configurations;

/// <summary>
/// Kalıcı silme talebi ve silme izi (ADR-058 K7). Kiracıya yabancı anahtar ve kiracı filtresi yoktur: kiracı silindikten sonra da kalır
/// (silme planında korunan tablo, <c>TenantPurgeCatalog.KeptTypes</c>).
/// </summary>
public sealed class TenantDeletionRequestConfiguration : IEntityTypeConfiguration<TenantDeletionRequest>
{
    public void Configure(EntityTypeBuilder<TenantDeletionRequest> b)
    {
        b.ToTable("TenantDeletionRequests");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();

        b.Property(x => x.TenantName).IsRequired().HasMaxLength(TenantDeletionRequest.MaxNameLength);
        b.Property(x => x.Status).IsRequired();
        b.Property(x => x.Reason).IsRequired().HasMaxLength(TenantDeletionPolicy.MaxReasonLength);
        b.Property(x => x.RequestedByName).IsRequired().HasMaxLength(TenantDeletionRequest.MaxNameLength);
        b.Property(x => x.ApprovedByName).HasMaxLength(TenantDeletionRequest.MaxNameLength);
        b.Property(x => x.CancelledByName).HasMaxLength(TenantDeletionRequest.MaxNameLength);
        b.Property(x => x.CancelReason).HasMaxLength(TenantDeletionPolicy.MaxReasonLength);
        b.Property(x => x.BackupDirectory).HasMaxLength(TenantDeletionRequest.MaxBackupDirectoryLength);
        b.Property(x => x.CompletedByName).HasMaxLength(TenantDeletionRequest.MaxNameLength);

        b.HasIndex(x => new { x.TargetTenantId, x.RequestedAtUtc });
        b.HasIndex(x => new { x.Status, x.CompletedAtUtc });
    }
}
