using Microsoft.EntityFrameworkCore;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Importer.LookupResolve;

/// <summary>
/// M27: updates the entity column behind an accepted worklist suggestion. The
/// table/column pair must be one the resolve stage actually binds, so an
/// unresolved_reference row can never name an arbitrary SQL target.
/// </summary>
public sealed class EfUnresolvedEntityWriter : IUnresolvedEntityWriter
{
    private readonly IDbContextFactory<Pencil2DbContext> _factory;

    public EfUnresolvedEntityWriter(IDbContextFactory<Pencil2DbContext> factory) => _factory = factory;

    public async Task<int> ApplyAsync(
        string entityType, long entityRowId, string columnName, string canonical,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entityType);
        ArgumentException.ThrowIfNullOrWhiteSpace(columnName);
        ArgumentException.ThrowIfNullOrWhiteSpace(canonical);

        if (!LookupResolveTables.BoundColumns.TryGetValue(entityType, out IReadOnlyList<BoundColumn>? columns)
            || !columns.Any(c => string.Equals(c.Column, columnName, StringComparison.Ordinal)))
        {
            throw new InvalidOperationException(
                $"No bound lookup column {entityType}.{columnName}; refusing to update the entity.");
        }

        await using Pencil2DbContext db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        string table = Quote(entityType);
        string column = Quote(columnName);
#pragma warning disable EF1002 // identifiers come from the bound-column whitelist; values are parameters
        return await db.Database.ExecuteSqlRawAsync(
            $"UPDATE {table} SET {column} = {{0}} WHERE id = {{1}} AND ({column} IS NULL OR {column} = '');",
            [canonical, entityRowId], ct).ConfigureAwait(false);
#pragma warning restore EF1002
    }

    private static string Quote(string identifier) =>
        "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
}
