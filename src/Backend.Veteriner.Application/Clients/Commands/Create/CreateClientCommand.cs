using Backend.Veteriner.Application.Clients.Contracts.Dtos;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Tenants;
using Mediator;
using System.Text.Json.Serialization;

namespace Backend.Veteriner.Application.Clients.Commands.Create;

/// <param name="PreferredContactChannel">Verilmezse tercihsiz (<see cref="ContactChannel.None"/>).</param>
/// <param name="RemindersOptedOut">Verilmezse false (hatırlatma gönderilir).</param>
/// <param name="InvoicingIdentity">Fatura kimliği (ADR-036); verilmezse boş. Denetim kaydında TCKN/VKN maskelenir.</param>
/// <param name="Notes">Müşteri iç notu (en çok <see cref="Client.MaxNotesLength"/>); denetim kaydında metin yerine <c>***</c>.</param>
/// <param name="WhatsAppRemindersAllowed">WhatsApp'tan hatırlatma izni (ADR-057 K7); verilmezse kapalı. Açılırsa kaynak personel.</param>
public sealed record CreateClientCommand(
    string FullName,
    string? Email = null,
    string? Phone = null,
    string? Address = null,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] ContactChannel? PreferredContactChannel = null,
    bool? RemindersOptedOut = null,
    ClientInvoicingIdentityDto? InvoicingIdentity = null,
    string? Notes = null,
    bool? WhatsAppRemindersAllowed = null)
    : IRequest<Result<ClientCreatedDto>>, IAuditableRequest, IActivationSignalRequest
{
    /// <summary>İçe aktarmadan gelen kayıt: telefon zorunluluğu uygulanmaz (<see cref="ClientPhoneRule"/>) ve deneme kotasına bakılmaz (TRIAL-006, 2026-11-30). API gövdesinden okunmaz.</summary>
    [JsonIgnore]
    public bool FromImport { get; init; }

    public ActivationSignalKind ActivationSignal => ActivationSignalKind.ClientCreated;
    public string AuditAction => "Client.Create";
    public string? AuditTarget => null;
}
