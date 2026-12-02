using System.Text;
using Ardalis.Specification;
using AwesomeAssertions;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Tenants.Accounts;
using Backend.Veteriner.Application.Tenants.Closure;
using Backend.Veteriner.Domain.SalesPartners;
using Backend.Veteriner.Domain.Tenants;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace Backend.Veteriner.Application.Tests.Tenants;

/// <summary>
/// Klinik hesapları (TENANT_CLOSURE_AND_DELETION_API_CONTRACT.md §9): abonelik durumu (ücretli = doğrulanmış tahsilat), açık/kapalı ana
/// filtresi ve sayıları, iç hesap filtresi, arama, sıralama, kapalı hesapta silme talebi tarihi, CSV sütunları.
/// </summary>
public sealed class AdminTenantAccountsTests
{
    private static readonly DateTime Now = new(2026, 12, 2, 9, 0, 0, DateTimeKind.Utc);

    private static TenantSubscription Trial(Guid tenantId) => TrialStarted(tenantId, daysAgo: 2);

    private static TenantSubscription TrialStarted(Guid tenantId, int daysAgo)
        => TenantSubscription.StartTrial(tenantId, SubscriptionPlanCode.Pro, Now.AddDays(-daysAgo), 14);

    private static TenantSubscription Active(Guid tenantId)
    {
        var subscription = TrialStarted(tenantId, daysAgo: 20);
        subscription.ActivatePaidPlan(SubscriptionPlanCode.Premium, BillingPeriodKind.Yearly, Now.AddDays(-1));
        return subscription;
    }

    private static AdminTenantAccountRow Row(
        string name,
        int createdDaysAgo,
        Func<Guid, TenantSubscription?> subscription,
        DateTime? collectedAtUtc = null,
        bool isInternal = false,
        int? closedDaysAgo = null,
        string? ownerEmail = null)
    {
        var tenant = new Tenant(name, Now.AddDays(-createdDaysAgo));
        tenant.SetInternal(isInternal);
        if (closedDaysAgo is { } days)
            tenant.Close(null, "Test kapanış nedeni", Now.AddDays(-days));
        return new AdminTenantAccountRow(
            tenant, subscription(tenant.Id), null, collectedAtUtc, "Ayşe Yılmaz", ownerEmail ?? $"{name.Length}@example.com",
            null, "İzmir", null, null);
    }

    private static AdminTenantAccounts Accounts(params AdminTenantAccountRow[] rows)
    {
        var reader = new Mock<IAdminTenantAccountReader>();
        reader.Setup(r => r.ListAsync(null, It.IsAny<CancellationToken>())).ReturnsAsync(rows);
        return new AdminTenantAccounts(reader.Object, new FakeTimeProvider(Now));
    }

    private static AdminTenantFilter Filter(string? status = null, string? state = null, string? search = null, bool excludeInternal = false)
        => AdminTenantFilter.Parse(status, state, search, excludeInternal).Value!;

    [Fact]
    public void Classify_Counts_Active_Subscription_As_Paid_Only_With_Verified_Collection()
    {
        var tenantId = Guid.NewGuid();

        TenantAccountStates.Classify(Trial(tenantId), null, Now).Should().Be(TenantAccountState.Trial);
        TenantAccountStates.Classify(Active(tenantId), Now.AddDays(-1), Now).Should().Be(TenantAccountState.Paid);
        TenantAccountStates.Classify(Active(tenantId), null, Now).Should().Be(
            TenantAccountState.Complimentary, "tahsilatsız etkin abonelik (ör. tanıtım hesabı) ücretli sayılmaz");
        TenantAccountStates.Classify(TrialStarted(tenantId, daysAgo: 30), null, Now).Should().Be(TenantAccountState.Expired);
        TenantAccountStates.Classify(null, null, Now).Should().Be(TenantAccountState.Expired);
    }

    [Theory]
    [InlineData(null, TenantAccountScope.Open)]
    [InlineData("closed", TenantAccountScope.Closed)]
    [InlineData("All", TenantAccountScope.All)]
    public void Filter_Defaults_To_Open_And_Parses_Case_Insensitively(string? status, TenantAccountScope expected)
        => Filter(status).Scope.Should().Be(expected);

