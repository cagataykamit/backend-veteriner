using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Backend.Veteriner.Infrastructure.Persistence.TenantPurge;

public enum TenantPurgeAction
{
    Delete,

    /// <summary>Satır kalır; kiracıyı gösteren kolon <c>NULL</c> yapılır.</summary>
    Detach,
}

/// <summary>
/// Plan adımı. <see cref="Where"/> <c>[t0]</c> takma adlı tablo için SQL koşuludur; <c>@tenantId</c> parametresini ve
/// <see cref="TenantPurgePlan.UsersTempTable"/> / <see cref="TenantPurgePlan.OwnerAccountsTempTable"/> geçici tablolarını kullanır.
/// </summary>
public sealed record TenantPurgeStep(string Table, TenantPurgeAction Action, string Where, string? DetachColumn = null)
{
    public string CountSql => $"SELECT COUNT_BIG(*) FROM {Table} AS [t0] WHERE {Where}";

    public string ExecuteSql => Action == TenantPurgeAction.Delete
        ? $"DELETE [t0] FROM {Table} AS [t0] WHERE {Where}"
        : $"UPDATE [t0] SET [t0].[{DetachColumn}] = NULL FROM {Table} AS [t0] WHERE {Where}";
}

/// <summary>
/// Bir bağlamın (komut ya da sorgu DB) kiracı silme planı; EF modelinden çıkarılır, elle tablo listesi tutulmaz. Satır kiracıya
/// aittir, eğer:
/// <list type="bullet">
///   <item><c>TenantId</c> kolonu silinen kiracıdır;</item>
///   <item>kendi kiracısı yoksa (kolon yok ya da <c>NULL</c>) ve yabancı anahtarla (ya da <see cref="TenantPurgeCatalog.SoftReferences"/>
///   bağıyla) kiracıya ait bir satırı gösteriyorsa;</item>
///   <item>kök kuralına uyuyorsa (kiracı satırı, <see cref="TenantPurgeRules"/>'la seçilen kullanıcı ve portal hesabı, kiracı
///   kimliğini taşıyan outbox yükü).</item>
/// </list>
/// Başka kiracının satırı hiçbir yoldan seçilmez. Silme sırası yabancı anahtarlara göre önce çocuk, sonra ebeveyndir.
/// </summary>
public sealed class TenantPurgePlan
{
    public const string TenantIdColumn = "TenantId";
    public const string UsersTempTable = "#PurgeUsers";
    public const string OwnerAccountsTempTable = "#PurgeOwnerAccounts";

    private readonly Dictionary<string, TableInfo> _tables;
    private readonly Dictionary<string, string?> _predicates = new(StringComparer.Ordinal);
    private readonly HashSet<string> _resolving = new(StringComparer.Ordinal);

