using Backend.Veteriner.Application.BreedsReference.Specs;
using Backend.Veteriner.Application.Clients.Specs;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Pets.IntegrationEvents;
using Backend.Veteriner.Application.Pets.Specs;
using Backend.Veteriner.Application.PetColors.Specs;
using Backend.Veteriner.Application.SpeciesReference.Specs;
using Backend.Veteriner.Application.Tenants;
using Backend.Veteriner.Application.Tenants.Specs;
using Backend.Veteriner.Domain.Catalog;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Tenants;
using Mediator;

namespace Backend.Veteriner.Application.Pets.Commands.Create;

public sealed class CreatePetCommandHandler : IRequestHandler<CreatePetCommand, Result<Guid>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IReadRepository<Tenant> _tenants;
    private readonly IReadRepository<Client> _clients;
    private readonly IReadRepository<Species> _speciesRead;
    private readonly IReadRepository<PetColor> _colorsRead;
    private readonly IReadRepository<Breed> _breedsRead;
    private readonly IReadRepository<Pet> _petsRead;
    private readonly IRepository<Pet> _petsWrite;
    private readonly TenantSubscriptionEffectiveWriteEvaluator _writeEvaluator;
    private readonly IPetIntegrationEventOutbox _eventOutbox;
    private readonly TimeProvider _timeProvider;
    private readonly ITrialQuotaGuard _trialQuota;

    public CreatePetCommandHandler(
        ITenantContext tenantContext,
        IReadRepository<Tenant> tenants,
        IReadRepository<Client> clients,
        IReadRepository<Species> speciesRead,
        IReadRepository<PetColor> colorsRead,
        IReadRepository<Breed> breedsRead,
        IReadRepository<Pet> petsRead,
        IRepository<Pet> petsWrite,
        TenantSubscriptionEffectiveWriteEvaluator writeEvaluator,
        IPetIntegrationEventOutbox eventOutbox,
        TimeProvider timeProvider,
        ITrialQuotaGuard trialQuota)
    {
        _tenantContext = tenantContext;
        _tenants = tenants;
        _clients = clients;
        _speciesRead = speciesRead;
        _colorsRead = colorsRead;
        _breedsRead = breedsRead;
        _petsRead = petsRead;
        _petsWrite = petsWrite;
        _writeEvaluator = writeEvaluator;
        _eventOutbox = eventOutbox;
        _timeProvider = timeProvider;
        _trialQuota = trialQuota;
    }

    public async ValueTask<Result<Guid>> Handle(CreatePetCommand request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
        {
            return Result<Guid>.Failure(
                "Tenants.ContextMissing",
                "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");
        }

        var tenant = await _tenants.FirstOrDefaultAsync(new TenantByIdSpec(tenantId), ct);
        if (tenant is null)
            return Result<Guid>.Failure("Tenants.NotFound", "Tenant bulunamadı.");

        if (!tenant.IsActive)
            return Result<Guid>.Failure(
                "Tenants.TenantInactive",
                "Pasif kiracı için hayvan kaydı oluşturulamaz.");

        var writeGate = await _writeEvaluator.EnsureWriteAllowedAsync(tenantId, ct);
        if (!writeGate.IsSuccess)
            return Result<Guid>.Failure(writeGate.Error);

        // Deneme kullanım kotası (TRIAL-006); hızlı kayıt da bu komuttan geçer. İçe aktarmanın açtığı kayıt kotaya bakmaz (kural TrialQuotaGuard).
        var quota = await _trialQuota.EnsureCanAddPetAsync(tenantId, ct, request.FromImport);
        if (!quota.IsSuccess)
            return Result<Guid>.Failure(quota.Error);

        var client = await _clients.FirstOrDefaultAsync(
            new ClientByIdSpec(tenantId, request.ClientId), ct);
        if (client is null)
            return Result<Guid>.Failure("Clients.NotFound", "Müşteri bulunamadı veya kiracıya ait değil.");

        var clientNotDeleted = client.EnsureNotDeleted();
        if (!clientNotDeleted.IsSuccess)
            return Result<Guid>.Failure(clientNotDeleted.Error);

        var species = await _speciesRead.FirstOrDefaultAsync(new SpeciesByIdSpec(request.SpeciesId), ct);
        if (species is null || !species.IsActive)
            return Result<Guid>.Failure(
                "Pets.SpeciesNotFound",
                "Tür bulunamadı veya pasif; geçerli bir SpeciesId gönderin.");

        Breed? breedRef = null;
        if (request.BreedId is { } breedId)
        {
            var breed = await _breedsRead.FirstOrDefaultAsync(new BreedByIdWithSpeciesSpec(breedId), ct);
            if (breed is null || !breed.IsActive)
                return Result<Guid>.Failure(
                    "Pets.BreedNotFound",
                    "Irk bulunamadı veya pasif; geçerli bir BreedId gönderin.");
            if (breed.SpeciesId != request.SpeciesId)
                return Result<Guid>.Failure(
                    "Pets.BreedSpeciesMismatch",
                    "Seçilen ırk, seçilen tür ile uyuşmuyor.");
            breedRef = breed;
        }

        var coat = await PetCoatResolver.ResolveAsync(_colorsRead, request.ColorId, request.PatternId, ct);
        if (!coat.IsSuccess)
            return Result<Guid>.Failure(coat.Error);
        var colorRef = coat.Value!.Color;

        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        if (request.BirthDate.HasValue
            && request.BirthDate.Value > DateOnly.FromDateTime(utcNow))
            return Result<Guid>.Failure("Pets.BirthDateInFuture", "Doğum tarihi gelecekte olamaz.");
        var (birthDate, birthDateIsApproximate) = PetBirthDateInput.Resolve(
            request.BirthDate, request.BirthDateIsApproximate, request.ApproximateAgeMonths, utcNow);

        var nameKey = Pet.NormalizeNameForDuplicateCheck(request.Name);
        var duplicate = await _petsRead.FirstOrDefaultAsync(
            new PetByClientNameAndSpeciesIdSpec(request.ClientId, nameKey, request.SpeciesId), ct);
        if (duplicate is not null)
            return Result<Guid>.Failure(
                "Pets.DuplicatePet",
                "Bu müşteri için aynı isim ve türde bir hayvan kaydı zaten var.");

        var pet = new Pet(
            tenantId,
            request.ClientId,
            request.Name,
            request.SpeciesId,
            request.Breed,
            birthDate,
            request.BreedId,
            request.Gender,
            request.ColorId,
            request.Weight,
            request.Notes,
            request.MicrochipNumber,
            request.PassportOrTagNumber,
            request.SpecialProtocolNumber,
            request.IsNeutered,
            request.PatternId,
            birthDateIsApproximate ?? false);

        var alerts = pet.ApplyAlerts(request.AlertFlags, request.AlertNote);
        if (!alerts.IsSuccess)
            return Result<Guid>.Failure(alerts.Error);

        var hbs = pet.ApplyHbsAnimalId(request.HbsAnimalId);
        if (!hbs.IsSuccess)
            return Result<Guid>.Failure(hbs.Error);

        await _petsWrite.AddAsync(pet, ct);

        // Outbox emission aynı SaveChanges/transaction sınırında kalıcı olur (buffer interceptor ile drain edilir).
        await _eventOutbox.EnqueueAsync(
            PetIntegrationEventTypes.Created,
            new PetCreatedIntegrationEvent(
                Guid.NewGuid(),
                utcNow,
                PetProjectionSnapshotFactory.Create(pet, client, species, breedRef, colorRef)),
            ct);

        await _petsWrite.SaveChangesAsync(ct);
        return Result<Guid>.Success(pet.Id);
    }
}
