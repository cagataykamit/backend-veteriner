using Backend.Veteriner.Domain.CashRegisters;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Expenses;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Suppliers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Backend.Veteriner.Infrastructure.Persistence.Configurations;

public sealed class ExpenseConfiguration : IEntityTypeConfiguration<Expense>
{
    public void Configure(EntityTypeBuilder<Expense> b)
    {
        b.ToTable("Expenses", t =>
        {
            t.HasCheckConstraint("CK_Expenses_Amount_Positive", "[Amount] > 0");
            t.HasCheckConstraint("CK_Expenses_Void_Consistent", "([VoidedAtUtc] IS NULL AND [VoidReason] IS NULL AND [VoidedByUserId] IS NULL) OR ([VoidedAtUtc] IS NOT NULL AND [VoidReason] IS NOT NULL AND [VoidedByUserId] IS NOT NULL)");
        });

        b.HasKey(x => x.Id);

        b.Property(x => x.TenantId).IsRequired();
        b.Property(x => x.ClinicId).IsRequired();
        b.Property(x => x.ExpenseDate).IsRequired();
        b.Property(x => x.CategoryId).IsRequired();
        b.Property(x => x.Amount).HasPrecision(18, Expense.AmountDecimals).IsRequired();
        b.Property(x => x.Currency).IsRequired().HasMaxLength(3);
        b.Property(x => x.Method).IsRequired();
        b.Property(x => x.Description).HasMaxLength(Expense.MaxDescriptionLength);
        b.Property(x => x.DocumentNumber).HasMaxLength(Expense.MaxDocumentNumberLength);
        b.Property(x => x.SupplierId);
        b.Property(x => x.CreatedByUserId).IsRequired();
        b.Property(x => x.CreatedAtUtc).IsRequired();
        b.Property(x => x.VoidedAtUtc);
        b.Property(x => x.VoidedByUserId);
        b.Property(x => x.VoidReason).HasMaxLength(CorrectionReason.MaxLength);
        b.Property(x => x.MutationSequence).IsRequired().HasDefaultValue(0L).IsConcurrencyToken();

        // Liste ve gelir-gider raporu klinik ve güne göre okur.
        b.HasIndex(x => new { x.TenantId, x.ClinicId, x.ExpenseDate });
        // Tedarikçi ekstresi ve bakiyesi ödemeleri tedarikçiye göre okur.
        b.HasIndex(x => new { x.TenantId, x.SupplierId }).HasFilter("[SupplierId] IS NOT NULL");

        b.HasOne<Clinic>().WithMany().HasForeignKey(x => x.ClinicId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<CashMovementCategory>().WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Supplier>().WithMany().HasForeignKey(x => x.SupplierId).OnDelete(DeleteBehavior.Restrict);
    }
}