    private TenantPurgePlan(Dictionary<string, TableInfo> tables)
    {
        _tables = tables;
        foreach (var name in tables.Keys.Order(StringComparer.Ordinal))
            Resolve(name);

        Steps = BuildSteps();
        Unclassified = tables.Values
            .Where(t => _predicates[t.Name] is null && !t.Types.Any(TenantPurgeCatalog.KeptTypes.ContainsKey))
            .Select(t => t.Name)
            .Order(StringComparer.Ordinal)
            .ToList();
        KeptButSelected = tables.Values
            .Where(t => _predicates[t.Name] is not null && t.Types.Any(TenantPurgeCatalog.KeptTypes.ContainsKey)
                        && t.DetachColumn is null)
            .Select(t => t.Name)
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Uygulama sırasında adımlar: önce bağ boşaltma, sonra silme (önce çocuk).</summary>
    public IReadOnlyList<TenantPurgeStep> Steps { get; }

    /// <summary>Ne kiracıya bağlanan ne de korunan olarak işaretli tablolar; boş olmalı (kapsam testi).</summary>
    public IReadOnlyList<string> Unclassified { get; }

    /// <summary>Korunan olarak işaretli ama kiracıya bağlanan tablolar; boş olmalı (katalog eskimiş demektir).</summary>
    public IReadOnlyList<string> KeptButSelected { get; }

    /// <summary>Varlık türünün tablosundaki adım; tablo kiracıya bağlı değilse <c>null</c>.</summary>
    public TenantPurgeStep? StepFor(Type clrType)
    {
        var table = _tables.Values.SingleOrDefault(t => t.Types.Contains(clrType));
        return table is null ? null : Steps.SingleOrDefault(s => s.Table == table.Name);
    }

    public static TenantPurgePlan For(DbContext db) => For(db.GetService<IDesignTimeModel>().Model);

    public static TenantPurgePlan For(IModel model)
    {
        var tables = new Dictionary<string, TableInfo>(StringComparer.Ordinal);
        foreach (var entityType in model.GetEntityTypes())
        {
            var tableName = entityType.GetTableName();
            if (tableName is null)
                continue;

            var name = Quote(entityType.GetSchema(), tableName);
            if (!tables.TryGetValue(name, out var table))
                tables[name] = table = new TableInfo(name);

            table.Add(entityType);
        }

        foreach (var table in tables.Values)
            table.LinkParents(tables);

        return new TenantPurgePlan(tables);
    }

    private string? Resolve(string tableName)
    {
        if (_predicates.TryGetValue(tableName, out var known))
            return known;
        if (!_resolving.Add(tableName))
            throw new InvalidOperationException($"Kiracı silme planı: {tableName} için döngülü bağ; plan kurulamadı.");

        var table = _tables[tableName];
        var parts = new List<string>();
        if (table.TenantIdNullable is not null)
            parts.Add($"[t0].[{TenantIdColumn}] = @tenantId");

        if (table.Types.Contains(TenantPurgeCatalog.TenantType))
            parts.Add("[t0].[Id] = @tenantId");
        if (table.Types.Contains(TenantPurgeCatalog.UserType))
            parts.Add($"[t0].[Id] IN (SELECT [Id] FROM {UsersTempTable})");
        if (table.Types.Contains(TenantPurgeCatalog.OwnerAccountType))
            parts.Add($"[t0].[Id] IN (SELECT [Id] FROM {OwnerAccountsTempTable})");
        if (table.Types.Contains(TenantPurgeCatalog.OutboxType))
            parts.Add("[t0].[Payload] LIKE @tenantIdPattern");

        // Kendi kiracısı olan satır (NOT NULL TenantId) başka kiracının satırına bağlı diye silinmez.
        if (table.TenantIdNullable is not false)
        {
            var guard = table.TenantIdNullable is true ? $"[t0].[{TenantIdColumn}] IS NULL AND " : string.Empty;
            foreach (var link in table.Parents)
            {
                if (link.Parent == tableName)
                    continue;

                var parentWhere = Resolve(link.Parent);
                if (parentWhere is null)
                    continue;

                parts.Add($"({guard}[t0].[{link.Column}] IN (SELECT [t1].[{link.ParentColumn}] FROM {link.Parent} AS [t1] WHERE {Nest(parentWhere)}))");
            }
        }

        _resolving.Remove(tableName);
        var where = parts.Count == 0 ? null : string.Join(" OR ", parts);
        _predicates[tableName] = where;
        return where;
    }

    /// <summary>İç sorgunun takma adları dış sorguyla çakışmasın: <c>[tN]</c> → <c>[tN+1]</c>.</summary>
    private static string Nest(string where)
    {
        for (var depth = 9; depth >= 0; depth--)
            where = where.Replace($"[t{depth}]", $"[t{depth + 1}]", StringComparison.Ordinal);
        return $"({where})";
    }

    private List<TenantPurgeStep> BuildSteps()
    {
        var steps = new List<TenantPurgeStep>();
        foreach (var table in _tables.Values.Where(t => t.DetachColumn is not null).OrderBy(t => t.Name, StringComparer.Ordinal))
            steps.Add(new TenantPurgeStep(table.Name, TenantPurgeAction.Detach, $"[t0].[{table.DetachColumn}] = @tenantId", table.DetachColumn));

        var selected = _tables.Values
            .Where(t => _predicates[t.Name] is not null && t.DetachColumn is null)
            .Select(t => t.Name)
            .ToHashSet(StringComparer.Ordinal);

        // Önce çocuk: bir tabloyu gösteren seçili tabloların hepsi silinmeden o tablo silinmez (Kahn; ada göre kararlı).
        var children = selected.ToDictionary(
            name => name,
            name => _tables.Values
                .Where(c => c.Name != name && selected.Contains(c.Name) && c.Parents.Any(p => p.Parent == name))
                .Select(c => c.Name)
                .ToHashSet(StringComparer.Ordinal),
            StringComparer.Ordinal);

        var remaining = new SortedSet<string>(selected, StringComparer.Ordinal);
        while (remaining.Count > 0)
        {
            var next = remaining.FirstOrDefault(name => !children[name].Overlaps(remaining))
                ?? throw new InvalidOperationException(
                    $"Kiracı silme planı: yabancı anahtar döngüsü ({string.Join(", ", remaining)}); silme sırası kurulamadı.");
            steps.Add(new TenantPurgeStep(next, TenantPurgeAction.Delete, _predicates[next]!));
            remaining.Remove(next);
        }

        return steps;
    }

    private static string Quote(string? schema, string table)
        => schema is null ? $"[{table}]" : $"[{schema}].[{table}]";

    private sealed record ParentLink(string Column, string Parent, string ParentColumn);

    private sealed class TableInfo(string name)
    {
        private readonly List<IEntityType> _entityTypes = [];

        public string Name { get; } = name;

        public HashSet<Type> Types { get; } = [];

        /// <summary><c>TenantId</c> kolonu yoksa <c>null</c>; varsa boş geçilebilirliği.</summary>
        public bool? TenantIdNullable { get; private set; }

        public string? DetachColumn { get; private set; }

        public List<ParentLink> Parents { get; } = [];

        public void Add(IEntityType entityType)
        {
            _entityTypes.Add(entityType);
            Types.Add(entityType.ClrType);

            var tenantId = entityType.GetProperties().FirstOrDefault(p => p.GetColumnName() == TenantIdColumn);
            if (tenantId is not null)
                TenantIdNullable = (TenantIdNullable ?? false) || tenantId.IsNullable;

            foreach (var (type, property) in TenantPurgeCatalog.DetachedReferences)
            {
                if (type == entityType.ClrType)
                    DetachColumn = Column(entityType, property);
            }
        }

        public void LinkParents(Dictionary<string, TableInfo> tables)
        {
            foreach (var entityType in _entityTypes)
            {
                foreach (var fk in entityType.GetForeignKeys())
                {
                    var principalTable = fk.PrincipalEntityType.GetTableName();
                    if (principalTable is null)
                        continue;

                    var parent = Quote(fk.PrincipalEntityType.GetSchema(), principalTable);
                    if (parent == Name)
                        continue;
                    if (fk.Properties.Count != 1)
                        throw new InvalidOperationException($"Kiracı silme planı: {Name} bileşik yabancı anahtar desteklenmiyor.");

                    Parents.Add(new ParentLink(fk.Properties[0].GetColumnName(), parent, fk.PrincipalKey.Properties[0].GetColumnName()));
                }

                foreach (var soft in TenantPurgeCatalog.SoftReferences.Where(s => s.Child == entityType.ClrType))
                {
                    var parentType = tables.Values.SelectMany(t => t._entityTypes).FirstOrDefault(e => e.ClrType == soft.Parent)
                        ?? throw new InvalidOperationException($"Kiracı silme planı: {soft.Parent.Name} modelde yok.");
                    var parent = tables.Values.Single(t => t.Types.Contains(soft.Parent)).Name;
                    Parents.Add(new ParentLink(Column(entityType, soft.ChildProperty), parent, Column(parentType, soft.ParentProperty)));
                }
            }
        }

        private static string Column(IEntityType entityType, string property)
            => (entityType.FindProperty(property)
                ?? throw new InvalidOperationException($"Kiracı silme planı: {entityType.ClrType.Name}.{property} modelde yok."))
                .GetColumnName();
    }
}
