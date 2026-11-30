using Backend.Veteriner.Application.BreedsReference.Specs;
using Backend.Veteriner.Application.Clients.Specs;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Pets.IntegrationEvents;
using Backend.Veteriner.Application.Pets.Specs;
using Backend.Veteriner.Application.PetColors.Specs;
using Backend.Veteriner.Application.SpeciesReference.Specs;
using Backend.Veteriner.Application.Tenants.Specs;
using Backend.Veteriner.Domain.Catalog;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Tenants;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace Backend.Veteriner.Application.Pets.Commands.Update;

public sealed class UpdatePetCommandHandler : IRequestHandler<UpdatePetCommand, Result>
{
    private readonly ITenantContext _tenantContext;
    private readonly IReadRepository<Tenant> _tenants;
    private readonly IReadRepository<Client> _clients;
    private readonly IReadRepository<Species> _speciesRead;
    private readonly IReadRepository<PetColor> _colorsRead;
    private readonly IReadRepository<Breed> _breedsRead;
    private readonly IReadRepository<Pet> _petsRead;
    private readonly IRepository<Pet> _petsWrite;
    private readonly IPetIntegrationEventOutbox _eventOutbox;
    private readonly TimeProvider _timeProvider;

    public UpdatePetCommandHandler(
        ITenantContext tenantContext,
        IReadRepository<Tenant> tenants,
        IReadRepository<Client> clients,
        IReadRepository<Species> speciesRead,
        IReadRepository<PetColor> colorsRead,
        IReadRepository<Breed> breedsRead,
        IReadRepository<Pet> petsRead,
        IRepository<Pet> petsWrite,
        IPetIntegrationEventOutbox eventOutbox,
        TimeProvider timeProvider)
    {
        _tenantContext = tenantContext;
        _tenants = tenants;
        _clients = clients;
        _speciesRead = speciesRead;
        _colorsRead = colorsRead;
        _breedsRead = breedsRead;
        _petsRead = petsRead;
        _petsWrite = petsWrite;
        _eventOutbox = eventOutbox;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result> Handle(UpdatePetCommand request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
        {
            return Result.Failure(
                "Tenants.ContextMissing",
                "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");
        }

        var tenant = await _tenants.FirstOrDefaultAsync(new TenantByIdSpec(tenantId), ct);
        if (tenant is null)
            return Result.Failure("Tenants.NotFound", "Tenant bulunamadı.");
        if (!tenant.IsActive)
            return Result.Failure("Tenants.TenantInactive", "Hesap pasif olduğu için hasta kaydı güncellenemez.");

        var pet = await _petsRead.FirstOrDefaultAsync(new PetByIdSpec(tenantId, request.Id), ct);
        if (pet is null)
            return Result.Failure("Pets.NotFound", "Hayvan kaydı bulunamadı veya kiracıya ait değil.");

        var petNotDeleted = pet.EnsureNotDeleted();
        if (!petNotDeleted.IsSuccess)
            return petNotDeleted;

        var client = await _clients.FirstOrDefaultAsync(new ClientByIdSpec(tenantId, request.ClientId), ct);
        if (client is null)
            return Result.Failure("Clients.NotFound", "Müşteri bulunamadı veya kiracıya ait değil.");

        var clientNotDeleted = client.EnsureNotDeleted();
        if (!clientNotDeleted.IsSuccess)
            return clientNotDeleted;

        var species = await _speciesRead.FirstOrDefaultAsync(new SpeciesByIdSpec(request.SpeciesId), ct);
        if (species is null || !species.IsActive)
            return Result.Failure("Pets.SpeciesNotFound", "Tür bulunamadı veya pasif; geçerli bir SpeciesId gönderin.");

        Breed? breedRef = null;
        if (request.BreedId is { } breedId)
        {
            var breed = await _breedsRead.FirstOrDefaultAsync(new BreedByIdWithSpeciesSpec(breedId), ct);
            // Katalogdan kaldırılan ırk hastada değişmeden kalabilir; yeni seçim aktif olmalı.
            if (breed is null || (!breed.IsActive && breed.Id != pet.BreedId))
                return Result.Failure(
                    "Pets.BreedNotFound",
                    "Irk bulunamadı veya pasif; geçerli bir BreedId gönderin.");
            if (breed.SpeciesId != request.SpeciesId)
                return Result.Failure(
                    "Pets.BreedSpeciesMismatch",
                    "Seçilen ırk, seçilen türe ait değil.");
            breedRef = breed;
        }

        var coat = await PetCoatResolver.ResolveAsync(
            _colorsRead, request.ColorId, request.PatternId, ct, currentColorId: pet.ColorId, currentPatternId: pet.PatternId);
        if (!coat.IsSuccess)
            return Result.Failure(coat.Error);
        var colorRef = coat.Value!.Color;

        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        if (request.BirthDate.HasValue && request.BirthDate.Value > DateOnly.FromDateTime(utcNow))
            return Result.Failure("Pets.BirthDateInFuture", "Doğum tarihi gelecekte olamaz.");
        var (birthDate, birthDateIsApproximate) = PetBirthDateInput.Resolve(
            request.BirthDate, request.BirthDateIsApproximate, request.ApproximateAgeMonths, utcNow);

        var nameKey = Pet.NormalizeNameForDuplicateCheck(request.Name);
        var duplicate = await _petsRead.FirstOrDefaultAsync(
            new PetByClientNameAndSpeciesIdExcludingIdSpec(request.ClientId, nameKey, request.SpeciesId, request.Id), ct);
        if (duplicate is not null)
            return Result.Failure("Pets.DuplicatePet", "Bu müşterinin aynı ad ve türde bir hastası zaten var.");

        var alerts = pet.ApplyAlerts(request.AlertFlags, request.AlertNote);
        if (!alerts.IsSuccess)
            return Result.Failure(alerts.Error);

        var hbs = pet.ApplyHbsAnimalId(request.HbsAnimalId);
        if (!hbs.IsSuccess)
            return hbs;

        pet.UpdateDetails(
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
            birthDateIsApproximate);

        try
        {
            await _petsWrite.UpdateAsync(pet, ct);

            // Outbox emission aynı SaveChanges/transaction sınırında kalıcı olur (buffer interceptor ile drain edilir).
            await _eventOutbox.EnqueueAsync(
                PetIntegrationEventTypes.Updated,
                new PetUpdatedIntegrationEvent(
                    Guid.NewGuid(),
                    utcNow,
                    PetProjectionSnapshotFactory.Create(pet, client, species, breedRef, colorRef)),
                ct);

            await _petsWrite.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Kayıt okunduktan sonra (ör. durum değişikliğiyle) değişti; RowVersion kolonu bu yarışı görünür kılar.
            return Result.Failure(
                "Pets.ConcurrencyConflict",
                "Hayvan kaydı başka biri tarafından değiştirildi; sayfayı yenileyip tekrar deneyin.");
        }

        return Result.Success();
    }
}