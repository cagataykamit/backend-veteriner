using Backend.Veteriner.Application.Common;
using FluentValidation;

namespace Backend.Veteriner.Application.Products.Queries.PreviewBulkPrice.Validators;

/// <summary>Yalnız biçim denetimi; işlem ve değer kuralı <c>BulkPriceRule</c> içinde yaşar.</summary>
public sealed class PreviewBulkPriceQueryValidator : AbstractValidator<PreviewBulkPriceQuery>
{
    public PreviewBulkPriceQueryValidator()
    {
        RuleFor(x => x.ProductCategoryIds)
            .Must(ids => ids is null || ids.Count <= PreviewBulkPriceQuery.MaxCategoryIds)
            .WithMessage($"En çok {PreviewBulkPriceQuery.MaxCategoryIds} kategori seçilebilir.");
        RuleForEach(x => x.ProductCategoryIds).NotEmpty();
        RuleFor(x => x.Kind).IsInEnum().When(x => x.Kind.HasValue);
        RuleFor(x => x.Search).MaximumLength(ListQueryTextSearch.MaxTermLength);
    }
}
