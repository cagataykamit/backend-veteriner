using Backend.Veteriner.Domain.Tenants;
using AwesomeAssertions;

namespace Backend.Veteriner.Domain.Tests.Tenants;

/// <summary>
/// "Ücretli plana geçti" tanımı (doğrulanmış tahsilat; TENANT_CLOSURE_AND_DELETION_API_CONTRACT.md §9.1) ve iç hesap işareti (§9.6).
/// </summary>
public sealed class TenantPaidCollectionAndInternalTests
{
    private static readonly DateTime Now = new(2026, 12, 2, 9, 0, 0, DateTimeKind.Utc);

    private static readonly Func<BillingCheckoutSession, bool> IsCollection = BillingCheckoutSession.IsVerifiedCollection.Compile();

    private static BillingCheckoutSession Session(BillingProvider provider)
        => BillingCheckoutSession.CreatePending(
            Guid.NewGuid(), SubscriptionPlanCode.Basic, SubscriptionPlanCode.Pro, provider, Now, Now.AddMinutes(30));

    [Theory]
    [InlineData(BillingProvider.Iyzico)]
    [InlineData(BillingProvider.Stripe)]
    public void Completed_Provider_Session_Is_Verified_Collection(BillingProvider provider)
    {
        var session = Session(provider);
        session.MarkCompletedByVerifiedPayment(Now.AddMinutes(5), "pay-1");

        IsCollection(session).Should().BeTrue();
    }

    [Fact]
    public void Manual_Session_Is_Not_Collection_Even_When_Completed()
    {
        var session = Session(BillingProvider.Manual);
        session.MarkCompleted(Now.AddMinutes(5));

        IsCollection(session).Should().BeFalse("Manual oturumu elle tamamlanır; ödeme doğrulanmamıştır");
    }

    [Theory]
    [InlineData("pending")]
    [InlineData("failed")]
    [InlineData("expired")]
    public void Unfinished_Provider_Session_Is_Not_Collection(string state)
    {
        var session = Session(BillingProvider.Iyzico);
        switch (state)
        {
            case "failed": session.MarkFailed(Now.AddMinutes(5)); break;
            case "expired": session.MarkExpired(Now.AddMinutes(31)); break;
        }

        IsCollection(session).Should().BeFalse();
    }

    [Fact]
    public void SetInternal_Reports_Change_Only_When_Value_Differs()
    {
        var tenant = new Tenant("Tanıtım Kliniği", Now);
        tenant.IsInternal.Should().BeFalse();

        tenant.SetInternal(true).Should().BeTrue();
        tenant.IsInternal.Should().BeTrue();
        tenant.SetInternal(true).Should().BeFalse();
        tenant.SetInternal(false).Should().BeTrue();
        tenant.IsInternal.Should().BeFalse();
    }

    [Fact]
    public void EarliestRequestAt_Is_Thirty_Days_After_Closure()
    {
        TenantDeletionPolicy.EarliestRequestAt(Now).Should().Be(Now.AddDays(30));
    }
}
