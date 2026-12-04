using Backend.Veteriner.Domain.Devices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Backend.Veteriner.Infrastructure.Persistence.Configurations;

/// <summary>Cihaz köprüsü (ADR-059 K3, K8).</summary>
public sealed class DeviceBridgeConfiguration : IEntityTypeConfiguration<DeviceBridge>
{
    public void Configure(EntityTypeBuilder<DeviceBridge> b)
    {
        b.ToTable("DeviceBridges", t =>
        {
            t.HasCheckConstraint("CK_DeviceBridges_KeySecretHash_Length", $"DATALENGTH([KeySecretHash]) = {DeviceBridge.SecretHashLength}");
            t.HasCheckConstraint(
                "CK_DeviceBridges_Revoke_Consistent",
                "([RevokedAtUtc] IS NULL AND [RevokedByUserId] IS NULL) OR ([RevokedAtUtc] IS NOT NULL AND [RevokedByUserId] IS NOT NULL)");
        });

        b.HasKey(x => x.Id);
        b.Property(x => x.TenantId).IsRequired();
        b.Property(x => x.ClinicId).IsRequired();
        b.Property(x => x.Name).IsRequired().HasMaxLength(DeviceBridge.MaxNameLength);
        b.Property(x => x.KeyPrefix).IsRequired().HasMaxLength(DeviceBridge.PrefixLength).IsUnicode(false);
        b.Property(x => x.KeySecretHash).IsRequired().HasMaxLength(DeviceBridge.SecretHashLength);
        b.Property(x => x.KeyIssuedAtUtc).IsRequired();
        b.Property(x => x.CreatedByUserId).IsRequired();
        b.Property(x => x.CreatedAtUtc).IsRequired();
        b.Property(x => x.BridgeVersion).HasMaxLength(DeviceBridge.MaxVersionLength);
        b.Property(x => x.MachineName).HasMaxLength(DeviceBridge.MaxMachineNameLength);
        b.Property(x => x.LastError).HasMaxLength(DeviceBridge.MaxErrorLength);
        b.Property(x => x.ListenersJson).HasMaxLength(DeviceBridge.MaxListenersJsonLength);

        // Kimlik doğrulama köprüyü ön ekle (kiracılar arası) bulur; ön ek tüm kiracılarda benzersiz.
        b.HasIndex(x => x.KeyPrefix).IsUnique();
        b.HasIndex(x => new { x.TenantId, x.ClinicId });
    }
}

