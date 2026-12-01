using Ardalis.Specification;
using Backend.Veteriner.Application.Imports.Validation;
using Backend.Veteriner.Domain.Appointments;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Imports;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Vaccinations;

namespace Backend.Veteriner.Application.Imports.Specs;

/// <summary>Önizleme toplulaştırması için sorunu olan satır: tablo, doğrulama durumu ve sorunları.</summary>
public sealed record ImportIssueRow(ImportTable Table, ImportRowValidationStatus Status, string? IssuesJson);

/// <summary>Sorunu olan satırların tablo, durum ve <c>IssuesJson</c> değerleri (önizleme sorun sayıları ve aktarılmayacak nedenleri).</summary>
public sealed class ImportIssueRowsSpec : Specification<ImportBatchRow, ImportIssueRow>
{
    public ImportIssueRowsSpec(Guid batchId)
    {
        Query.AsNoTracking();
        Query.Where(r => r.BatchId == batchId && r.IssuesJson != null);
        Query.Select(r => new ImportIssueRow(r.Table, r.ValidationStatus, r.IssuesJson));
    }
}

/// <summary>Satır numarası ve normalize değerler.</summary>
public sealed record ImportNormalizedRowInfo(int RowNumber, string? NormalizedJson);

/// <summary>Bakiye farkı olan müşteri satırları (sorununda <c>Imports.BalanceDifference</c> geçen; ADR-051 önizleme listesi).</summary>
public sealed class ImportBalanceDifferenceRowsSpec : Specification<ImportBatchRow, ImportNormalizedRowInfo>
{
    public ImportBalanceDifferenceRowsSpec(Guid batchId)
    {
        var code = ImportRules.BalanceDifference.Code;
        Query.AsNoTracking();
        Query.Where(r => r.BatchId == batchId && r.Table == ImportTable.Customers && r.IssuesJson != null && r.IssuesJson.Contains(code));
        Query.Select(r => new ImportNormalizedRowInfo(r.RowNumber, r.NormalizedJson));
    }
}

/// <summary>Açılış bakiyesi taşıyan müşteri satırları (devir toplamı, §12.5): normalize JSON yalnız dolu alanları yazar.</summary>
public sealed class ImportOpeningBalanceRowsSpec : Specification<ImportBatchRow, ImportNormalizedRowInfo>
{
    public ImportOpeningBalanceRowsSpec(Guid batchId)
    {
        Query.AsNoTracking();
        Query.Where(r => r.BatchId == batchId && r.Table == ImportTable.Customers && r.NormalizedJson != null
                         && r.NormalizedJson.Contains("\"openingBalance\""));
        Query.Select(r => new ImportNormalizedRowInfo(r.RowNumber, r.NormalizedJson));
    }
}

/// <summary>Bir tablonun hazırlık satırı: satır numarası ve dosyadaki değerler.</summary>
public sealed record ImportSourceRowInfo(int RowNumber, string? SourceJson);

/// <summary>Tablonun hazırlık satırları (yalnız satır numarası ve <c>SourceJson</c>; belirsiz hasta adayları için).</summary>
public sealed class ImportTableSourceRowsSpec : Specification<ImportBatchRow, ImportSourceRowInfo>
{
    public ImportTableSourceRowsSpec(Guid batchId, ImportTable table)
    {
        Query.AsNoTracking();
        Query.Where(r => r.BatchId == batchId && r.Table == table);
        Query.Select(r => new ImportSourceRowInfo(r.RowNumber, r.SourceJson));
    }
}

/// <summary>Hazırlık satırı: tablo, satır numarası ve dosyadaki değerler.</summary>
public sealed record ImportTableSourceRowInfo(ImportTable Table, int RowNumber, string? SourceJson);

