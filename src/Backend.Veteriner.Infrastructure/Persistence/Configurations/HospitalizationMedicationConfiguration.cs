using Backend.Veteriner.Domain.Hospitalizations;
using Backend.Veteriner.Domain.Products;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Backend.Veteriner.Infrastructure.Persistence.Configurations;

/// <summary>Yatış ilaç talimatı (süreç denetimi bulgu 38).</summary>
public sealed class HospitalizationMedicationOrderConfiguration : IEntityTypeConfiguration<HospitalizationMedicationOrder>
{
    public void Configure(EntityTypeBuilder<HospitalizationMedicationOrder> b)
    {
        b.ToTable("HospitalizationMedicationOrders");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();

        b.Property(x => x.TenantId).IsRequired();
        b.Property(x => x.ClinicId).IsRequired();
        b.Property(x => x.HospitalizationId).IsRequired();
        b.Property(x => x.PetId).IsRequired();
        b.Property(x => x.Name).IsRequired().HasMaxLength(HospitalizationMedicationOrder.NameMaxLength);
        b.Property(x => x.DoseQuantity).HasPrecision(18, 3);
        b.Property(x => x.DoseText).HasMaxLength(HospitalizationMedicationOrder.DoseTextMaxLength);
        b.Property(x => x.Route).HasConversion<int?>();
        b.Property(x => x.IntervalHours).IsRequired();
        b.Property(x => x.FirstDoseAtUtc).IsRequired();
        b.Property(x => x.Notes).HasMaxLength(HospitalizationMedicationOrder.NotesMaxLength);
        b.Property(x => x.CreatedAtUtc).IsRequired();
        b.Property(x => x.CreatedByUserId).IsRequired();
        b.Property(x => x.StopReason).HasMaxLength(HospitalizationMedicationOrder.StopReasonMaxLength);

        b.HasOne<Hospitalization>().WithMany().HasForeignKey(x => x.HospitalizationId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.TenantId, x.HospitalizationId });
    }
}

/// <summary>Talimatın uygulanan ya da atlanan dozu; planlı doza en çok bir geçerli kayıt.</summary>
public sealed class HospitalizationMedicationDoseConfiguration : IEntityTypeConfiguration<HospitalizationMedicationDose>
{
    public void Configure(EntityTypeBuilder<HospitalizationMedicationDose> b)
    {
        b.ToTable("HospitalizationMedicationDoses");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();

        b.Property(x => x.TenantId).IsRequired();
        b.Property(x => x.ClinicId).IsRequired();
        b.Property(x => x.HospitalizationId).IsRequired();
        b.Property(x => x.OrderId).IsRequired();
        b.Property(x => x.ScheduledAtUtc).IsRequired();
        b.Property(x => x.Status).IsRequired().HasConversion<int>();
        b.Property(x => x.PerformedAtUtc).IsRequired();
        b.Property(x => x.PerformedByUserId).IsRequired();
        b.Property(x => x.SkipReason).HasMaxLength(HospitalizationMedicationDose.ReasonMaxLength);
        b.Property(x => x.Note).HasMaxLength(HospitalizationMedicationDose.NoteMaxLength);
        b.Property(x => x.CreatedAtUtc).IsRequired();
        b.Property(x => x.VoidReason).HasMaxLength(HospitalizationMedicationDose.ReasonMaxLength);

        b.HasOne<HospitalizationMedicationOrder>().WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.OrderId, x.ScheduledAtUtc }).IsUnique().HasFilter("[VoidedAtUtc] IS NULL");
        b.HasIndex(x => new { x.TenantId, x.HospitalizationId });
        b.HasIndex(x => x.AdministrationId).HasFilter("[AdministrationId] IS NOT NULL");
    }
}
