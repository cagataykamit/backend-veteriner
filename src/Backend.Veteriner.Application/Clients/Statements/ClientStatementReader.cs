using Backend.Veteriner.Application.Charges.Specs;
using Backend.Veteriner.Application.ClientCredits;
using Backend.Veteriner.Application.Clients.Specs;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Clinics.Specs;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Time;
using Backend.Veteriner.Application.ImportedRecords;
using Backend.Veteriner.Application.Payments.Specs;
using Backend.Veteriner.Application.Pets.Specs;
using Backend.Veteriner.Application.Reports;
using Backend.Veteriner.Application.Tenants.Specs;
using Backend.Veteriner.Domain.Charges;
using Backend.Veteriner.Domain.ClientCredits;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Imports;
using Backend.Veteriner.Domain.Payments;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Tenants;

namespace Backend.Veteriner.Application.Clients.Statements;

/// <summary>Belgeyi düzenleyen: tek klinik kapsamında klinik, birden çok klinikte kiracı (işletme) adı.</summary>
public sealed record ClientStatementIssuer(string Name, string? Phone, string? Address);

/// <summary>Ekstre ve onu PDF/e-posta/WhatsApp'a taşımak için gereken müşteri ve düzenleyen bilgisi.</summary>
public sealed record ClientStatementDocument(ClientStatementDto Statement, ClientStatementIssuer Issuer, Client Client);

/// <summary>
/// Hesap ekstresini (M4) okur: kapsam bakiye ucuyla aynı çözümleyicidir (aktif klinik bağlamı varsa o klinik, yoksa
/// erişilebilir klinikler). Hesap kuralı <see cref="ClientStatementLedger"/> içindedir; burada yalnız veri yüklenir.
/// </summary>
public sealed class ClientStatementReader
{
    /// <summary>Yazdırılabilir belge sınırı; rapor PDF tavanıyla aynı.</summary>
    public const int MaxLines = ReportsSharedLimits.MaxPdfExportRows;

    private readonly ITenantContext _tenantContext;
    private readonly IClinicContext _clinicContext;
    private readonly IClinicReadScopeResolver _clinicScopeResolver;
    private readonly IReadRepository<Client> _clients;
    private readonly IReadRepository<Charge> _charges;
    private readonly IReadRepository<Payment> _payments;
    private readonly IReadRepository<ClientCredit> _credits;
    private readonly IReadRepository<Pet> _pets;
    private readonly IReadRepository<ImportedAccountEntry> _legacyEntries;
    private readonly IReadRepository<Clinic> _clinics;
    private readonly IReadRepository<Tenant> _tenants;
    private readonly TimeProvider _timeProvider;

    public ClientStatementReader(
        ITenantContext tenantContext,
        IClinicContext clinicContext,
        IClinicReadScopeResolver clinicScopeResolver,
        IReadRepository<Client> clients,
        IReadRepository<Charge> charges,
        IReadRepository<Payment> payments,
        IReadRepository<ClientCredit> credits,
        IReadRepository<Pet> pets,
        IReadRepository<ImportedAccountEntry> legacyEntries,
        IReadRepository<Clinic> clinics,
        IReadRepository<Tenant> tenants,
        TimeProvider timeProvider)
    {
        _tenantContext = tenantContext;
        _clinicContext = clinicContext;
        _clinicScopeResolver = clinicScopeResolver;
        _clients = clients;
        _charges = charges;
        _payments = payments;
        _credits = credits;
        _pets = pets;
        _legacyEntries = legacyEntries;
        _clinics = clinics;
        _tenants = tenants;
        _timeProvider = timeProvider;
    }

    /// <summary>İstanbul günüyle bugün; <c>to</c> verilmezse ekstre bugüne kadardır.</summary>
    public DateOnly Today => OperationDayBounds.ToLocalDate(_timeProvider.GetUtcNow().UtcDateTime);

