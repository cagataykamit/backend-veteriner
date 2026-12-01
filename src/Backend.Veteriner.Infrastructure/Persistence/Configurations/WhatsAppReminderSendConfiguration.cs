using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Reminders;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Backend.Veteriner.Infrastructure.Persistence.Configurations;

public sealed class WhatsAppReminderSendConfiguration : IEntityTypeConfiguration<WhatsAppReminderSend>
{
    public void Configure(EntityTypeBuilder<WhatsAppReminderSend> b)
    {
        b.ToTable("WhatsAppReminderSends");

        b.HasKey(x => x.Id);

        b.Property(x => x.TenantId).IsRequired();
        b.Property(x => x.ClinicId).IsRequired();
        b.Property(x => x.ClientId).IsRequired();
        b.Property(x => x.TargetType).IsRequired().HasConversion<int>();
        b.Property(x => x.TargetId).IsRequired();
        b.Property(x => x.SentByUserId);
        b.Property(x => x.SentByName).IsRequired().HasMaxLength(WhatsAppReminderSend.MaxSentByNameLength);
        b.Property(x => x.SentAtUtc).IsRequired();

        // Liste satırının son gönderimi: hedef kayda göre okunur.
        b.HasIndex(x => new { x.TenantId, x.TargetId, x.SentAtUtc });

        b.HasOne<Clinic>().WithMany().HasForeignKey(x => x.ClinicId).OnDelete(DeleteBehavior.Restrict);
    }
}
