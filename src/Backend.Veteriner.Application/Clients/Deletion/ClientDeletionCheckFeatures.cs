using Ardalis.Specification;
using Backend.Veteriner.Application.Clients.Specs;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Domain.Appointments;
using Backend.Veteriner.Domain.Charges;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.OwnerPortal;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Shared;
using Mediator;

namespace Backend.Veteriner.Application.Clients.Deletion;

/// <summary>
/// GET /api/v1/clients/{id}/deletion-check: silme penceresi açılırken engelleri önceden gösterir (süreç denetimi bulgu 53; ADR-055 K8).
/// Engeller silme komutuyla aynı okuyucudan gelir (<see cref="RecordDeletionBlockerReader"/>); karar yine <see cref="Client.Delete"/>'te.
/// </summary>
public sealed record GetClientDeletionCheckQuery(Guid Id) : IRequest<Result<ClientDeletionCheckDto>>;

/// <param name="OutstandingAmount">Kalanı olan ücretlerin toplamı (TRY); tahsis edilmemiş ödeme ve kredi bu tutara girmez.</param>
/// <param name="NextAppointmentAtUtc">En yakın gelecek planlı randevu.</param>
/// <param name="OpenErasureRequestId">Müşterinin açık KVKK silme talebi (en eski); varsa panel anonimleştirme aracına yönlendirir.</param>
public sealed record ClientDeletionCheckDto(
    bool CanDelete,
    IReadOnlyList<string> Reasons,
    int ActiveHospitalizationCount,
    int OpenVisitCount,
    int FutureAppointmentCount,
    decimal OutstandingAmount,
    DateTime? NextAppointmentAtUtc,
    Guid? OpenErasureRequestId);

public sealed class GetClientDeletionCheckQueryHandler : IRequestHandler<GetClientDeletionCheckQuery, Result<ClientDeletionCheckDto>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IReadRepository<Client> _clients;
    private readonly IReadRepository<Pet> _pets;
    private readonly IReadRepository<Charge> _charges;
    private readonly IReadRepository<Appointment> _appointments;
    private readonly IReadRepository<OwnerDataRequest> _dataRequests;
    private readonly RecordDeletionBlockerReader _blockers;
    private readonly TimeProvider _timeProvider;

    public GetClientDeletionCheckQueryHandler(
        ITenantContext tenantContext,
        IReadRepository<Client> clients,
        IReadRepository<Pet> pets,
        IReadRepository<Charge> charges,
        IReadRepository<Appointment> appointments,
        IReadRepository<OwnerDataRequest> dataRequests,
        RecordDeletionBlockerReader blockers,
        TimeProvider timeProvider)
    {
        _tenantContext = tenantContext;
        _clients = clients;
        _pets = pets;
        _charges = charges;
        _appointments = appointments;
        _dataRequests = dataRequests;
        _blockers = blockers;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result<ClientDeletionCheckDto>> Handle(GetClientDeletionCheckQuery request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
            return Result<ClientDeletionCheckDto>.Failure("Tenants.ContextMissing", "Kiracı bağlamı yok.");

        var client = await _clients.FirstOrDefaultAsync(new ClientByIdSpec(tenantId, request.Id), ct);
        if (client is null)
            return Result<ClientDeletionCheckDto>.Failure("Clients.NotFound", "Müşteri bulunamadı.");

        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var petIds = await _pets.ListAsync(new ActivePetIdsOfClientSpec(tenantId, client.Id), ct);
        var blockers = await _blockers.ForClientAsync(tenantId, client.Id, petIds, utcNow, ct);

        var outstanding = blockers.HasOpenAccount
            ? (await _charges.ListAsync(new OutstandingAmountsOfClientSpec(tenantId, client.Id), ct)).Sum()
            : 0m;
        var nextAppointment = blockers.FutureAppointmentCount > 0
            ? await _appointments.FirstOrDefaultAsync(new NextScheduledAppointmentOfPetsSpec(tenantId, petIds, utcNow), ct)
            : null;
        var erasure = await _dataRequests.FirstOrDefaultAsync(new OpenErasureRequestOfClientSpec(tenantId, client.Id), ct);

        return Result<ClientDeletionCheckDto>.Success(new ClientDeletionCheckDto(
            !blockers.IsBlocking && !client.IsWalkIn,
            blockers.Reasons,
            blockers.ActiveHospitalizationCount,
            blockers.OpenVisitCount,
            blockers.FutureAppointmentCount,
            outstanding,
            nextAppointment,
            erasure));
    }
}

/// <summary>Müşterinin silinmemiş hastalarının kimlikleri (engeller yalnız bunlar için sayılır, ADR-054 K5).</summary>
public sealed class ActivePetIdsOfClientSpec : Specification<Pet, Guid>
{
    public ActivePetIdsOfClientSpec(Guid tenantId, Guid clientId)
    {
        Query.AsNoTracking();
        Query.Where(p => p.TenantId == tenantId && p.ClientId == clientId).Where(Pet.NotDeleted);
        Query.Select(p => p.Id);
    }
}

public sealed class OutstandingAmountsOfClientSpec : Specification<Charge, decimal>
{
    public OutstandingAmountsOfClientSpec(Guid tenantId, Guid clientId)
    {
        Query.AsNoTracking();
        Query.Where(c => c.TenantId == tenantId && c.ClientId == clientId && c.AllocatedAmount < c.Amount);
        Query.Select(c => c.Amount - c.AllocatedAmount);
    }
}

public sealed class NextScheduledAppointmentOfPetsSpec : Specification<Appointment, DateTime?>
{
    public NextScheduledAppointmentOfPetsSpec(Guid tenantId, IReadOnlyCollection<Guid> petIds, DateTime utcNow)
    {
        var ids = petIds.ToArray();
        Query.AsNoTracking();
        Query.Where(a => a.TenantId == tenantId
                         && ids.Contains(a.PetId)
                         && a.Status == AppointmentStatus.Scheduled
                         && a.ScheduledAtUtc > utcNow);
        Query.OrderBy(a => a.ScheduledAtUtc);
        Query.Select(a => (DateTime?)a.ScheduledAtUtc);
    }
}

/// <summary>Müşterinin açık (Open/InProgress) KVKK silme talebi, en eski önce.</summary>
public sealed class OpenErasureRequestOfClientSpec : Specification<OwnerDataRequest, Guid?>
{
    public OpenErasureRequestOfClientSpec(Guid tenantId, Guid clientId)
    {
        Query.AsNoTracking();
        Query.Where(r => r.TenantId == tenantId
                         && r.ClientId == clientId
                         && r.Type == OwnerDataRequestType.Erasure
                         && (r.Status == OwnerDataRequestStatus.Open || r.Status == OwnerDataRequestStatus.InProgress));
        Query.OrderBy(r => r.CreatedAtUtc);
        Query.Select(r => (Guid?)r.Id);
    }
}
