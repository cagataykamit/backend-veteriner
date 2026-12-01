using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.WhatsApp;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Backend.Veteriner.Infrastructure.Persistence.Configurations;

public sealed class WhatsAppConnectionConfiguration : IEntityTypeConfiguration<WhatsAppConnection>
{
    public void Configure(EntityTypeBuilder<WhatsAppConnection> b)
    {
        b.ToTable("WhatsAppConnections");

        b.HasKey(x => x.Id);
        b.Property(x => x.TenantId).IsRequired();
        b.Property(x => x.ClinicId).IsRequired();
        b.Property(x => x.Method).IsRequired().HasConversion<int>();
        b.Property(x => x.Status).IsRequired().HasConversion<int>();
        b.Property(x => x.PhoneNumberId).IsUnicode(false).HasMaxLength(WhatsAppConnection.MaxIdLength);
        b.Property(x => x.BusinessAccountId).IsUnicode(false).HasMaxLength(WhatsAppConnection.MaxIdLength);
        b.Property(x => x.DisplayPhoneNumber).HasMaxLength(WhatsAppConnection.MaxIdLength);
        b.Property(x => x.VerifiedName).HasMaxLength(WhatsAppConnection.MaxNameLength);
        b.Property(x => x.QualityRating).IsUnicode(false).HasMaxLength(WhatsAppConnection.MaxIdLength);

        // Data Protection çıktısı (base64url); boyutu belirtece göre değişir.
        b.Property(x => x.ProtectedAccessToken).IsUnicode(false);
        b.Property(x => x.AccessTokenLast4).IsUnicode(false).HasMaxLength(4);
        b.Property(x => x.ProtectedAppSecret).IsUnicode(false);

        b.Property(x => x.WebhookKey).IsRequired().IsUnicode(false).HasMaxLength(64);
        b.Property(x => x.WebhookVerifyToken).IsRequired().IsUnicode(false).HasMaxLength(64);
        b.Property(x => x.AppointmentTemplateName).IsRequired().IsUnicode(false).HasMaxLength(WhatsAppConnection.MaxTemplateNameLength);
        b.Property(x => x.VaccinationTemplateName).IsRequired().IsUnicode(false).HasMaxLength(WhatsAppConnection.MaxTemplateNameLength);
        b.Property(x => x.TemplateLanguage).IsRequired().IsUnicode(false).HasMaxLength(WhatsAppConnection.MaxLanguageLength);
        b.Property(x => x.OptInDeclarationVersion).IsUnicode(false).HasMaxLength(20);
        b.Property(x => x.SendingBlockedReason).HasMaxLength(WhatsAppConnection.MaxMessageLength);
        b.Property(x => x.LastVerificationMessage).HasMaxLength(WhatsAppConnection.MaxMessageLength);
        b.Property(x => x.CreatedAtUtc).IsRequired();
        b.Property(x => x.RowVersion).IsRowVersion().IsConcurrencyToken();

        b.HasIndex(x => new { x.TenantId, x.ClinicId }).IsUnique();
        b.HasIndex(x => x.WebhookKey).IsUnique();

        b.HasOne<Clinic>().WithMany().HasForeignKey(x => x.ClinicId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class WhatsAppMessageConfiguration : IEntityTypeConfiguration<WhatsAppMessage>
{
    public void Configure(EntityTypeBuilder<WhatsAppMessage> b)
    {
        b.ToTable("WhatsAppMessages");

        b.HasKey(x => x.Id);
        b.Property(x => x.TenantId).IsRequired();
        b.Property(x => x.ClinicId).IsRequired();
        b.Property(x => x.Kind).IsRequired().HasConversion<int>();
        b.Property(x => x.Status).IsRequired().HasConversion<int>();
        b.Property(x => x.RecipientPhone).IsRequired().IsUnicode(false).HasMaxLength(WhatsAppMessage.MaxPhoneLength);
        b.Property(x => x.TemplateName).IsRequired().IsUnicode(false).HasMaxLength(WhatsAppConnection.MaxTemplateNameLength);
        b.Property(x => x.TemplateLanguage).IsRequired().IsUnicode(false).HasMaxLength(WhatsAppConnection.MaxLanguageLength);
        b.Property(x => x.ParametersJson).IsRequired().HasMaxLength(WhatsAppMessage.MaxParametersLength);
        b.Property(x => x.DedupeKey).IsRequired().IsUnicode(false).HasMaxLength(WhatsAppMessage.MaxDedupeKeyLength);
        b.Property(x => x.ProviderMessageId).IsUnicode(false).HasMaxLength(WhatsAppMessage.MaxProviderMessageIdLength);
        b.Property(x => x.LastErrorCode).IsUnicode(false).HasMaxLength(50);
        b.Property(x => x.LastErrorMessage).HasMaxLength(WhatsAppMessage.MaxErrorLength);
        b.Property(x => x.CreatedAtUtc).IsRequired();

        b.HasIndex(x => new { x.TenantId, x.DedupeKey }).IsUnique();
        b.HasIndex(x => new { x.TenantId, x.ProviderMessageId }).HasFilter("[ProviderMessageId] IS NOT NULL");
        b.HasIndex(x => new { x.TenantId, x.ClinicId, x.Status, x.NextAttemptAtUtc });
        b.HasIndex(x => new { x.TenantId, x.ClinicId, x.CreatedAtUtc });
        b.HasIndex(x => new { x.TenantId, x.Kind, x.SourceEntityId });
        b.HasIndex(x => new { x.TenantId, x.ClientId });

        b.HasOne<Clinic>().WithMany().HasForeignKey(x => x.ClinicId).OnDelete(DeleteBehavior.Cascade);
    }
}
