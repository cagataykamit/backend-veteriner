using Backend.Veteriner.Domain.OwnerPortal;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Backend.Veteriner.Infrastructure.Persistence.Configurations;

/// <summary>
/// Sonucun hasta sahibiyle paylaşımı (PORTAL-012). Sonuç lab ya da görüntüleme olabildiği için sonuca yabancı anahtar yoktur
/// (dosya katmanındaki sahip deseni); sonuç başına tek satır benzersiz indeksle sağlanır.
/// </summary>
public sealed class OwnerResultShareConfiguration : IEntityTypeConfiguration<OwnerResultShare>
{
    public void Configure(EntityTypeBuilder<OwnerResultShare> b)
    {
        b.ToTable("OwnerResultShares");

        b.HasKey(x => x.Id);

        b.Property(x => x.TenantId).IsRequired();
        b.Property(x => x.ClinicId).IsRequired();
        b.Property(x => x.PetId).IsRequired();
        b.Property(x => x.Kind).IsRequired();
        b.Property(x => x.ResultId).IsRequired();
        b.Property(x => x.IsShared).IsRequired();
        b.Property(x => x.OwnerNote).HasMaxLength(OwnerResultShare.OwnerNoteMaxLength);
        b.Property(x => x.SharedAtUtc);
        b.Property(x => x.SharedByUserId);
        b.Property(x => x.UnsharedAtUtc);
        b.Property(x => x.UnsharedByUserId);
        b.Property(x => x.CreatedAtUtc).IsRequired();
        b.Property(x => x.UpdatedAtUtc);
        b.Property(x => x.RowVersion).IsRowVersion();

        b.HasIndex(x => new { x.TenantId, x.Kind, x.ResultId }).IsUnique();

        // Portal: hayvanın paylaşılmış sonuçları.
        b.HasIndex(x => new { x.TenantId, x.PetId, x.IsShared });
    }
}
