using Backend.Veteriner.Application.Products.Queries.PreviewBulkPrice;
using FluentValidation;

namespace Backend.Veteriner.Application.Products.Commands.ApplyBulkPrice.Validators;

/// <summary>Yalnız biçim denetimi; işlem ve değer kuralı <c>BulkPriceRule</c> içinde yaşar.</summary>
public sealed class ApplyBulkPriceCommandValidator : AbstractValidator<ApplyBulkPriceCommand>
{
    public ApplyBulkPriceCommandValidator()
    {
        RuleFor(x => x.Items)
            .NotEmpty().WithMessage("En az bir ürün seçilmelidir.")
            .Must(items => items.Count <= PreviewBulkPriceQuery.MaxProducts)
            .WithMessage($"Tek seferde en çok {PreviewBulkPriceQuery.MaxProducts} ürünün fiyatı güncellenebilir.")
            .Must(items => items.Select(x => x.ProductId).Distinct().Count() == items.Count)
            .WithMessage("Aynı ürün birden fazla gönderilemez.");

        RuleForEach(x => x.Items).ChildRules(item =>
        {
            item.RuleFor(x => x.ProductId).NotEmpty();
            item.RuleFor(x => x.ExpectedUnitPrice).GreaterThanOrEqualTo(0);
        });
    }
}
