using AwesomeAssertions;
using Backend.IntegrationTests.Infrastructure;
using Backend.Veteriner.Infrastructure.Persistence;
using Backend.Veteriner.Infrastructure.Persistence.TenantPurge;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Backend.IntegrationTests.Persistence;

/// <summary>
/// Kiracı silme planının model kapsamı: modeldeki her tablo ya kiracıya bağlanır ya da bilerek korunur; yeni bir tablo
/// sınıflanmadan eklenirse bu test kırılır. Bağlantı açılmaz (yalnız model).
/// </summary>
public sealed class TenantPurgePlanTests
{
    private const string NoConnection = "Server=(localdb)\\mssqllocaldb;Database=TenantPurgePlanModelOnly";

    private static IModel CommandModel()
    {
        using var db = IntegrationTestDbContexts.CreateSystem(
            new DbContextOptionsBuilder<AppDbContext>().UseSqlServer(NoConnection).Options);
        return db.GetService<IDesignTimeModel>().Model;
    }

    private static IModel QueryModel()
    {
        using var db = IntegrationTestDbContexts.CreateSystemQuery(
            new DbContextOptionsBuilder<QueryDbContext>().UseSqlServer(NoConnection).Options);
        return db.GetService<IDesignTimeModel>().Model;
    }

    public static TheoryData<string> Models => ["command", "query"];

    private static IModel ModelOf(string name) => name == "command" ? CommandModel() : QueryModel();

    private static string TableOf(IReadOnlyEntityType type) => $"[{type.GetTableName()}]";

    [Theory]
    [MemberData(nameof(Models))]
    public void EveryTable_IsClassified(string model)
    {
        var plan = TenantPurgePlan.For(ModelOf(model));

        plan.Unclassified.Should().BeEmpty("her tablo kiracıya bağlanmalı ya da TenantPurgeCatalog.KeptTypes'ta olmalı");
        plan.KeptButSelected.Should().BeEmpty("korunan olarak yazılı tablo kiracıya bağlanıyorsa katalog eskimiştir");
    }

    [Theory]
    [MemberData(nameof(Models))]
    public void EveryTenantIdTable_IsDeletedByTenantId(string model)
    {
        var entityTypes = ModelOf(model).GetEntityTypes().Where(t => t.GetTableName() is not null).ToList();
        var plan = TenantPurgePlan.For(ModelOf(model));
        var tenantTables = entityTypes
            .Where(t => t.GetProperties().Any(p => p.GetColumnName() == TenantPurgePlan.TenantIdColumn))
            .Select(TableOf)
            .Distinct()
            .ToList();

        tenantTables.Should().NotBeEmpty();
        foreach (var table in tenantTables)
        {
            var step = plan.Steps.SingleOrDefault(s => s.Table == table && s.Action == TenantPurgeAction.Delete);
            step.Should().NotBeNull($"{table} TenantId taşıyor");
            step!.Where.Should().Contain("[t0].[TenantId] = @tenantId");
        }
    }

    [Fact]
    public void CommandPlan_CoversRootsAndRelinkedTables()
    {
        var plan = TenantPurgePlan.For(CommandModel());
        var tables = plan.Steps.Where(s => s.Action == TenantPurgeAction.Delete).Select(s => s.Table).ToList();

        tables.Should().Contain(
        [
            "[Tenants]", "[Users]", "[UserRoles]", "[UserOperationClaims]", "[UserClinics]", "[VerificationTokens]",
            "[OwnerAccounts]", "[OwnerPortalCodes]", "[OwnerPortalRefreshTokens]", "[OwnerPushDevices]",
            "[OutboxMessages]", "[AuditLogs]", "[ImportBatchRows]", "[TrialSignupIdentities]", "[SignupEmailVerifications]",
            "[BillingWebhookReceipts]", "[EDocumentLines]", "[SaleLines]",
        ]);
        tables.Should().NotContain(["[Species]", "[Breeds]", "[OperationClaims]", "[Permissions]", "[LicensedProducts]"]);
        plan.Steps.Should().ContainSingle(s => s.Action == TenantPurgeAction.Detach && s.Table == "[SalesPartners]");
    }

    [Fact]
    public void CommandPlan_RowOwnedByAnotherTenant_IsNeverSelectedThroughParent()
    {
        var plan = TenantPurgePlan.For(CommandModel());

        // NOT NULL TenantId: yalnız kendi kiracısıyla seçilir.
        plan.Steps.Single(s => s.Table == "[UserTenants]").Where.Should().Be("[t0].[TenantId] = @tenantId");
        // Boş geçilebilir TenantId: ebeveyn yolu yalnız kiracısız satır için.
        plan.Steps.Single(s => s.Table == "[RefreshTokens]").Where.Should().Contain("[t0].[TenantId] IS NULL AND [t0].[UserId] IN");
    }

    [Theory]
    [MemberData(nameof(Models))]
    public void DeleteOrder_ChildrenBeforeParents(string model)
    {
        var entityTypes = ModelOf(model).GetEntityTypes().Where(t => t.GetTableName() is not null).ToList();
        var order = TenantPurgePlan.For(ModelOf(model)).Steps
            .Where(s => s.Action == TenantPurgeAction.Delete)
            .Select((s, i) => (s.Table, i))
            .ToDictionary(x => x.Table, x => x.i);

        foreach (var fk in entityTypes.SelectMany(t => t.GetForeignKeys()))
        {
            var child = TableOf(fk.DeclaringEntityType);
            var parent = TableOf(fk.PrincipalEntityType);
            if (child == parent || !order.ContainsKey(child) || !order.ContainsKey(parent))
                continue;

            order[child].Should().BeLessThan(order[parent], $"{child} → {parent} yabancı anahtarı");
        }
    }

    [Fact]
    public void QueryPlan_DeletesEveryReadModelByTenantId()
    {
        var plan = TenantPurgePlan.For(QueryModel());

        plan.Steps.Should().OnlyContain(s => s.Action == TenantPurgeAction.Delete && s.Where == "[t0].[TenantId] = @tenantId");
        plan.Steps.Select(s => s.Table).Should().NotContain("[ProcessedProjectionEvents]");
    }
}
