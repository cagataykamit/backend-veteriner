using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Suppliers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Backend.Veteriner.Infrastructure.Persistence.Configurations;

public sealed class SupplierConfiguration : IEntityTypeConfiguration<Supplier>
{
    public void Configure(EntityTypeBuilder<Supplier> b)
    {
        b.ToTable("Suppliers");
        b.HasKey(x => x.Id);

        b.Property(x => x.TenantId).IsRequired();
        b.Property(x => x.Name).IsRequired().HasMaxLength(Supplier.MaxNameLength);
        b.Property(x => x.NameKey).IsRequired().HasMaxLength(Supplier.MaxNameLength);
        b.Property(x => x.TaxIdentity).HasMaxLength(TurkishTaxIdentity.TaxpayerIdentityMaxLength);
        b.Property(x => x.Phone).HasMaxLength(Supplier.MaxPhoneLength);
        b.Property(x => x.Email).HasMaxLength(Supplier.MaxEmailLength);
        b.Property(x => x.Address).HasMaxLength(Supplier.MaxAddressLength);
        b.Property(x => x.Notes).HasMaxLength(Supplier.MaxNotesLength);
        b.Property(x => x.IsActive).IsRequired();
        b.Property(x => x.CreatedByUserId).IsRequired();
        b.Property(x => x.CreatedAtUtc).IsRequired();
        b.Property(x => x.UpdatedAtUtc);

        // Aynı adla ikinci tedarikçi açılmaz (Türkçe harf ve boşluk duyarsız anahtar).
        b.HasIndex(x => new { x.TenantId, x.NameKey }).IsUnique();
    }
}

public sealed class SupplierBillConfiguration : IEntityTypeConfiguration<SupplierBill>
{
    public void Configure(EntityTypeBuilder<SupplierBill> b)
    {
        b.ToTable("SupplierBills", t =>
        {
            t.HasCheckConstraint("CK_SupplierBills_Amount_Positive", "[Amount] > 0");
            t.HasCheckConstraint("CK_SupplierBills_DueDate", "[DueDate] IS NULL OR [DueDate] >= [BillDate]");
            t.HasCheckConstraint("CK_SupplierBills_Void_Consistent", "([VoidedAtUtc] IS NULL AND [VoidReason] IS NULL AND [VoidedByUserId] IS NULL) OR ([VoidedAtUtc] IS NOT NULL AND [VoidReason] IS NOT NULL AND [VoidedByUserId] IS NOT NULL)");
        });

        b.HasKey(x => x.Id);

        b.Property(x => x.TenantId).IsRequired();
        b.Property(x => x.ClinicId).IsRequired();
        b.Property(x => x.SupplierId).IsRequired();
        b.Property(x => x.BillDate).IsRequired();
        b.Property(x => x.DueDate);
        b.Property(x => x.Amount).HasPrecision(18, SupplierBill.AmountDecimals).IsRequired();
        b.Property(x => x.Currency).IsRequired().HasMaxLength(3);
        b.Property(x => x.DocumentNumber).HasMaxLength(SupplierBill.MaxDocumentNumberLength);
        b.Property(x => x.Description).HasMaxLength(SupplierBill.MaxDescriptionLength);
        b.Property(x => x.Source).IsRequired();
        b.Property(x => x.RequestId);
        b.Property(x => x.CreatedByUserId).IsRequired();
        b.Property(x => x.CreatedAtUtc).IsRequired();
        b.Property(x => x.VoidedAtUtc);
        b.Property(x => x.VoidedByUserId);
        b.Property(x => x.VoidReason).HasMaxLength(CorrectionReason.MaxLength);
        b.Property(x => x.MutationSequence).IsRequired().HasDefaultValue(0L).IsConcurrencyToken();

        // Ekstre ve bakiye tedarikçiye göre okur.
        b.HasIndex(x => new { x.TenantId, x.SupplierId, x.BillDate });
        // Mal kabul tekrar isteği ikinci borç yazmaz.
        b.HasIndex(x => new { x.TenantId, x.RequestId }).IsUnique().HasFilter("[RequestId] IS NOT NULL");

        b.HasOne<Supplier>().WithMany().HasForeignKey(x => x.SupplierId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Clinic>().WithMany().HasForeignKey(x => x.ClinicId).OnDelete(DeleteBehavior.Restrict);
    }
}
