using FluentValidation;

namespace Backend.Veteriner.Application.Treatments.Commands.Create;

public sealed class CreateTreatmentCommandValidator : AbstractValidator<CreateTreatmentCommand>
{
    public CreateTreatmentCommandValidator()
    {
        RuleFor(x => x.ClinicId).NotEmpty();
        RuleFor(x => x.PetId).NotEmpty();
        RuleFor(x => x.ExaminationId)
            .Must(id => !id.HasValue || id.Value != Guid.Empty)
            .WithMessage("Geçerli bir muayene seçin.");
        RuleFor(x => x.TreatmentDateUtc).NotEqual(default(DateTime));
        RuleFor(x => x.Title).NotEmpty().When(x => x.ServiceProductId is null).WithMessage("Başlık zorunludur.");
        RuleFor(x => x.Title).MaximumLength(500);
        RuleFor(x => x.Description).MaximumLength(8000);
        RuleFor(x => x.ServiceProductId).NotEqual(Guid.Empty).When(x => x.ServiceProductId.HasValue);
        RuleFor(x => x.ServiceQuantity).GreaterThan(0).When(x => x.ServiceQuantity.HasValue);
        RuleFor(x => x.Notes)
            .MaximumLength(4000)
            .When(x => !string.IsNullOrEmpty(x.Notes));
    }
}