/// <summary>
/// Belirsiz hasta grubuna düşen satırlar (sorununda <see cref="ImportRules.AmbiguousPetReferencePrefix"/> geçen): yalnız tablo,
/// satır numarası ve <c>SourceJson</c>; sıra tablo, satır.
/// </summary>
public sealed class ImportAmbiguousPetRowsSpec : Specification<ImportBatchRow, ImportTableSourceRowInfo>
{
    public ImportAmbiguousPetRowsSpec(Guid batchId)
    {
        Query.AsNoTracking();
        Query.Where(r => r.BatchId == batchId && r.IssuesJson != null && r.IssuesJson.Contains(ImportRules.AmbiguousPetReferencePrefix));
        Query.OrderBy(r => r.Table).ThenBy(r => r.RowNumber);
        Query.Select(r => new ImportTableSourceRowInfo(r.Table, r.RowNumber, r.SourceJson));
    }
}

/// <summary>Önizleme toplulaştırması için: sorunu olan satırların <c>IssuesJson</c> değerleri (yalnız tek sütun).</summary>
public sealed class ImportIssuesJsonSpec : Specification<ImportBatchRow, string?>
{
    public ImportIssuesJsonSpec(Guid batchId)
    {
        Query.AsNoTracking();
        Query.Where(r => r.BatchId == batchId && r.IssuesJson != null);
        Query.Select(r => r.IssuesJson);
    }
}

/// <summary>
/// Hatırlatma etkisi için: bir tablonun (aşı veya randevu) hatasız satırlarının <c>NormalizedJson</c> değerleri (yalnız tek
/// sütun).
/// </summary>
public sealed class ImportVaccinationNormalizedJsonSpec : Specification<ImportBatchRow, string?>
{
    public ImportVaccinationNormalizedJsonSpec(Guid batchId, ImportTable table = ImportTable.Vaccinations)
    {
        Query.AsNoTracking();
        Query.Where(r => r.BatchId == batchId
                         && r.Table == table
                         && r.ValidationStatus != ImportRowValidationStatus.Error
                         && r.NormalizedJson != null);
        Query.Select(r => r.NormalizedJson);
    }
}

/// <summary>Partinin içe aktardığı, hâlâ planlı randevular: hasta ve başlangıç (gerçek randevu hatırlatma etkisi).</summary>
public sealed class ImportedAppointmentStartSpec : Specification<Appointment, ImportedAppointmentStart>
{
    public ImportedAppointmentStartSpec(Guid tenantId, Guid batchId)
    {
        Query.AsNoTracking();
        Query.Where(a => a.TenantId == tenantId && a.ImportBatchId == batchId && a.Status == AppointmentStatus.Scheduled);
        Query.Select(a => new ImportedAppointmentStart(a.PetId, a.ScheduledAtUtc));
    }
}

/// <summary>Partinin içe aktardığı uygulanmış aşılar: hasta ve sonraki aşı tarihi (gerçek hatırlatma etkisi).</summary>
public sealed class ImportedVaccinationDueSpec : Specification<Vaccination, ImportedVaccinationDue>
{
    public ImportedVaccinationDueSpec(Guid tenantId, Guid batchId)
    {
        Query.AsNoTracking();
        Query.Where(v => v.TenantId == tenantId && v.ImportBatchId == batchId && v.Status == VaccinationStatus.Applied);
        Query.Select(v => new ImportedVaccinationDue(v.PetId, v.DueAtUtc));
    }
}

/// <summary>Hastaların bugünkü sahibi (tek sorgu; kimlikler tek JSON parametresiyle).</summary>
public sealed class ImportPetOwnersSpec : Specification<Pet, ImportPetOwner>
{
    public ImportPetOwnersSpec(Guid tenantId, IReadOnlyCollection<Guid> petIds)
    {
        var ids = petIds.ToArray();
        Query.AsNoTracking();
        Query.Where(p => p.TenantId == tenantId && ids.Contains(p.Id));
        Query.Select(p => new ImportPetOwner(p.Id, p.ClientId));
    }
}