    /// <param name="from">İlk gün (dahil); null ise ilk hareketten itibaren, açılış 0.</param>
    /// <param name="to">Son gün (dahil); null ise bugün.</param>
    public async Task<Result<ClientStatementDocument>> ReadAsync(Guid clientId, DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
            return Fail("Tenants.ContextMissing", "Kiracı bağlamı yok.");

        var lastDay = to ?? Today;
        if (from is { } first && first > lastDay)
            return Fail("ClientStatements.Validation", "Başlangıç tarihi bitiş tarihinden sonra olamaz.");

        var client = await _clients.FirstOrDefaultAsync(new ClientByIdSpec(tenantId, clientId), ct);
        if (client is null)
            return Fail("Clients.NotFound", "Müşteri bulunamadı.");

        var scope = await _clinicScopeResolver.ResolveAsync(tenantId, _clinicContext.ClinicId, ct);
        if (!scope.IsSuccess)
            return Result<ClientStatementDocument>.Failure(scope.Error);
        var (clinicId, accessible) = (scope.Value!.SingleClinicId, scope.Value.AccessibleClinicIds);

        var charges = await _charges.ListAsync(new ChargesForClientBalanceSpec(tenantId, clientId, clinicId, accessible), ct);
        var payments = await _payments.ListAsync(new PaymentsForClientStatementSpec(tenantId, clientId, clinicId, accessible), ct);
        var credits = await _credits.ListAsync(new ClientCreditsForClientSpec(tenantId, clientId, clinicId, accessible, openOnly: false), ct);
        var legacy = await _legacyEntries.ListAsync(new ImportedAccountEntriesForClientSpec(tenantId, clientId, clinicId, accessible), ct);

        var petIds = charges.Select(c => c.PetId).Concat(payments.Select(p => p.PetId))
            .Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToArray();
        var petNames = petIds.Length == 0
            ? new Dictionary<Guid, string>()
            : (await _pets.ListAsync(new PetsByTenantIdsSpec(tenantId, petIds), ct)).ToDictionary(p => p.Id, p => p.Name);

        var fromUtc = from is { } f ? OperationDayBounds.ForLocalDate(f).DayStartUtc : (DateTime?)null;
        var toUtcExclusive = OperationDayBounds.ForLocalDate(lastDay).DayEndUtc;
        var ledger = ClientStatementLedger.Build(ClientStatementLedger.Entries(charges, payments, credits, petNames), fromUtc, toUtcExclusive);
        if (ledger.Lines.Count > MaxLines)
        {
            return Fail(
                "ClientStatements.TooManyRows",
                $"Ekstre en fazla {MaxLines} satır gösterebilir; tarih aralığını daraltın.");
        }

        var statement = new ClientStatementDto(
            client.Id,
            client.FullName,
            clinicId,
            Charge.DefaultCurrency,
            from,
            lastDay,
            ledger.OpeningBalance,
            ledger.DebitTotal,
            ledger.CreditTotal,
            ledger.ClosingBalance,
            ledger.Lines,
            new ClientStatementLegacyEntriesDto(
                legacy.Count,
                legacy.Where(e => e.Kind == ImportedAccountEntryKind.Debit).Sum(e => e.Amount),
                legacy.Where(e => e.Kind == ImportedAccountEntryKind.Credit).Sum(e => e.Amount),
                legacy.Count == 0 ? null : legacy.Min(e => e.OccurredOn),
                legacy.Count == 0 ? null : legacy.Max(e => e.OccurredOn)));

        return Result<ClientStatementDocument>.Success(
            new ClientStatementDocument(statement, await IssuerAsync(_clinics, _tenants, tenantId, clinicId, ct), client));
    }

    /// <summary>Belgeyi düzenleyen; müşteri ve tedarikçi ekstresi (M5) aynı kuralı kullanır.</summary>
    internal static async Task<ClientStatementIssuer> IssuerAsync(
        IReadRepository<Clinic> clinics, IReadRepository<Tenant> tenants, Guid tenantId, Guid? clinicId, CancellationToken ct)
    {
        if (clinicId is { } id && await clinics.FirstOrDefaultAsync(new ClinicByIdSpec(tenantId, id), ct) is { } clinic)
            return new ClientStatementIssuer(clinic.Name, clinic.Phone, clinic.Address);

        var tenant = await tenants.FirstOrDefaultAsync(new TenantByIdSpec(tenantId), ct);
        return new ClientStatementIssuer(tenant?.Name ?? "Kliniğiniz", null, null);
    }

    private static Result<ClientStatementDocument> Fail(string code, string message)
        => Result<ClientStatementDocument>.Failure(code, message);
}
