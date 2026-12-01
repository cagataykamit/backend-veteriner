using Backend.Veteriner.Domain.Appointments;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Products;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Backend.Veteriner.Infrastructure.Persistence.Configurations;

public sealed class ClinicChargeSettingsConfiguration : IEntityTypeConfiguration<ClinicChargeSettings>
{
    public void Configure(EntityTypeBuilder<ClinicChargeSettings> b)
    {
        b.ToTable("ClinicChargeSettings");

        b.HasKey(x => x.Id);

        b.Property(x => x.TenantId).IsRequired();
        b.Property(x => x.ClinicId).IsRequired();
        b.Property(x => x.DefaultExaminationFeeProductId);
        b.Property(x => x.CreatedAtUtc).IsRequired();
        b.Property(x => x.UpdatedAtUtc);
        b.Property(x => x.UpdatedByUserId);

        b.HasIndex(x => new { x.TenantId, x.ClinicId }).IsUnique();

        b.HasOne<Clinic>().WithMany().HasForeignKey(x => x.ClinicId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Product>().WithMany().HasForeignKey(x => x.DefaultExaminationFeeProductId).OnDelete(DeleteBehavior.Restrict);

        b.OwnsMany(x => x.ReasonFees, f =>
        {
            f.ToTable("ClinicReasonExaminationFees");
            f.WithOwner().HasForeignKey("ClinicChargeSettingsId");
            // Gölge kimlik anahtarı: koleksiyona eklenen satır her zaman INSERT olur.
            f.Property<int>("Id").ValueGeneratedOnAdd();
            f.HasKey("Id");
            f.Property(x => x.AppointmentReasonId).IsRequired();
            f.Property(x => x.ProductId).IsRequired();
            f.HasIndex("ClinicChargeSettingsId", nameof(ReasonExaminationFee.AppointmentReasonId)).IsUnique();
            f.HasOne<AppointmentReason>().WithMany().HasForeignKey(x => x.AppointmentReasonId).OnDelete(DeleteBehavior.Restrict);
            f.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Navigation(x => x.ReasonFees).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}
