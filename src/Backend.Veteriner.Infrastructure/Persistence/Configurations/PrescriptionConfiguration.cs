using Backend.Veteriner.Domain.Hbs;
using Backend.Veteriner.Domain.Prescriptions;
using Backend.Veteriner.Domain.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Backend.Veteriner.Infrastructure.Persistence.Configurations;

public sealed class PrescriptionConfiguration : IEntityTypeConfiguration<Prescription>
{
    public void Configure(EntityTypeBuilder<Prescription> b)
    {
        b.ToTable("Prescriptions", t =>
        {
            t.HasCheckConstraint("CK_Prescriptions_Cancel_Consistent", "([CancelledAtUtc] IS NULL AND [CancelReason] IS NULL AND [CancelledByUserId] IS NULL) OR ([CancelledAtUtc] IS NOT NULL AND [CancelReason] IS NOT NULL AND [CancelledByUserId] IS NOT NULL)");
            t.HasCheckConstraint("CK_Prescriptions_LateEntry_Consistent", "([AddedAfterFinalization] = 0 AND [LateEntryReason] IS NULL) OR ([AddedAfterFinalization] = 1 AND [LateEntryReason] IS NOT NULL)");
        });

        b.HasKey(x => x.Id);

        b.Property(x => x.RowVersion)
            .IsRowVersion()
            .IsConcurrencyToken();

        b.Property(x => x.TenantId).IsRequired();
        b.Property(x => x.ClinicId).IsRequired();
        b.Property(x => x.PetId).IsRequired();
        b.Property(x => x.ExaminationId);
        b.Property(x => x.TreatmentId);
        b.Property(x => x.PrescribedAtUtc).IsRequired();

        b.Property(x => x.Title).IsRequired().HasMaxLength(500);
        b.Property(x => x.Content).IsRequired().HasMaxLength(8000);
        b.Property(x => x.Notes).HasMaxLength(4000);
        b.Property(x => x.FollowUpDateUtc);
        b.Property(x => x.CreatedAtUtc).IsRequired();
        b.Property(x => x.UpdatedAtUtc);
        b.Property(x => x.PrescribedByUserId);

        // HBS geri kaydı (ADR-036 Dilim 2); mevcut kayıtlar Girilmedi (0) başlar.
        b.Property(x => x.HbsStatus).IsRequired();
        b.Property(x => x.HbsReferenceNumber).HasMaxLength(HbsEntryRules.ReferenceNumberMaxLength);
        b.Property(x => x.HbsNotRequiredReason).HasMaxLength(CorrectionReason.MaxLength);

        // İptal ve sonradan ekleme (RECORD-008); tutarlılık tablo CHECK kısıtlarında.
        b.Property(x => x.CancelReason).HasMaxLength(CorrectionReason.MaxLength);
        b.Property(x => x.LateEntryReason).HasMaxLength(CorrectionReason.MaxLength);
        b.Property(x => x.AddedAfterFinalization).HasDefaultValue(false);
        b.Property(x => x.HbsMarkedAtUtc);
        b.Property(x => x.HbsMarkedByUserId);
        b.HasIndex(x => new { x.TenantId, x.ClinicId, x.HbsStatus });

        b.HasMany(x => x.Items)
            .WithOne()
            .HasForeignKey(i => i.PrescriptionId)
            .OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.Items).UsePropertyAccessMode(PropertyAccessMode.Field);

        b.HasIndex(x => x.TenantId);
        b.HasIndex(x => new { x.TenantId, x.PrescribedAtUtc });
        b.HasIndex(x => new { x.TenantId, x.ClinicId });
        b.HasIndex(x => new { x.TenantId, x.PetId });
        b.HasIndex(x => new { x.TenantId, x.ExaminationId });
        b.HasIndex(x => new { x.TenantId, x.TreatmentId });
    }
}
