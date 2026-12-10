using Backend.Veteriner.Domain.CardDocuments;
using Backend.Veteriner.Domain.Clinics;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Backend.Veteriner.Infrastructure.Persistence.Configurations;

public sealed class CardDocumentConfiguration : IEntityTypeConfiguration<CardDocument>
{
    public void Configure(EntityTypeBuilder<CardDocument> b)
    {
        b.ToTable("CardDocuments", t =>
        {
            t.HasCheckConstraint(
                "CK_CardDocuments_Delete_Consistent",
                "([DeletedAtUtc] IS NULL AND [DeletedByUserId] IS NULL) OR ([DeletedAtUtc] IS NOT NULL AND [DeletedByUserId] IS NOT NULL)");
        });

        b.HasKey(x => x.Id);

        b.Property(x => x.TenantId).IsRequired();
        b.Property(x => x.ClinicId).IsRequired();
        b.Property(x => x.Subject).IsRequired();
        b.Property(x => x.SubjectId).IsRequired();
        b.Property(x => x.Category).IsRequired();
        b.Property(x => x.Description).HasMaxLength(CardDocument.MaxDescriptionLength);
        b.Property(x => x.CreatedByUserId).IsRequired();
        b.Property(x => x.CreatedAtUtc).IsRequired();
        b.Property(x => x.DeletedAtUtc);
        b.Property(x => x.DeletedByUserId);

        b.Ignore(x => x.IsDeleted);

        // Kart listesi: kartın silinmemiş belgeleri, yeniden eskiye. Hasta/müşteri bağı çok biçimlidir (yabancı anahtar yok,
        // StoredFile sahibi gibi); kartlar yumuşak silinir.
        b.HasIndex(x => new { x.TenantId, x.Subject, x.SubjectId, x.CreatedAtUtc }).HasFilter("[DeletedAtUtc] IS NULL");

        b.HasOne<Clinic>().WithMany().HasForeignKey(x => x.ClinicId).OnDelete(DeleteBehavior.Restrict);
    }
}
