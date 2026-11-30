using Backend.Veteriner.Domain.Catalog;
using Backend.Veteriner.Domain.Pets;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Backend.Veteriner.Infrastructure.Persistence.Configurations;

public sealed class PetConfiguration : IEntityTypeConfiguration<Pet>
{
    public void Configure(EntityTypeBuilder<Pet> b)
    {
        b.ToTable("Pets");

        b.HasKey(x => x.Id);

        b.Property(x => x.TenantId)
            .IsRequired();

        b.Property(x => x.ClientId)
            .IsRequired();

        b.Property(x => x.Name)
            .IsRequired()
            .HasMaxLength(200);

        b.Property(x => x.SpeciesId)
            .IsRequired();

        b.Property(x => x.Breed)
            .HasMaxLength(150);

        b.Property(x => x.BreedId).IsRequired(false);
        b.Property(x => x.ColorId).IsRequired(false);
        b.Property(x => x.PatternId).IsRequired(false);

        b.Property(x => x.Weight)
            .HasColumnType("decimal(6,2)");

        b.Property(x => x.Notes)
            .HasMaxLength(2000);

        b.Property(x => x.MicrochipNumber)
            .HasMaxLength(50);

        b.Property(x => x.PassportOrTagNumber)
            .HasMaxLength(50);

        b.Property(x => x.SpecialProtocolNumber)
            .HasMaxLength(50);

        b.Property(x => x.HbsAnimalId)
            .HasMaxLength(Pet.MaxHbsAnimalIdLength);

        // null = bilinmiyor (hızlı kayıt ve içe aktarmada varsayılan).
        b.Property(x => x.IsNeutered);

        b.Property(x => x.BirthDateIsApproximate)
            .IsRequired()
            .HasDefaultValue(false);

        b.Property(x => x.AlertFlags)
            .IsRequired()
            .HasConversion<int>()
            .HasDefaultValue(PetAlertFlags.None);

        b.Property(x => x.AlertNote)
            .HasMaxLength(Pet.MaxAlertNoteLength);

        b.Property(x => x.Gender)
            .HasConversion<int>();

        // Mevcut satırlar Aktif kabul edilir (ADR-020 S5).
        b.Property(x => x.Status)
            .IsRequired()
            .HasConversion<int>()
            .HasDefaultValue(PetStatus.Active);

        b.Property(x => x.DeceasedOn);

        b.Property(x => x.RowVersion)
            .IsRowVersion()
            .IsConcurrencyToken();

        b.Property(x => x.BirthDate);

        b.HasOne(x => x.Species)
            .WithMany()
            .HasForeignKey(x => x.SpeciesId)
            .OnDelete(DeleteBehavior.Restrict);

        b.HasOne(x => x.BreedRef)
            .WithMany()
            .HasForeignKey(x => x.BreedId)
            .OnDelete(DeleteBehavior.SetNull);

        b.HasOne(x => x.ColorRef)
            .WithMany()
            .HasForeignKey(x => x.ColorId)
            .OnDelete(DeleteBehavior.SetNull);

        // Renk satırları silinmez; ikinci SET NULL yolu SQL Server'da çoklu kademe hatası verir.
        b.HasOne(x => x.PatternRef)
            .WithMany()
            .HasForeignKey(x => x.PatternId)
            .OnDelete(DeleteBehavior.Restrict);

        // Yumuşak silme (ADR-054); mevcut satırlar silinmemiş kalır.
        b.Property(x => x.DeletedAtUtc);
        b.Property(x => x.DeletedByUserId);
        b.Property(x => x.DeletedWithClient)
            .IsRequired()
            .HasDefaultValue(false);

        b.HasIndex(x => x.TenantId);
        b.HasIndex(x => new { x.TenantId, x.ClientId });
        b.HasIndex(x => new { x.TenantId, x.Status });
        b.HasIndex(x => x.SpeciesId);
        b.HasIndex(x => x.ColorId);
        b.HasIndex(x => x.PatternId);
    }
}
