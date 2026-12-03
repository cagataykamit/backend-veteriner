using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Files.Access;
using Backend.Veteriner.Domain.Expenses;
using Backend.Veteriner.Domain.Files;
using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Application.Expenses;

/// <summary>
/// Gider belgesi (fatura, fiş fotoğrafı ya da PDF): okuma gider detay kapsamıyla aynı; ekleme yalnız iptal edilmemiş gidere. İptal
/// edilen giderin belgesi silinmez, iz olarak kalır.
/// </summary>
internal sealed class ExpenseFileOwnerAccess(
    IClinicContext clinicContext,
    IClinicReadScopeResolver clinicScopeResolver,
    IReadRepository<Expense> expenses) : IStoredFileOwnerAccess
{
    public StoredFileOwnerType OwnerType => StoredFileOwnerType.Expense;

    public async Task<Result<Guid>> ResolveForReadAsync(Guid tenantId, Guid ownerId, CancellationToken ct)
    {
        var expense = await ExpenseRules.FindAsync(expenses, clinicContext, clinicScopeResolver, tenantId, ownerId, ct);
        return expense.IsSuccess ? Result<Guid>.Success(expense.Value!.ClinicId) : Result<Guid>.Failure(expense.Error);
    }

    public async Task<Result<Guid>> ResolveForAttachAsync(Guid tenantId, Guid ownerId, CancellationToken ct)
    {
        var expense = await ExpenseRules.FindAsync(expenses, clinicContext, clinicScopeResolver, tenantId, ownerId, ct);
        if (!expense.IsSuccess)
            return Result<Guid>.Failure(expense.Error);

        return expense.Value!.IsVoided
            ? Result<Guid>.Failure("Expenses.AlreadyVoided", "Gider iptal edilmiş; belge eklenemez.")
            : Result<Guid>.Success(expense.Value.ClinicId);
    }
}
