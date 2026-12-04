using Backend.Veteriner.Domain.CashRegisters;
using Backend.Veteriner.Domain.Expenses;
using Backend.Veteriner.Domain.Payments;
using AwesomeAssertions;

namespace Backend.Veteriner.Domain.Tests.CashRegisters;

/// <summary>M3: hesap türü, yöntem-tür uyumu, varsayılan hesap, sayım yalnız nakitte, gider çıkışı yöntemin hesabından.</summary>
public sealed class BankPosAccountTests
{
    private static readonly DateTime Now = new(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = new(2026, 12, 3);
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid ClinicId = Guid.NewGuid();

    private static CashRegister Account(CashRegisterKind kind) => CashRegister.Create(TenantId, ClinicId, "H1", "Hesap", Now, kind).Value!;

    [Theory]
    [InlineData(PaymentMethod.Cash, CashRegisterKind.Cash)]
    [InlineData(PaymentMethod.Card, CashRegisterKind.Pos)]
    [InlineData(PaymentMethod.Transfer, CashRegisterKind.Bank)]
    public void Each_Method_Should_Be_Written_To_Its_Own_Kind(PaymentMethod method, CashRegisterKind kind)
    {
        CashRegisterKinds.For(method).Should().Be(kind);
        Account(kind).EnsureAcceptsMethod(method).IsSuccess.Should().BeTrue();
        foreach (var other in Enum.GetValues<CashRegisterKind>().Where(k => k != kind))
            Account(other).EnsureAcceptsMethod(method).Error.Code.Should().Be(CashRegister.MethodMismatchCode);
    }

    [Fact]
    public void Main_And_Default_Kind_Should_Be_Cash()
    {
        CashRegister.CreateMain(TenantId, ClinicId, Now).Kind.Should().Be(CashRegisterKind.Cash);
        CashRegister.Create(TenantId, ClinicId, "K2", "Arka kasa", Now).Value!.Kind.Should().Be(CashRegisterKind.Cash);
        CashRegister.Create(TenantId, ClinicId, "K2", "Arka kasa", Now, (CashRegisterKind)9).Error.Code.Should().Be(CashRegister.ValidationCode);
    }

    [Fact]
    public void Default_Should_Be_Only_For_Active_Bank_Or_Pos_And_Drop_On_Deactivation()
    {
        Account(CashRegisterKind.Cash).SetDefault(true, Now).Error.Code.Should().Be(CashRegister.ValidationCode);
        CashRegister.CreateMain(TenantId, ClinicId, Now).SetDefault(true, Now).IsSuccess.Should().BeFalse();

        var pos = Account(CashRegisterKind.Pos);
        pos.SetDefault(true, Now).IsSuccess.Should().BeTrue();
        pos.IsDefault.Should().BeTrue();

        pos.Update("H1", "Hesap", false, Now).IsSuccess.Should().BeTrue();
        pos.IsDefault.Should().BeFalse("pasif hesap varsayılan olamaz");
        pos.SetDefault(true, Now).Error.Code.Should().Be(CashRegister.InactiveCode);
    }

    [Fact]
    public void Count_Should_Be_Only_On_Cash_Register()
    {
        Account(CashRegisterKind.Cash).EnsureCountable().IsSuccess.Should().BeTrue();
        Account(CashRegisterKind.Bank).EnsureCountable().IsSuccess.Should().BeFalse();
        Account(CashRegisterKind.Pos).EnsureCountable().IsSuccess.Should().BeFalse();
    }

    [Fact]
    public void Expense_Outflow_Should_Come_From_The_Account_Of_Its_Method()
    {
        var expense = Expense.Create(
            TenantId, ClinicId, Today, Today, Guid.NewGuid(), 250m, PaymentMethod.Card, "Malzeme", null, Guid.NewGuid(), Now).Value!;

        var outflow = CashMovement.CreateForExpense(Account(CashRegisterKind.Pos), expense, Today, Now);
        outflow.IsSuccess.Should().BeTrue();
        outflow.Value!.Kind.Should().Be(CashMovementKind.Out);
        outflow.Value.ExpenseId.Should().Be(expense.Id);

        CashMovement.CreateForExpense(Account(CashRegisterKind.Bank), expense, Today, Now).Error.Code.Should().Be(CashRegister.MethodMismatchCode);
        CashMovement.CreateForExpense(Account(CashRegisterKind.Cash), expense, Today, Now).Error.Code.Should().Be(CashRegister.MethodMismatchCode);
    }
}
