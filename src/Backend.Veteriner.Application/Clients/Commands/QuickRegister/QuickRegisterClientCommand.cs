using Backend.Veteriner.Application.Clients.Contracts.Dtos;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Tenants;
using Mediator;
using System.Text.Json.Serialization;

namespace Backend.Veteriner.Application.Clients.Commands.QuickRegister;

/// <summary>
/// Randevusuz gelişte müşteri + hayvan tek işlemde. Telefon zorunludur; e-posta isteğe bağlıdır (yoksa hatırlatma ve portal
/// daveti gönderilemez). Alan kuralları mevcut <c>CreateClientCommand</c> / <c>CreatePetCommand</c> doğrulayıcı ve
/// handler'larından gelir; burada yeniden yazılmaz. Başarısız sonuçta işlem geri alınır (yarım kayıt kalmaz).
/// </summary>
/// <param name="IsNeutered"><c>null</c> = bilinmiyor.</param>
/// <param name="WhatsAppRemindersAllowed">WhatsApp'tan hatırlatma izni (ADR-057 K7); verilmezse kapalı.</param>
/// <param name="ApproximateAgeMonths">Doğum tarihi bilinmiyorsa yaklaşık yaş (ay); <paramref name="BirthDate"/> ile birlikte gelemez.</param>
public sealed record QuickRegisterClientCommand(
    string FullName,
    string Phone,
    string PetName,
    Guid SpeciesId,
    Guid? BreedId = null,
    string? Breed = null,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] PetGender? Gender = null,
    DateOnly? BirthDate = null,
    string? MicrochipNumber = null,
    bool? IsNeutered = null,
    string? Email = null,
    int? ApproximateAgeMonths = null,
    bool? WhatsAppRemindersAllowed = null)
    : IRequest<Result<QuickRegisterClientResultDto>>, ITransactionalRollbackOnFailureRequest, IActivationSignalRequest
{
    public ActivationSignalKind ActivationSignal => ActivationSignalKind.ClientCreated;
}