    [Theory]
    [InlineData("Silinmis", null, "TenantAccounts.InvalidStatus")]
    [InlineData(null, "Closed", "TenantAccounts.InvalidState")]
    [InlineData(null, "Bedava", "TenantAccounts.InvalidState")]
    public void Filter_Rejects_Unknown_Values(string? status, string? state, string code)
        => AdminTenantFilter.Parse(status, state, null, false).Error.Code.Should().Be(code);

    [Fact]
    public void Audit_Target_Has_No_Search_Text()
    {
        var target = AdminTenantFilter.AuditTarget("Closed", "Paid", "ayse@example.com", excludeInternal: true);

        target.Should().Be("Status=Closed;State=Paid;Internal=Exclude;Search=yes");
        AdminTenantFilter.AuditTarget(null, null, null, false).Should().Be("Status=Open;State=All;Internal=Include;Search=no");
    }

    [Fact]
    public async Task List_Shows_Open_By_Default_Newest_First_With_Open_And_Closed_Counts()
    {
        var accounts = Accounts(
            Row("Eski Klinik", 30, Trial),
            Row("Yeni Klinik", 1, Trial),
            Row("Kapalı Klinik", 10, Trial, closedDaysAgo: 2));

        var open = await accounts.ListAsync(Filter(), CancellationToken.None);
        open.Items.Select(a => a.Row.Tenant.Name).Should().Equal("Yeni Klinik", "Eski Klinik");
        (open.OpenCount, open.ClosedCount).Should().Be((2, 1));

        var closed = await accounts.ListAsync(Filter("Closed"), CancellationToken.None);
        closed.Items.Select(a => a.Row.Tenant.Name).Should().Equal("Kapalı Klinik");
        (closed.OpenCount, closed.ClosedCount).Should().Be((2, 1));

        (await accounts.ListAsync(Filter("All"), CancellationToken.None)).Items.Should().HaveCount(3);
    }

    [Fact]
    public async Task Subscription_State_Internal_And_Search_Filters_Narrow_Counts_Too()
    {
        var accounts = Accounts(
            Row("Ödeyen Klinik", 5, Active, collectedAtUtc: Now.AddDays(-1)),
            Row("Vetinity Tanıtım", 6, Active, isInternal: true),
            Row("Deneme Kliniği", 7, Trial, ownerEmail: "ilkadim.vet@example.com"),
            Row("Kapalı Ödeyen", 8, Active, collectedAtUtc: Now.AddDays(-3), closedDaysAgo: 1));

        var paid = await accounts.ListAsync(Filter(state: "paid"), CancellationToken.None);
        paid.Items.Select(a => a.Row.Tenant.Name).Should().Equal("Ödeyen Klinik");
        (paid.OpenCount, paid.ClosedCount).Should().Be((1, 1));

        var complimentary = await accounts.ListAsync(Filter(state: "Complimentary"), CancellationToken.None);
        complimentary.Items.Select(a => a.Row.Tenant.Name).Should().Equal("Vetinity Tanıtım");

        var external = await accounts.ListAsync(Filter(excludeInternal: true), CancellationToken.None);
        external.Items.Select(a => a.Row.Tenant.Name).Should().Equal("Ödeyen Klinik", "Deneme Kliniği");
        (external.OpenCount, external.ClosedCount).Should().Be((2, 1));

        // Türkçe büyük-küçük harf: "İLKADİM" e-postadaki "ilkadim" ile eşleşir.
        var search = await accounts.ListAsync(Filter(search: "İLKADİM"), CancellationToken.None);
        search.Items.Select(a => a.Row.Tenant.Name).Should().Equal("Deneme Kliniği");
    }

