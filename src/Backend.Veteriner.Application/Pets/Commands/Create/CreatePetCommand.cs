using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Tenants;
using Mediator;

namespace Backend.Veteriner.Application.Pets.Commands.Create;

public sealed record CreatePetCommand(
    Guid ClientId,
    string Name,
    Guid SpeciesId,
    string? Breed = null,
    DateOnly? BirthDate = null,
    Guid? BreedId = null,
    PetGender? Gender = null,
    Guid? ColorId = null,
    decimal? Weight = null,
    string? Notes = null,
    string? MicrochipNumber = null,
    string? PassportOrTagNumber = null,
    string? SpecialProtocolNumber = null,
    bool? IsNeutered = null,
    IReadOnlyList<string>? AlertFlags = null,
    string? AlertNote = null,
    string? HbsAnimalId = null,
    Guid? PatternId = null,
    bool? BirthDateIsApproximate = null,
    int? ApproximateAgeMonths = null)
    : IRequest<Result<Guid>>, IActivationSignalRequest
{
    /// <summary>İçe aktarmadan gelen kayıt: deneme kotası uygulanmaz (TRIAL-006, 2026-11-30). API gövdesinden okunmaz.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool FromImport { get; init; }

    public ActivationSignalKind ActivationSignal => ActivationSignalKind.PetCreated;
}
