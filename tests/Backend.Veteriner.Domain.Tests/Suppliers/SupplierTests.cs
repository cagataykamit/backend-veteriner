using Backend.Veteriner.Domain.Expenses;
using Backend.Veteriner.Domain.Payments;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Suppliers;
using AwesomeAssertions;

namespace Backend.Veteriner.Domain.Tests.Suppliers;

/// <summary>M5: tedarikçi kartı alanları, VKN/TCKN sağlaması, pasif tedarikçi; alışın tarih, vade, tutar kuralı ve gerekçeli iptali.</summary>
public sealed class SupplierTests
{
    private static readonly DateTime Now = new(2026, 12, 8, 9, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = new(2026, 12, 8);
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid ClinicId = Guid.NewGuid();
    private static readonly Guid UserId = Guid.NewGuid();

    private static Supplier NewSupplier(string name = " Anadolu Ecza ")
        => Supplier.Create(TenantId, name, " 100 000 001 46 ", " 0212 555 00 00 ", " Satis@Ecza.Example ", null, null, UserId, Now).Value!;

    private static Result<SupplierBill> Bill(
        Supplier supplier, DateOnly? billDate = null, DateOnly? dueDate = null, decimal amount = 500m,
        SupplierBillSource source = SupplierBillSource.Manual, Guid? requestId = null)
        => SupplierBill.Create(supplier, ClinicId, billDate ?? Today, Today, dueDate, amount, " F-1 ", null, source, requestId, UserId, Now);

    [Fact]
    public void Create_Should_Trim_Normalize_And_Start_Active()
    {
        var supplier = NewSupplier();

        supplier.Name.Should().Be("Anadolu Ecza");
        supplier.TaxIdentity.Should().Be("10000000146");
        supplier.Phone.Should().Be("0212 555 00 00");
        supplier.Email.Should().Be("satis@ecza.example");
        supplier.IsActive.Should().BeTrue();
        supplier.NameKey.Should().Be(NewSupplier("ANADOLU ecza").NameKey, "aynı ad farklı yazımla aynı anahtar");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Create_Should_Require_Name(string? name)
        => Supplier.Create(TenantId, name, null, null, null, null, null, UserId, Now).Error.Code.Should().Be(Supplier.ValidationCode);

    [Theory]
    [InlineData("1234567891")]
    [InlineData("10000000147")]
    [InlineData("12345")]
    [InlineData("1000000014A")]
    public void Create_Should_Reject_Invalid_Tax_Identity(string taxIdentity)
        => Supplier.Create(TenantId, "Firma", taxIdentity, null, null, null, null, UserId, Now).IsSuccess.Should().BeFalse();

    [Fact]
    public void Inactive_Supplier_Should_Reject_New_Bills_And_Payments()
    {
        var supplier = NewSupplier();
        supplier.Update(supplier.Name, null, null, null, null, null, isActive: false, Now).IsSuccess.Should().BeTrue();

        supplier.EnsureActive().Error.Code.Should().Be("Suppliers.Inactive");
        Bill(supplier).Error.Code.Should().Be("Suppliers.Inactive");
        Expense.Create(TenantId, ClinicId, Today, Today, Guid.NewGuid(), 10m, PaymentMethod.Cash, null, null, UserId, Now, supplier)
            .Error.Code.Should().Be("Suppliers.Inactive");
    }

    [Fact]
    public void Expense_Should_Reject_Supplier_Of_Another_Tenant()
    {
        var foreign = Supplier.Create(Guid.NewGuid(), "Başka", null, null, null, null, null, UserId, Now).Value!;
        Expense.Create(TenantId, ClinicId, Today, Today, Guid.NewGuid(), 10m, PaymentMethod.Cash, null, null, UserId, Now, foreign)
            .IsSuccess.Should().BeFalse();

        var own = NewSupplier();
        Expense.Create(TenantId, ClinicId, Today, Today, Guid.NewGuid(), 10m, PaymentMethod.Cash, null, null, UserId, Now, own)
            .Value!.SupplierId.Should().Be(own.Id);
    }

    [Fact]
    public void Bill_Should_Keep_Fields()
    {
        var bill = Bill(NewSupplier(), Today.AddDays(-2), Today.AddDays(28)).Value!;

        bill.BillDate.Should().Be(Today.AddDays(-2));
        bill.DueDate.Should().Be(Today.AddDays(28));
        bill.DocumentNumber.Should().Be("F-1");
        bill.Currency.Should().Be("TRY");
        bill.IsVoided.Should().BeFalse();
    }

    [Fact]
    public void Bill_Should_Reject_Future_Date_Due_Before_Bill_And_Missing_Request_Id()
    {
        var supplier = NewSupplier();

        Bill(supplier, Today.AddDays(1)).IsSuccess.Should().BeFalse("ileri tarihli alış girilemez");
        Bill(supplier, Today, Today.AddDays(-1)).IsSuccess.Should().BeFalse("vade alış gününden önce olamaz");
        Bill(supplier, Today, Today).IsSuccess.Should().BeTrue("aynı gün vade peşin sayılır");
        Bill(supplier, source: SupplierBillSource.GoodsReceipt).IsSuccess.Should().BeFalse("mal kabul alışı istek kimliği ister");
        Bill(supplier, source: SupplierBillSource.GoodsReceipt, requestId: Guid.NewGuid()).IsSuccess.Should().BeTrue();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(10.005)]
    [InlineData(10_000_001)]
    public void Bill_Should_Reject_Invalid_Amount(decimal amount)
        => Bill(NewSupplier(), amount: amount).Error.Code.Should().Be(SupplierBill.ValidationCode);

    [Fact]
    public void Bill_Void_Should_Require_Reason_And_Happen_Once()
    {
        var bill = Bill(NewSupplier()).Value!;

        bill.Void(UserId, "kısa", Now).IsSuccess.Should().BeFalse("gerekçe en az 5 karakter");
        bill.Void(UserId, " Yanlış tedarikçi ", Now).IsSuccess.Should().BeTrue();
        bill.IsVoided.Should().BeTrue();
        bill.VoidReason.Should().Be("Yanlış tedarikçi");
        bill.Void(UserId, "Yanlış tedarikçi", Now).Error.Code.Should().Be("SupplierBills.AlreadyVoided");
    }
}
