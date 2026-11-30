using Backend.Veteriner.Domain.Appointments;
using Backend.Veteriner.Domain.Imports;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Backend.Veteriner.Infrastructure.Persistence.Configurations;

public sealed class AppointmentConfiguration : IEntityTypeConfiguration<Appointment>
{
    public void Configure(EntityTypeBuilder<Appointment> b)
    {
        b.ToTable("Appointments");

        b.HasKey(x => x.Id);

        b.Property(x => x.TenantId)
            .IsRequired();

        b.Property(x => x.ClinicId)
            .IsRequired();

        b.Property(x => x.PetId)
            .IsRequired();

        b.Property(x => x.ScheduledAtUtc)
            .IsRequired();

        b.Property(x => x.DurationMinutes)
            .IsRequired()
            .HasDefaultValue(Appointment.DefaultDurationMinutes);

        b.Property(x => x.AppointmentType)
            .IsRequired()
            .HasConversion<int>();

        b.Property(x => x.Status)
            .IsRequired()
            .HasConversion<int>();

        b.Property(x => x.Notes)
            .HasMaxLength(Appointment.MaxNotesLength);

        // Gerekçeli kural aşma (süreç denetimi bulgu 5/52): bayrak kümesi int, gerekçe sınırlı metin.
        b.Property(x => x.OverriddenRules).IsRequired().HasConversion<int>().HasDefaultValue(AppointmentRuleOverrides.None);
        b.Property(x => x.OverrideReason).HasMaxLength(Appointment.OverrideReasonMaxLength);

        b.Property(x => x.ReasonId);
        b.Property(x => x.VeterinarianUserId);
        b.Property(x => x.OwnerConfirmedAtUtc);

        b.Property(x => x.MutationSequence)
            .IsRequired()
            .HasDefaultValue(0L)
            .IsConcurrencyToken();

        b.HasIndex(x => x.TenantId);
        b.HasIndex(x => new { x.TenantId, x.ScheduledAtUtc });
        b.HasIndex(x => new { x.TenantId, x.ClinicId });
        // Bugünkü durum sayımları (GROUP BY Status) ve klinik + tarih aralığı; Status son kolonda kapsayıcı tarama.
        b.HasIndex(x => new { x.TenantId, x.ClinicId, x.ScheduledAtUtc, x.Status });
        b.HasIndex(x => new { x.TenantId, x.PetId });
        // Hekim bazlı çakışma ve müsaitlik (ADR-042 K3).
        b.HasIndex(x => new { x.TenantId, x.VeterinarianUserId, x.ScheduledAtUtc });

        b.HasOne<AppointmentReason>()
            .WithMany()
            .HasForeignKey(x => x.ReasonId)
            .OnDelete(DeleteBehavior.Restrict);

        // Oda ve cihaz (ADR-053): kapasite denetimi kaynağı kullanan randevuları tarihle arar.
        b.Ignore(x => x.Resources);
        b.Property(x => x.RoomResourceId);
        b.Property(x => x.EquipmentResourceId);
        b.HasIndex(x => new { x.TenantId, x.RoomResourceId, x.ScheduledAtUtc }).HasFilter("[RoomResourceId] IS NOT NULL");
        b.HasIndex(x => new { x.TenantId, x.EquipmentResourceId, x.ScheduledAtUtc }).HasFilter("[EquipmentResourceId] IS NOT NULL");
        b.HasOne<AppointmentResource>()
            .WithMany()
            .HasForeignKey(x => x.RoomResourceId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);
        b.HasOne<AppointmentResource>()
            .WithMany()
            .HasForeignKey(x => x.EquipmentResourceId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);
        // Dashboard clinic-scope: TenantId+ClinicId seek, PetId DISTINCT/GROUP BY, ScheduledAtUtc MAX (covering).
        b.HasIndex(x => new { x.TenantId, x.ClinicId, x.PetId })
            .IncludeProperties(x => x.ScheduledAtUtc);

        // İçe aktarılan gelecek randevular (ADR-048 T5): hatırlatma dışlaması ve parti geri alması bu indeksten okur.
        b.Property(x => x.ImportBatchId);
        b.HasIndex(x => x.ImportBatchId).HasFilter("[ImportBatchId] IS NOT NULL");
        b.HasOne<ImportBatch>()
            .WithMany()
            .HasForeignKey(x => x.ImportBatchId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);
    }
}
