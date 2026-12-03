namespace Backend.Veteriner.Infrastructure.Persistence;

/// <summary>
/// Gider kaydı (M1, migration <c>AddExpenses</c>): mevcut kiracılara yeni gider türlerini (kira, maaş, fatura vb.) ekler; kayıt dışı
/// yoldan açılıp hiç türü olmayan kiracı tam varsayılan listeyi alır. Yeni kiracı türleri <c>CashMovementCategory.DefaultNames</c> ile
/// alır. Kiracıda aynı adlı tür varsa dokunmaz. Migration bir kez çalıştırır; klinik sonra adını değiştirir ya da pasife alırsa geri
/// gelmez. Metin değiştirilirse yeni migration gerekir.
/// </summary>
public static class ExpenseCategoryBackfill
{
    public const string Sql = """
        INSERT INTO [CashMovementCategories] ([Id], [TenantId], [Name], [IsActive], [CreatedAtUtc])
        SELECT NEWID(), t.[Id], d.[Name], 1, SYSUTCDATETIME()
        FROM [Tenants] t
        CROSS JOIN (VALUES (N'Bankaya yatırma'), (N'Masraf'), (N'Bozuk para'), (N'Diğer')) AS d([Name])
        WHERE NOT EXISTS (SELECT 1 FROM [CashMovementCategories] x WHERE x.[TenantId] = t.[Id]);

        INSERT INTO [CashMovementCategories] ([Id], [TenantId], [Name], [IsActive], [CreatedAtUtc])
        SELECT NEWID(), t.[Id], d.[Name], 1, SYSUTCDATETIME()
        FROM [Tenants] t
        CROSS JOIN (VALUES (N'Kira'), (N'Maaş'), (N'Elektrik, su, doğalgaz'), (N'İnternet ve telefon'), (N'Malzeme ve ilaç alımı'), (N'Vergi ve SGK')) AS d([Name])
        WHERE NOT EXISTS (SELECT 1 FROM [CashMovementCategories] x WHERE x.[TenantId] = t.[Id] AND x.[Name] = d.[Name]);
        """;
}
