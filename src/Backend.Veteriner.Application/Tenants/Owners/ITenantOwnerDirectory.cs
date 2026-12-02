namespace Backend.Veteriner.Application.Tenants.Owners;

/// <summary>Kiracı sahibinin platform yönetimi ekranlarında gösterilen asgari bilgisi; <see cref="Name"/> boş olabilir.</summary>
public sealed record TenantOwnerDto(string? Name, string Email);

/// <summary>
/// Kiracının sahibi: kiracıya ilk katılan üye, platform yöneticileri hariç (TENANT_CLOSURE_AND_DELETION_API_CONTRACT.md §9.2,
/// CLINIC_SITE_API_CONTRACT.md §4.1). Kiracılar arası okumadır; yalnız platform yönetimi uçlarından (sistem kapsamı) çağrılır.
/// </summary>
public interface ITenantOwnerDirectory
{
    /// <summary>Üyesi olmayan kiracı sözlükte yer almaz.</summary>
    Task<IReadOnlyDictionary<Guid, TenantOwnerDto>> GetOwnersAsync(IReadOnlyCollection<Guid> tenantIds, CancellationToken ct);
}
