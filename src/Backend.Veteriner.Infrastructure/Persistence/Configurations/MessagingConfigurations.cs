using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Messaging;
using Backend.Veteriner.Domain.Pets;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Backend.Veteriner.Infrastructure.Persistence.Configurations;

/// <summary>Klinik–hasta sahibi konuşması (ADR-060); müşteri ve hasta başına en çok bir açık konuşma.</summary>
public sealed class ConversationConfiguration : IEntityTypeConfiguration<Conversation>
{
    public void Configure(EntityTypeBuilder<Conversation> b)
    {
        b.ToTable("Conversations");
        b.HasKey(x => x.Id);

        b.Property(x => x.Status).HasConversion<int>().IsRequired();
        b.Property(x => x.Turn).HasConversion<int>().IsRequired();
        b.Property(x => x.RowVersion).IsRowVersion();
        b.Ignore(x => x.IsOpen);
        b.Ignore(x => x.HasUnreadForOwner);

        b.HasIndex(x => new { x.TenantId, x.ClinicId, x.ClientId, x.PetId })
            .IsUnique()
            .HasFilter("[Status] = 0")
            .HasDatabaseName("UX_Conversations_OpenTopic");
        b.HasIndex(x => new { x.TenantId, x.ClinicId, x.Status, x.Turn, x.AwaitingSinceUtc });
        b.HasIndex(x => new { x.TenantId, x.ClientId, x.LastMessageAtUtc });

        b.HasOne<Clinic>().WithMany().HasForeignKey(x => x.ClinicId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Client>().WithMany().HasForeignKey(x => x.ClientId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Pet>().WithMany().HasForeignKey(x => x.PetId).OnDelete(DeleteBehavior.Restrict);
    }
}

/// <summary>Zaman çizgisi: mesajlar ve olaylar; sıra numarası konuşma içinde benzersizdir.</summary>
public sealed class ConversationEntryConfiguration : IEntityTypeConfiguration<ConversationEntry>
{
    public void Configure(EntityTypeBuilder<ConversationEntry> b)
    {
        b.ToTable("ConversationEntries");
        b.HasKey(x => x.Id);
        // Kimlik uygulamada üretilir: ekler mesajdan önce bu kimlikle yazılır.
        b.Property(x => x.Id).ValueGeneratedNever();

        b.Property(x => x.Kind).HasConversion<int>().IsRequired();
        b.Property(x => x.Text).HasMaxLength(ConversationEntry.MaxTextLength);
        b.Property(x => x.AuthorName).HasMaxLength(ConversationEntry.NameMaxLength);
        b.Property(x => x.AuthorTitle).HasMaxLength(ConversationEntry.TitleMaxLength);
        b.Property(x => x.TargetName).HasMaxLength(ConversationEntry.NameMaxLength);

        b.HasIndex(x => new { x.ConversationId, x.Sequence }).IsUnique();
        b.HasIndex(x => new { x.TenantId, x.RequestId }).IsUnique().HasFilter("[RequestId] IS NOT NULL");

        b.HasOne<Conversation>().WithMany().HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.Cascade);
    }
}

/// <summary>Kliniğin mesajlaşma anahtarı; klinik başına bir kayıt, kayıt yoksa kapalı.</summary>
public sealed class ClinicMessagingSettingsConfiguration : IEntityTypeConfiguration<ClinicMessagingSettings>
{
    public void Configure(EntityTypeBuilder<ClinicMessagingSettings> b)
    {
        b.ToTable("ClinicMessagingSettings");
        b.HasKey(x => x.Id);
        b.HasIndex(x => new { x.TenantId, x.ClinicId }).IsUnique();
        b.HasOne<Clinic>().WithMany().HasForeignKey(x => x.ClinicId).OnDelete(DeleteBehavior.Restrict);
    }
}
