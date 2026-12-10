using Backend.Veteriner.Domain.ClientContactNotes;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Clinics;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Backend.Veteriner.Infrastructure.Persistence.Configurations;

public sealed class ClientContactNoteConfiguration : IEntityTypeConfiguration<ClientContactNote>
{
    public void Configure(EntityTypeBuilder<ClientContactNote> b)
    {
        b.ToTable("ClientContactNotes", t =>
        {
            t.HasCheckConstraint(
                "CK_ClientContactNotes_Delete_Consistent",
                "([DeletedAtUtc] IS NULL AND [DeletedByUserId] IS NULL) OR ([DeletedAtUtc] IS NOT NULL AND [DeletedByUserId] IS NOT NULL)");
            t.HasCheckConstraint(
                "CK_ClientContactNotes_FollowUpDone_Consistent",
                "([FollowUpDoneAtUtc] IS NULL AND [FollowUpDoneByUserId] IS NULL) OR ([FollowUpDoneAtUtc] IS NOT NULL AND [FollowUpDoneByUserId] IS NOT NULL AND [FollowUpOn] IS NOT NULL)");
        });

        b.HasKey(x => x.Id);

        b.Property(x => x.TenantId).IsRequired();
        b.Property(x => x.ClinicId).IsRequired();
        b.Property(x => x.ClientId).IsRequired();
        b.Property(x => x.PetId);
        b.Property(x => x.ContactedAtUtc).IsRequired();
        b.Property(x => x.Channel).IsRequired();
        b.Property(x => x.Text).IsRequired().HasMaxLength(ClientContactNote.MaxTextLength);
        b.Property(x => x.FollowUpOn);
        b.Property(x => x.FollowUpDoneAtUtc);
        b.Property(x => x.FollowUpDoneByUserId);
        b.Property(x => x.CreatedByUserId).IsRequired();
        b.Property(x => x.CreatedAtUtc).IsRequired();
        b.Property(x => x.UpdatedByUserId);
        b.Property(x => x.UpdatedAtUtc);
        b.Property(x => x.DeletedAtUtc);
        b.Property(x => x.DeletedByUserId);

        b.Ignore(x => x.IsDeleted);

        // Kart listesi: müşterinin silinmemiş notları, görüşme zamanına göre yeniden eskiye.
        b.HasIndex(x => new { x.TenantId, x.ClientId, x.ContactedAtUtc }).HasFilter("[DeletedAtUtc] IS NULL");

        // Bugün "Tekrar ara" açık işi: klinikte günü gelmiş, kapatılmamış hatırlatmalar (ClientContactNote.FollowUpDueOn).
        b.HasIndex(x => new { x.TenantId, x.ClinicId, x.FollowUpOn })
            .HasFilter("[DeletedAtUtc] IS NULL AND [FollowUpOn] IS NOT NULL AND [FollowUpDoneAtUtc] IS NULL")
            .HasDatabaseName("IX_ClientContactNotes_DueFollowUps");

        // Müşteri ve hasta kalıcı silinmez (ADR-054); içe aktarma geri alması notlu müşteriyi bırakır (HasContactNotes).
        b.HasOne<Client>().WithMany().HasForeignKey(x => x.ClientId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Clinic>().WithMany().HasForeignKey(x => x.ClinicId).OnDelete(DeleteBehavior.Restrict);
    }
}
