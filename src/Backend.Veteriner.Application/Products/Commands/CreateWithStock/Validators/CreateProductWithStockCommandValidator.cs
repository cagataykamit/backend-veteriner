using Backend.Veteriner.Domain.Products;
using FluentValidation;

namespace Backend.Veteriner.Application.Products.Commands.CreateWithStock.Validators;

/// <summary>Yalnız bu akışa özgü kurallar; ürün alanları ürün oluşturma, miktar ve stok kuralları stok girişi komutunda tek yerde yaşar.</summary>
public sealed class CreateProductWithStockCommandValidator : AbstractValidator<CreateProductWithStockCommand>
{
    public CreateProductWithStockCommandValidator()
    {
        RuleFor(x => x.ClinicId).NotEmpty();
        RuleFor(x => x.RequestId).NotEmpty().WithErrorCode("Products.RequestIdRequired");
        RuleFor(x => x.Kind)
            .Must(k => k is null or ProductKind.Other or ProductKind.Medicine)
            .WithMessage("Satıştan yalnız satılabilen stoklu ürün eklenir; aşı ve hizmet ürün kartından eklenir.");
    }
}
