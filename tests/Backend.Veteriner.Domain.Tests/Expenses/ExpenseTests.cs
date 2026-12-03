using Backend.Veteriner.Domain.CashRegisters;
using Backend.Veteriner.Domain.Expenses;
using Backend.Veteriner.Domain.Payments;
using AwesomeAssertions;

namespace Backend.Veteriner.Domain.Tests.Expenses;

/// <summary>M1: gider alanları, ileri tarih ve tutar kuralı, gerekçeli iptal; nakit giderin kasa çıkışı yalnız giderle iptal edilir.</summary>
public sealed class ExpenseTests
{
    private static readonly DateTime Now = new(2026, 12, 3, 9, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = new(2026, 12, 3);
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid ClinicId = Guid.NewGuid();
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly Guid CategoryId = Guid.NewGuid();

    private static Expense Cash(decimal amount = 12_500m)
        => Expense.Create(TenantId, ClinicId, Today, Today, CategoryId, amount, PaymentMethod.Cash, " Aralık kirası ", " F-102 ", UserId, Now).Value!;

    [Fact]
    public void Create_Should_Keep_Fields_And_Trim_Text()
    {
        var expense = Cash();

        expense.ExpenseDate.Should().Be(Today);
        expense.Amount.Should().Be(12_500m);
        expense.Method.Should().Be(PaymentMethod.Cash);
        expense.Description.Should().Be("Aralık kirası");
        expense.DocumentNumber.Should().Be("F-102");
        expense.Currency.Should().Be("TRY");
        expense.IsVoided.Should().BeFalse();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(10.555)]
    public void Create_Should_Reject_Invalid_Amount(decimal amount)
        => Expense.Create(TenantId, ClinicId, Today, Today, CategoryId, amount, PaymentMethod.Card, null, null, UserId, Now)
            .Error.Code.Should().Be(Expense.ValidationCode);

    [Fact]
    public void Create_Should_Reject_Future_Date_Missing_Category_And_Long_Document()
    {
        Expense.Create(TenantId, ClinicId, Today.AddDays(1), Today, CategoryId, 10m, PaymentMethod.Transfer, null, null, UserId, Now)
            .IsSuccess.Should().BeFalse("ileri tarihli gider girilemez");
        Expense.Create(TenantId, ClinicId, Today, Today, Guid.Empty, 10m, PaymentMethod.Transfer, null, null, UserId, Now)
            .IsSuccess.Should().BeFalse();
        Expense.Create(TenantId, ClinicId, Today, Today, CategoryId, 10m, (PaymentMethod)9, null, null, UserId, Now)
            .IsSuccess.Should().BeFalse();
        Expense.Create(TenantId, ClinicId, Today, Today, CategoryId, 10m, PaymentMethod.Transfer, null, new string('x', 51), UserId, Now)
            .IsSuccess.Should().BeFalse();
    }

    [Fact]
    public void Void_Should_Require_Reason_And_Happen_Once()
    {
        var expense = Cash();

        expense.Void(UserId, "kısa", Now).IsSuccess.Should().BeFalse("gerekçe en az 5 karakter");
        expense.Void(UserId, "Yanlış tutar girildi", Now).IsSuccess.Should().BeTrue();
        expense.Void(UserId, "Yanlış tutar girildi", Now).Error.Code.Should().Be("Expenses.AlreadyVoided");
        expense.Amount.Should().Be(12_500m, "kayıt ezilmez");
        expense.MutationSequence.Should().Be(1);
    }

    [Fact]
    public void Cash_Outflow_Should_Mirror_Expense_And_Void_Only_With_It()
    {
        var register = CashRegister.CreateMain(TenantId, ClinicId, Now);
        var expense = Cash(800m);

        var outflow = CashMovement.CreateForExpense(register, expense, Today, Now).Value!;
        outflow.Kind.Should().Be(CashMovementKind.Out);
        outflow.Amount.Should().Be(800m);
        outflow.CategoryId.Should().Be(CategoryId);
        outflow.BusinessDate.Should().Be(Today);
        outflow.ExpenseId.Should().Be(expense.Id);

        outflow.Void(UserId, "Kasadan iptal denemesi", Now).Error.Code.Should().Be("CashMovements.LinkedToExpense");
        outflow.VoidWithExpense(expense).IsSuccess.Should().BeFalse("gider iptal edilmeden çıkış iptal edilmez");

        expense.Void(UserId, "Yanlış tutar girildi", Now).IsSuccess.Should().BeTrue();
        outflow.VoidWithExpense(expense).IsSuccess.Should().BeTrue();
        outflow.IsVoided.Should().BeTrue();
        outflow.VoidReason.Should().Be("Yanlış tutar girildi");
    }

    [Fact]
    public void Cash_Outflow_Should_Reject_Other_Clinic_Register()
    {
        var otherClinicRegister = CashRegister.CreateMain(TenantId, Guid.NewGuid(), Now);

        CashMovement.CreateForExpense(otherClinicRegister, Cash(), Today, Now).IsSuccess.Should().BeFalse();
    }
}
