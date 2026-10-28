using System.Reflection;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Pencil2.Infrastructure.Data;

public static class MigrationCatalog
{
    public static IReadOnlySet<string> CompiledMigrationIds { get; } = typeof(Pencil2DbContext).Assembly
        .GetTypes()
        .Select(type => type.GetCustomAttribute<MigrationAttribute>(inherit: false)?.Id)
        .OfType<string>()
        .ToHashSet(StringComparer.Ordinal);

    public static string? LatestMigrationId { get; } = CompiledMigrationIds
        .OrderByDescending(id => id, StringComparer.Ordinal)
        .FirstOrDefault();
}
