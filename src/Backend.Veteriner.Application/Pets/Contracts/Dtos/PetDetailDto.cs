using System.Text.Json.Serialization;
using Backend.Veteriner.Domain.Pets;

namespace Backend.Veteriner.Application.Pets.Contracts.Dtos;

public sealed record PetDetailDto(
    Guid Id,
    Guid TenantId,
    Guid ClientId,
    string ClientName,
    string? ClientPhone,
    string? ClientEmail,
    string Name,
    Guid SpeciesId,
    string SpeciesName,
    Guid? ColorId,
    string? ColorName,
    string? Breed,
    DateOnly? BirthDate,
    Guid? BreedId,
    PetGender? Gender,
    decimal? Weight,
    string? Notes,
    string? MicrochipNumber,
    string? PassportOrTagNumber,
    string? SpecialProtocolNumber,
    bool? IsNeutered,
    PetAlertsDto PetAlerts,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] PetStatus Status,
    DateOnly? DeceasedOn,
    string RowVersion,
    string? HbsAnimalId = null,
    Guid? PatternId = null,
    string? PatternName = null,
    DateTime? DeletedAtUtc = null,
    bool DeletedWithClient = false,
    Guid? DeletedByUserId = null,
    string? DeletedByUserName = null,
    bool BirthDateIsApproximate = false);
