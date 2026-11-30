using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Products;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Backend.Veteriner.Infrastructure.Persistence.Configurations;

public sealed class StockCountConfiguration : IEntityTypeConfiguration<StockCount>
{
    public void Configure(EntityTypeBuilder<StockCount> b)
    {
        b.ToTable("StockCounts");

        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();

        b.Property(x => x.TenantId).IsRequired();
        b.Property(x => x.ClinicId).IsRequired();
        b.Property(x => x.Status).IsRequired();
        b.Property(x => x.Note).HasMaxLength(StockCount.MaxNoteLength);
        b.Property(x => x.CreatedByUserId).IsRequired();
        b.Property(x => x.CreatedAtUtc).IsRequired();
        b.Property(x => x.UpdatedAtUtc).IsRequired();
        b.Property(x => x.CancelReason).HasMaxLength(StockCount.MaxNoteLength);

        b.Property(x => x.RowVersion).IsRowVersion().IsConcurrencyToken();

        b.HasIndex(x => new { x.TenantId, x.ClinicId, x.CreatedAtUtc });
        // Klinikte aynı anda tek taslak sayım (ADR-056 K7).
        b.HasIndex(x => new { x.TenantId, x.ClinicId })
            .IsUnique()
            .HasFilter($"[Status] = {(int)StockCountStatus.Draft}")
            .HasDatabaseName("UX_StockCounts_OpenDraftPerClinic");

        b.HasOne<Clinic>().WithMany().HasForeignKey(x => x.ClinicId).OnDelete(DeleteBehavior.Restrict);

        b.OwnsMany(x => x.Lines, l =>
        {
            l.ToTable("StockCountLines");
            l.WithOwner().HasForeignKey("StockCountId");
            l.HasKey(x => x.Id);
            // İstemci üretir; yeni satır her zaman eklenmiş sayılır.
            l.Property(x => x.Id).ValueGeneratedNever();
            l.Property(x => x.ProductId).IsRequired();
            l.Property(x => x.BatchId);
            l.Property(x => x.LotNumber).HasMaxLength(StockBatch.MaxLotNumberLength);
            l.Property(x => x.ExpiryDate);
            l.Property(x => x.IsFoundBatch).IsRequired();
            l.Property(x => x.ExpectedQuantity).HasPrecision(18, 3).IsRequired();
            l.Property(x => x.CountedQuantity).HasPrecision(18, 3);
            l.Property(x => x.CountedByUserId);
            l.Property(x => x.CountedAtUtc);
            l.Property(x => x.AppliedMovementId);
            l.HasIndex(x => x.ProductId);
            l.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Navigation(x => x.Lines).HasField("_lines").UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}