/// <summary>Müşterilerin e-postası (yalnız e-posta var mı bilgisi için).</summary>
public sealed class ImportClientEmailsSpec : Specification<Client, ImportClientEmail>
{
    public ImportClientEmailsSpec(Guid tenantId, IReadOnlyCollection<Guid> clientIds)
    {
        var ids = clientIds.ToArray();
        Query.AsNoTracking();
        Query.Where(c => c.TenantId == tenantId && ids.Contains(c.Id));
        Query.Select(c => new ImportClientEmail(c.Id, c.Email));
    }
}

/// <summary>
/// Satır listesi süzgeci. <paramref name="validationStatus"/>/<paramref name="applyStatus"/> en çok biri dolu olur;
/// <paramref name="issueCodeFragment"/> <see cref="Validation.ImportIssueJson.CodeFragment"/> çıktısıdır.
/// <paramref name="page"/> ve <paramref name="pageSize"/> verilmezse sayfalama yoktur (toplam sayımı için).
/// </summary>
public sealed class ImportBatchRowsFilteredSpec : Specification<ImportBatchRow>
{
    public ImportBatchRowsFilteredSpec(
        Guid batchId,
        ImportTable? table,
        ImportRowValidationStatus? validationStatus,
        ImportRowApplyStatus? applyStatus,
        string? issueCodeFragment,
        int? page = null,
        int? pageSize = null,
        bool willSkip = false)
    {
        Query.AsNoTracking();
        Query.Where(r => r.BatchId == batchId);

        if (table is { } t)
            Query.Where(r => r.Table == t);
        if (validationStatus is { } v)
            Query.Where(r => r.ValidationStatus == v);
        if (applyStatus is { } a)
            Query.Where(r => r.ApplyStatus == a);
        if (willSkip)
            WhereWillSkip(Query);
        if (issueCodeFragment is not null)
            Query.Where(r => r.IssuesJson != null && r.IssuesJson.Contains(issueCodeFragment));

        if (page is { } p && pageSize is { } size)
        {
            Query.OrderBy(r => r.Table).ThenBy(r => r.RowNumber)
                .Skip((p - 1) * size)
                .Take(size);
        }
    }

    /// <summary>Doğrulamada bilerek atlanacak satır: hatasız ve normalize eylemi <c>Skip</c> (önizleme "atlanacak" sayısı).</summary>
    internal static void WhereWillSkip(ISpecificationBuilder<ImportBatchRow> query)
        => query.Where(r => r.ValidationStatus != ImportRowValidationStatus.Error
                            && r.NormalizedJson != null
                            && r.NormalizedJson.Contains(SkipActionFragment));

    /// <summary><c>NormalizedJson</c> içinde atlama eylemi (<c>ImportNormalizedJson</c>: camelCase, enum metin).</summary>
    private const string SkipActionFragment = "\"action\":\"Skip\"";
}

/// <summary>Atlanacak satırlar raporu (§7.8 <c>rows=skipped</c>): bilerek atlanacak satırlar, isteğe bağlı neden koduyla.</summary>
public sealed class ImportSkippedRowsSpec : Specification<ImportBatchRow>
{
    public ImportSkippedRowsSpec(Guid batchId, string? issueCodeFragment)
    {
        Query.AsNoTracking();
        Query.Where(r => r.BatchId == batchId);
        ImportBatchRowsFilteredSpec.WhereWillSkip(Query);
        if (issueCodeFragment is not null)
            Query.Where(r => r.IssuesJson != null && r.IssuesJson.Contains(issueCodeFragment));
        Query.OrderBy(r => r.Table).ThenBy(r => r.RowNumber);
    }
}

/// <summary>Hata raporu satırları: doğrulaması hatalı veya uygulaması başarısız satırlar, tablo ve satır sırasıyla.</summary>
public sealed class ImportErrorRowsSpec : Specification<ImportBatchRow>
{
    public ImportErrorRowsSpec(Guid batchId)
    {
        Query.AsNoTracking();
        Query.Where(r => r.BatchId == batchId
                         && (r.ValidationStatus == ImportRowValidationStatus.Error
                             || r.ApplyStatus == ImportRowApplyStatus.Failed));
        Query.OrderBy(r => r.Table).ThenBy(r => r.RowNumber);
    }
}
