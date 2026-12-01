using Backend.Veteriner.Application.Pets.Commands.Create;
using Backend.Veteriner.Domain.Pets;
using FluentValidation;

namespace Backend.Veteriner.Application.Pets.Commands.Create.Validators;

public sealed class CreatePetCommandValidator : AbstractValidator<CreatePetCommand>
{
    public CreatePetCommandValidator(TimeProvider timeProvider)
    {
        RuleFor(x => x.ClientId).NotEmpty();
        RuleFor(x => x.SpeciesId).NotEmpty();
        RuleFor(x => x.ColorId)
            .Must(id => !id.HasValue || id.Value != Guid.Empty)
            .WithMessage("ColorId geçersiz.");
        RuleFor(x => x.Name).NotEmpty().MinimumLength(1).MaximumLength(200);
        RuleFor(x => x.Breed).MaximumLength(150);
        RuleFor(x => x.Notes).MaximumLength(2000);
        RuleFor(x => x.MicrochipNumber).MaximumLength(50);
        RuleFor(x => x.PassportOrTagNumber).MaximumLength(50);
        RuleFor(x => x.SpecialProtocolNumber).MaximumLength(50);
        RuleFor(x => x.HbsAnimalId).MaximumLength(Pet.MaxHbsAnimalIdLength);
        RuleFor(x => x.Gender!.Value)
            .IsInEnum()
            .When(x => x.Gender.HasValue);
        RuleFor(x => x.BirthDate)
            .Must(d => !d.HasValue || d.Value <= DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime))
            .WithMessage("Doğum tarihi gelecekte olamaz.");
        RuleFor(x => x.ApproximateAgeMonths)
            .InclusiveBetween(0, Pet.MaxApproximateAgeMonths).When(x => x.ApproximateAgeMonths.HasValue)
            .WithMessage(PetBirthDateInput.AgeRangeMessage);
        RuleFor(x => x.ApproximateAgeMonths)
            .Null().When(x => x.BirthDate.HasValue)
            .WithMessage(PetBirthDateInput.BothGivenMessage);
        RuleFor(x => x.Weight)
            .GreaterThanOrEqualTo(0).When(x => x.Weight.HasValue)
            .WithMessage("Kilo negatif olamaz.");
    }
}