/// <summary>Cihaz sonucu (ADR-059 K5–K7). Tekrar anahtarı kiracıda benzersiz: aynı içerik ikinci kez kaydolmaz.</summary>
public sealed class DeviceResultConfiguration : IEntityTypeConfiguration<DeviceResult>
{
    public void Configure(EntityTypeBuilder<DeviceResult> b)
    {
        b.ToTable("DeviceResults");

        b.HasKey(x => x.Id);
        b.Property(x => x.TenantId).IsRequired();
        b.Property(x => x.ClinicId).IsRequired();
        b.Property(x => x.BridgeId).IsRequired();
        b.Property(x => x.Kind).IsRequired();
        b.Property(x => x.Status).IsRequired();
        b.Property(x => x.DeviceName).IsRequired().HasMaxLength(DeviceResult.MaxDeviceNameLength);
        b.Property(x => x.Protocol).IsRequired().HasMaxLength(DeviceResult.MaxProtocolLength).IsUnicode(false);
        b.Property(x => x.DedupKey).IsRequired().HasMaxLength(DeviceResult.MaxDedupKeyLength).IsUnicode(false);
        b.Property(x => x.ReceivedAtUtc).IsRequired();
        b.Property(x => x.CreatedAtUtc).IsRequired();
        b.Property(x => x.RawStorageKey).IsRequired().HasMaxLength(DeviceResult.MaxStorageKeyLength).IsUnicode(false);
        b.Property(x => x.RawContentType).IsRequired().HasMaxLength(DeviceResult.MaxContentTypeLength).IsUnicode(false);
        b.Property(x => x.RawSizeBytes).IsRequired();
        b.Property(x => x.RawSha256).IsRequired().HasMaxLength(DeviceResult.Sha256HexLength).IsFixedLength().IsUnicode(false);
        b.Property(x => x.IsParsed).IsRequired();
        b.Property(x => x.CandidateCodes).HasMaxLength(DeviceResult.MaxCandidateCodesLength);
        b.Property(x => x.DevicePatientId).HasMaxLength(DeviceResult.MaxDevicePatientIdLength);
        b.Property(x => x.DevicePatientName).HasMaxLength(DeviceResult.MaxDevicePatientNameLength);
        b.Property(x => x.TestName).HasMaxLength(DeviceResult.MaxTestNameLength);
        b.Property(x => x.ParsedJson);
        b.Property(x => x.StudyInstanceUid).HasMaxLength(DeviceResult.MaxUidLength).IsUnicode(false);
        b.Property(x => x.SopInstanceUid).HasMaxLength(DeviceResult.MaxUidLength).IsUnicode(false);
        b.Property(x => x.DicomModality).HasMaxLength(DeviceResult.MaxDicomModalityLength).IsUnicode(false);
        b.Property(x => x.PreviewStorageKey).HasMaxLength(DeviceResult.MaxStorageKeyLength).IsUnicode(false);
        b.Property(x => x.PreviewSha256).HasMaxLength(DeviceResult.Sha256HexLength).IsFixedLength().IsUnicode(false);
        b.Property(x => x.MatchCode).HasMaxLength(DeviceMatchCode.CodeLength).IsUnicode(false);
        b.Property(x => x.DismissNote).HasMaxLength(DeviceResult.MaxNoteLength);
        b.Ignore(x => x.HasPreview);
        b.Ignore(x => x.CandidateCodeList);

        b.Property(x => x.RowVersion)
            .IsRowVersion()
            .IsConcurrencyToken();

        b.HasIndex(x => new { x.TenantId, x.DedupKey }).IsUnique();
        b.HasIndex(x => new { x.TenantId, x.ClinicId, x.Status, x.ReceivedAtUtc });
        b.HasIndex(x => new { x.TenantId, x.PetId, x.StudyInstanceUid });
    }
}

/// <summary>Cihaz numarası (ADR-059 K4): numara ve sıra kiracıda benzersiz; hastanın tek kalıcı numarası, istemin tek numarası.</summary>
public sealed class DeviceMatchCodeConfiguration : IEntityTypeConfiguration<DeviceMatchCode>
{
    public void Configure(EntityTypeBuilder<DeviceMatchCode> b)
    {
        b.ToTable("DeviceMatchCodes");

        b.HasKey(x => x.Id);
        b.Property(x => x.TenantId).IsRequired();
        b.Property(x => x.Sequence).IsRequired();
        b.Property(x => x.Code).IsRequired().HasMaxLength(DeviceMatchCode.CodeLength).IsFixedLength().IsUnicode(false);
        b.Property(x => x.PetId).IsRequired();
        b.Property(x => x.CreatedByUserId).IsRequired();
        b.Property(x => x.CreatedAtUtc).IsRequired();
        b.Ignore(x => x.IsLabRequestCode);

        b.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
        b.HasIndex(x => new { x.TenantId, x.Sequence }).IsUnique();
        b.HasIndex(x => new { x.TenantId, x.PetId })
            .IsUnique()
            .HasFilter("[LabResultId] IS NULL")
            .HasDatabaseName("IX_DeviceMatchCodes_TenantId_PetId_PetCode");
        b.HasIndex(x => new { x.TenantId, x.LabResultId })
            .IsUnique()
            .HasFilter("[LabResultId] IS NOT NULL");
    }
}
