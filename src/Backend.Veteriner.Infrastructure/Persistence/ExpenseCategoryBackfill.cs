namespace Backend.Veteriner.Infrastructure.Persistence;

/// <summary>
/// Gider kaydı (M1, migration <c>AddExpenses</c>): türü olan mevcut kiracılara yeni gider türlerini (kira, maaş, fatura vb.) bir kez
/// ekler; kiracıda aynı adlı tür varsa dokunmaz. Hiç türü olmayan kiracı tam listeyi DbMigrator <c>seed</c> adımından
/// (<c>CashMovementCategorySeeder</c>, <c>CashMovementCategory.DefaultNames</c>) alır; varsayılan liste burada tekrarlanmaz. Klinik
/// sonra adını değiştirir ya da pasife alırsa geri gelmez. Metin değiştirilirse yeni migration gerekir.
/// </summary>
public static class ExpenseCategoryBackfill
{
    public const string Sql = """
        INSERT INTO [CashMovementCategories] ([Id], [TenantId], [Name], [IsActive], [CreatedAtUtc])
        SELECT NEWID(), t.[Id], d.[Name], 1, SYSUTCDATETIME()
        FROM [Tenants] t
        CROSS JOIN (VALUES (N'Kira'), (N'Maaş'), (N'Elektrik, su, doğalgaz'), (N'İnternet ve telefon'), (N'Malzeme ve ilaç alımı'), (N'Vergi ve SGK')) AS d([Name])
        WHERE EXISTS (SELECT 1 FROM [CashMovementCategories] x WHERE x.[TenantId] = t.[Id])
          AND NOT EXISTS (SELECT 1 FROM [CashMovementCategories] x WHERE x.[TenantId] = t.[Id] AND x.[Name] = d.[Name]);
        """;
}
