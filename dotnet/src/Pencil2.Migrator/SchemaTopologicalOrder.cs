using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.PostgreSql;

namespace Pencil2.Migrator;

/// <summary>Describes a self-referencing foreign key within a single table.</summary>
internal sealed record SelfReferenceForeignKey(
    IReadOnlyList<string> ForeignKeyColumns,
    IReadOnlyList<string> PrincipalKeyColumns);

/// <summary>Result of topological ordering including cycle diagnostics.</summary>
public sealed record SchemaTopologicalOrderResult(
    IReadOnlyList<TableSchemaDescriptor> Tables,
    bool HasCycle,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Derives domain table descriptors and deterministic parent-before-child
/// topological order from an EF Core <see cref="IModel"/>.
/// </summary>
public static class SchemaTopologicalOrder
{
    internal const string EfMigrationsHistoryTable = "__EFMigrationsHistory";
    internal const string EfMigrationsLockTable = "__EFMigrationsLock";

    private const string DesignTimeConnectionString =
        "Host=localhost;Port=5432;Database=pencil2_model;Username=postgres;Password=postgres";

    /// <summary>
    /// Builds the Pencil2 <see cref="IModel"/> configured for PostgreSQL without opening a live database connection.
    /// </summary>
    public static IModel CreatePencil2Model()
    {
        DbContextOptions<Pencil2DbContext> options = new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseNpgsql(
                DesignTimeConnectionString,
                npgsql => npgsql.AddPostgreSqlMigrationsAssembly())
            .Options;

        using Pencil2DbContext context = new(options, TimeProvider.System, SystemCurrentUser.Instance);
        return context.Model;
    }

    /// <summary>
    /// Builds the topologically ordered list of domain tables for the Pencil2 EF Core model.
    /// </summary>
    public static IReadOnlyList<TableSchemaDescriptor> BuildForPencil2Model()
    {
        IModel model = CreatePencil2Model();
        return BuildFromModel(model);
    }

    /// <summary>
    /// Builds the topologically ordered list of domain tables and cycle diagnostics for the Pencil2 EF Core model.
    /// </summary>
    public static SchemaTopologicalOrderResult BuildWithDiagnosticsForPencil2Model()
    {
        IModel model = CreatePencil2Model();
        return BuildWithDiagnostics(model);
    }

    /// <summary>
    /// Derives topologically ordered domain table descriptors from <paramref name="model"/>.
    /// </summary>
    public static IReadOnlyList<TableSchemaDescriptor> BuildFromModel(IModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return BuildWithDiagnostics(model).Tables;
    }

    /// <summary>
    /// Derives topologically ordered domain table descriptors and cycle diagnostics from <paramref name="model"/>.
    /// </summary>
    public static SchemaTopologicalOrderResult BuildWithDiagnostics(IModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        Dictionary<string, TableAccumulator> accumulators = CollectTableAccumulators(model);
        Dictionary<string, TableSchemaDescriptor> descriptors = new(StringComparer.Ordinal);
        foreach (KeyValuePair<string, TableAccumulator> entry in accumulators)
        {
            descriptors[entry.Key] = entry.Value.BuildDescriptor(accumulators.Keys);
        }

        return SortTopologically(descriptors);
    }

    internal static IReadOnlyDictionary<string, IReadOnlyList<SelfReferenceForeignKey>> ExtractSelfReferenceForeignKeys(
        IModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        Dictionary<string, List<SelfReferenceForeignKey>> byTable = new(StringComparer.Ordinal);
        foreach (IEntityType entityType in model.GetEntityTypes())
        {
            string? tableName = entityType.GetTableName();
            if (IsExcludedTable(tableName))
            {
                continue;
            }

            StoreObjectIdentifier storeObject = StoreObjectIdentifier.Table(tableName!, entityType.GetSchema());
            foreach (IForeignKey foreignKey in entityType.GetForeignKeys())
            {
                string? principalTable = foreignKey.PrincipalEntityType.GetTableName();
                if (!string.Equals(principalTable, tableName, StringComparison.Ordinal))
                {
                    continue;
                }

                StoreObjectIdentifier principalStore = StoreObjectIdentifier.Table(
                    principalTable!,
                    foreignKey.PrincipalEntityType.GetSchema());

                List<string> fkColumns = new(foreignKey.Properties.Count);
                List<string> principalColumns = new(foreignKey.PrincipalKey.Properties.Count);
                for (int i = 0; i < foreignKey.Properties.Count; i++)
                {
                    string? fkCol = foreignKey.Properties[i].GetColumnName(storeObject);
                    string? principalCol = foreignKey.PrincipalKey.Properties[i].GetColumnName(principalStore);
                    if (!string.IsNullOrEmpty(fkCol) && !string.IsNullOrEmpty(principalCol))
                    {
                        fkColumns.Add(fkCol);
                        principalColumns.Add(principalCol);
                    }
                }

                if (fkColumns.Count == 0 || fkColumns.Count != principalColumns.Count)
                {
                    continue;
                }

                if (!byTable.TryGetValue(tableName!, out List<SelfReferenceForeignKey>? list))
                {
                    list = [];
                    byTable[tableName!] = list;
                }

                list.Add(new SelfReferenceForeignKey(fkColumns, principalColumns));
            }
        }

        Dictionary<string, IReadOnlyList<SelfReferenceForeignKey>> result = new(StringComparer.Ordinal);
        foreach (KeyValuePair<string, List<SelfReferenceForeignKey>> pair in byTable)
        {
            result[pair.Key] = pair.Value;
        }

        return result;
    }

    internal static string QuoteIdentifier(string identifier)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(identifier);
        if (identifier.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArgumentException("SQL identifier must not contain null characters.", nameof(identifier));
        }

        return "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    private static Dictionary<string, TableAccumulator> CollectTableAccumulators(IModel model)
    {
        Dictionary<string, TableAccumulator> accumulators = new(StringComparer.Ordinal);

        foreach (IEntityType entityType in model.GetEntityTypes())
        {
            string? tableName = entityType.GetTableName();
            if (IsExcludedTable(tableName))
            {
                continue;
            }

            if (!accumulators.TryGetValue(tableName!, out TableAccumulator? accumulator))
            {
                accumulator = new TableAccumulator(tableName!);
                accumulators[tableName!] = accumulator;
            }

            accumulator.MergeEntityType(entityType);
        }

        return accumulators;
    }

    private static bool IsExcludedTable(string? tableName) =>
        string.IsNullOrWhiteSpace(tableName)
        || string.Equals(tableName, EfMigrationsHistoryTable, StringComparison.OrdinalIgnoreCase)
        || string.Equals(tableName, EfMigrationsLockTable, StringComparison.OrdinalIgnoreCase);

    private static SchemaTopologicalOrderResult SortTopologically(
        IReadOnlyDictionary<string, TableSchemaDescriptor> descriptors)
    {
        Dictionary<string, int> inDegree = new(StringComparer.Ordinal);
        Dictionary<string, List<string>> dependents = new(StringComparer.Ordinal);
        Dictionary<string, HashSet<string>> remainingParents = new(StringComparer.Ordinal);

        foreach (string tableName in descriptors.Keys)
        {
            inDegree[tableName] = 0;
            dependents[tableName] = [];
            remainingParents[tableName] = new HashSet<string>(StringComparer.Ordinal);
        }

        foreach (TableSchemaDescriptor descriptor in descriptors.Values)
        {
            foreach (string parent in descriptor.ReferencedParentTables)
            {
                if (!descriptors.ContainsKey(parent) || string.Equals(parent, descriptor.TableName, StringComparison.Ordinal))
                {
                    continue;
                }

                if (remainingParents[descriptor.TableName].Add(parent))
                {
                    inDegree[descriptor.TableName]++;
                    dependents[parent].Add(descriptor.TableName);
                }
            }
        }

        SortedSet<string> ready = new(StringComparer.Ordinal);
        foreach (KeyValuePair<string, int> pair in inDegree)
        {
            if (pair.Value == 0)
            {
                ready.Add(pair.Key);
            }
        }

        HashSet<string> visited = new(StringComparer.Ordinal);
        List<TableSchemaDescriptor> ordered = new(descriptors.Count);
        List<string> warnings = [];
        bool hasCycle = false;

        while (ordered.Count < descriptors.Count)
        {
            string nextTable;
            if (ready.Count > 0)
            {
                nextTable = ready.Min!;
                ready.Remove(nextTable);
            }
            else
            {
                hasCycle = true;
                nextTable = SelectCycleBreakTable(descriptors.Keys, visited, inDegree);
                List<string> unresolvedParents = remainingParents[nextTable]
                    .OrderBy(static name => name, StringComparer.Ordinal)
                    .ToList();
                warnings.Add(
                    $"Foreign-key cycle detected; deterministically breaking cycle at '{nextTable}' " +
                    $"(remaining parent dependencies: {string.Join(", ", unresolvedParents)}).");
            }

            if (!visited.Add(nextTable))
            {
                continue;
            }

            ordered.Add(descriptors[nextTable]);

            foreach (string child in dependents[nextTable])
            {
                if (visited.Contains(child))
                {
                    continue;
                }

                remainingParents[child].Remove(nextTable);
                inDegree[child] = Math.Max(0, inDegree[child] - 1);
                if (inDegree[child] == 0)
                {
                    ready.Add(child);
                }
            }
        }

        return new SchemaTopologicalOrderResult(ordered, hasCycle, warnings);
    }

    private static string SelectCycleBreakTable(
        IEnumerable<string> allTables,
        HashSet<string> visited,
        Dictionary<string, int> inDegree)
    {
        string? bestTable = null;
        int bestDegree = int.MaxValue;

        foreach (string candidate in allTables)
        {
            if (visited.Contains(candidate))
            {
                continue;
            }

            int degree = inDegree[candidate];
            if (bestTable is null
                || degree < bestDegree
                || (degree == bestDegree && string.CompareOrdinal(candidate, bestTable) < 0))
            {
                bestTable = candidate;
                bestDegree = degree;
            }
        }

        return bestTable!;
    }

    private static Type ResolveStoreClrType(IProperty property)
    {
        ValueConverter? converter = property.FindTypeMapping()?.Converter ?? property.GetValueConverter();
        Type baseType = converter?.ProviderClrType ?? property.ClrType;
        Type unwrapped = Nullable.GetUnderlyingType(baseType) ?? baseType;

        if (unwrapped.IsEnum)
        {
            unwrapped = Enum.GetUnderlyingType(unwrapped);
        }

        if (property.IsNullable && unwrapped.IsValueType)
        {
            return typeof(Nullable<>).MakeGenericType(unwrapped);
        }

        return unwrapped;
    }

    private static bool IsIdentityOrAutoIncrement(
        IProperty property,
        StoreObjectIdentifier storeObject,
        Type storeClrType)
    {
        NpgsqlValueGenerationStrategy strategy = NpgsqlPropertyExtensions.GetValueGenerationStrategy(property, storeObject);
        if (strategy is NpgsqlValueGenerationStrategy.IdentityByDefaultColumn
            or NpgsqlValueGenerationStrategy.IdentityAlwaysColumn
            or NpgsqlValueGenerationStrategy.SerialColumn)
        {
            return true;
        }

        if (strategy != NpgsqlValueGenerationStrategy.None)
        {
            return false;
        }

        if (!property.IsPrimaryKey() || property.ValueGenerated != ValueGenerated.OnAdd)
        {
            return false;
        }

        IKey? primaryKey = (property.DeclaringType as IEntityType)?.FindPrimaryKey();
        if (primaryKey is null || primaryKey.Properties.Count != 1)
        {
            return false;
        }

        if (property.TryGetDefaultValue(storeObject, out _)
            || !string.IsNullOrWhiteSpace(property.GetDefaultValueSql(storeObject))
            || !string.IsNullOrWhiteSpace(property.GetComputedColumnSql(storeObject)))
        {
            return false;
        }

        Type unwrapped = Nullable.GetUnderlyingType(storeClrType) ?? storeClrType;
        return unwrapped == typeof(int)
            || unwrapped == typeof(long)
            || unwrapped == typeof(short)
            || unwrapped == typeof(byte);
    }

    private sealed class TableAccumulator(string tableName)
    {
        private readonly string _tableName = tableName;
        private readonly Dictionary<string, ColumnDescriptor> _columnsByName = new(StringComparer.Ordinal);
        private readonly List<string> _columnOrder = [];
        private readonly List<string> _primaryKeyColumns = [];
        private readonly HashSet<string> _primaryKeySet = new(StringComparer.Ordinal);
        private readonly HashSet<string> _parentTables = new(StringComparer.Ordinal);
        private bool _hasSelfReference;

        public void MergeEntityType(IEntityType entityType)
        {
            StoreObjectIdentifier storeObject = StoreObjectIdentifier.Table(_tableName, entityType.GetSchema());

            foreach (IProperty property in entityType.GetProperties())
            {
                string? columnName = property.GetColumnName(storeObject);
                if (string.IsNullOrWhiteSpace(columnName))
                {
                    continue;
                }

                Type storeClrType = ResolveStoreClrType(property);
                bool isIdentity = IsIdentityOrAutoIncrement(property, storeObject, storeClrType);

                if (_columnsByName.TryGetValue(columnName, out ColumnDescriptor? existing))
                {
                    _columnsByName[columnName] = existing with
                    {
                        IsNullable = existing.IsNullable && property.IsNullable,
                        IsIdentityOrAutoIncrement = existing.IsIdentityOrAutoIncrement || isIdentity,
                    };
                }
                else
                {
                    _columnsByName[columnName] = new ColumnDescriptor(
                        columnName,
                        storeClrType,
                        property.IsNullable,
                        isIdentity);
                    _columnOrder.Add(columnName);
                }
            }

            IKey? primaryKey = entityType.FindPrimaryKey();
            if (primaryKey is not null)
            {
                foreach (IProperty pkProp in primaryKey.Properties)
                {
                    string? pkCol = pkProp.GetColumnName(storeObject);
                    if (!string.IsNullOrWhiteSpace(pkCol) && _primaryKeySet.Add(pkCol))
                    {
                        _primaryKeyColumns.Add(pkCol);
                    }
                }
            }

            foreach (IForeignKey foreignKey in entityType.GetForeignKeys())
            {
                string? principalTable = foreignKey.PrincipalEntityType.GetTableName();
                if (IsExcludedTable(principalTable))
                {
                    continue;
                }

                if (string.Equals(principalTable, _tableName, StringComparison.Ordinal))
                {
                    _hasSelfReference = true;
                }
                else
                {
                    _parentTables.Add(principalTable!);
                }
            }
        }

        public TableSchemaDescriptor BuildDescriptor(IEnumerable<string> validDomainTables)
        {
            HashSet<string> domainSet = new(validDomainTables, StringComparer.Ordinal);
            List<ColumnDescriptor> columns = new(_columnOrder.Count);
            foreach (string colName in _columnOrder)
            {
                columns.Add(_columnsByName[colName]);
            }

            List<string> parents = _parentTables
                .Where(domainSet.Contains)
                .OrderBy(static name => name, StringComparer.Ordinal)
                .ToList();

            return new TableSchemaDescriptor(
                _tableName,
                columns,
                _primaryKeyColumns,
                parents,
                _hasSelfReference);
        }
    }
}