    [Fact]
    public async Task List_Query_Returns_Counts_Internal_Flag_And_Deletion_Date_For_Closed()
    {
        var closedRow = Row("Kapalı Klinik", 10, Trial, isInternal: true, closedDaysAgo: 2);
        var handler = Handler(Accounts(Row("Açık Klinik", 1, Trial), closedRow));

        var result = await handler.Handle(new GetAdminTenantsQuery(null, "Closed", null, false, 1, 20), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var list = result.Value!;
        list.Counts.Should().Be(new AdminTenantCountsDto(1, 1));
        list.TotalItems.Should().Be(1);
        var item = list.Items.Single();
        item.Status.Should().Be("Closed");
        item.IsInternal.Should().BeTrue();
        item.ClosedAtUtc.Should().Be(Now.AddDays(-2));
        item.DeletionRequestableAtUtc.Should().Be(Now.AddDays(28));
        item.AccountState.Should().Be("Trial");
    }

    [Fact]
    public async Task Export_Writes_Account_Closure_State_And_Internal_Columns()
    {
        var accounts = Accounts(
            Row("Tanıtım", 3, Active, isInternal: true),
            Row("Kapalı Klinik", 4, Trial, closedDaysAgo: 2));
        var facts = new Mock<ITenantClosureFacts>();
        facts.Setup(f => f.GetLastActivityByTenantAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, DateTime>());

        var result = await new ExportAdminTenantsQueryHandler(accounts, facts.Object)
            .Handle(new ExportAdminTenantsQuery(null, "All", null, false), CancellationToken.None);

        var lines = Encoding.UTF8.GetString(result.Value!.ContentUtf8Bom).TrimStart('﻿').Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        lines[0].Should().Be(
            "Kurum;Kayıt tarihi;Hesap;Kapanış tarihi;Paket;Durum;Deneme bitişi;Sahip;E-posta;Telefon;İl;İndirim kodu;Örnek klinik;Son etkinlik;İç hesap");
        lines[1].Split(';').Should().Equal(
            "Tanıtım", "29.11.2026", "Açık", "", "Kurumsal", "Ücretsiz", "26.11.2026", "Ayşe Yılmaz", "7@example.com", "", "İzmir", "", "Hayır", "",
            "Evet");
        lines[2].Split(';')[2..4].Should().Equal("Kapalı", "30.11.2026");
    }

    [Fact]
    public async Task Export_Escapes_Cells_Omits_Tax_Number_And_Applies_Internal_Filter()
    {
        var tenant = new Tenant("Kum; Deniz \"Vet\"", Now.AddDays(-5));
        var activation = new TenantActivation(tenant.Id);
        activation.MarkExampleClinicLoaded(Now.AddDays(-5));
        var paid = new AdminTenantAccountRow(
            tenant, Active(tenant.Id), activation, Now.AddDays(-1), "=Selin Akdeniz", "selin@example.com", "0242 555 01 01", "Antalya",
            "1234567890", "ORTAK20");
        var accounts = Accounts(paid, Row("Tanıtım", 3, Active, isInternal: true));
        var facts = new Mock<ITenantClosureFacts>();
        facts.Setup(f => f.GetLastActivityByTenantAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, DateTime> { [tenant.Id] = Now.AddHours(-1) });

        var result = await new ExportAdminTenantsQueryHandler(accounts, facts.Object)
            .Handle(new ExportAdminTenantsQuery(null, "All", null, true), CancellationToken.None);

        result.Value!.FileDownloadName.Should().Be("vetinity-klinik-hesaplari.csv");
        var content = Encoding.UTF8.GetString(result.Value.ContentUtf8Bom);
        content.Should().StartWith("﻿");
        content.Should().NotContain("1234567890", "vergi numarası dışa aktarmaya girmez");
        var lines = content.TrimStart('﻿').Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        lines.Should().HaveCount(2, "iç hesap filtreyle dosyaya girmez");
        lines[1].Should().Be(
            "\"Kum; Deniz \"\"Vet\"\"\";27.11.2026;Açık;;Kurumsal;Ücretli;26.11.2026;'=Selin Akdeniz;selin@example.com;0242 555 01 01;Antalya;"
            + "ORTAK20;Evet;02.12.2026;Hayır");
    }

    private static GetAdminTenantsQueryHandler Handler(AdminTenantAccounts accounts)
    {
        var requests = new Mock<IReadRepository<TenantDeletionRequest>>();
        requests.Setup(r => r.ListAsync(It.IsAny<ISpecification<TenantDeletionRequest>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        var facts = new Mock<ITenantClosureFacts>();
        facts.Setup(f => f.GetLastActivityByTenantAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, DateTime>());
        return new GetAdminTenantsQueryHandler(accounts, requests.Object, facts.Object, new FakeTimeProvider(Now));
    }
}
