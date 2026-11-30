using Ardalis.Specification;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Pets;

namespace Backend.Veteriner.Application.Imports.Specs;

/// <summary>Aktarma sonu gecikmiş aşı listesinin hastaları (ad, sahip, bakımda mı).</summary>
public sealed class ImportPetsByIdsSpec : Specification<Pet>
{
    public ImportPetsByIdsSpec(Guid tenantId, IReadOnlyCollection<Guid> ids)
    {
        var array = ids.ToArray();
        Query.AsNoTracking().Where(p => p.TenantId == tenantId && array.Contains(p.Id));
    }
}

/// <summary>Aktarma sonu gecikmiş aşı listesinin sahipleri (ad, telefon).</summary>
public sealed class ImportClientsByIdsSpec : Specification<Client>
{
    public ImportClientsByIdsSpec(Guid tenantId, IReadOnlyCollection<Guid> ids)
    {
        var array = ids.ToArray();
        Query.AsNoTracking().Where(c => c.TenantId == tenantId && array.Contains(c.Id));
    }
}
