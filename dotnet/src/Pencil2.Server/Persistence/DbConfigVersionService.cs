using System.Data;
using System.Data.Common;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Reliability;

namespace Pencil2.Server.Persistence;

/// <summary>
/// Durable EF Core-backed <see cref="IConfigVersionService"/> persisting a singleton row (Id = 1)
/// in <c>server_config_state</c> with atomic multi-instance increments and synchronous queries.
/// </summary>
public sealed class DbConfigVersionService(
    IDbContextFactory<ServerOperationalDbContext> contextFactory,
    TimeProvider clock,
    AmbientDbScope ambient,
    TenantOperationScope? tenant = null) : IConfigVersionService
{
    private const int SingletonRowId = 1;

    private readonly IDbContextFactory<ServerOperationalDbContext> _contextFactory =
        contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    private readonly TimeProvider _clock = clock ?? throw new ArgumentNullException(nameof(clock));

    public long CurrentVersion
    {
        get
        {
            using ServerOperationalDbContext db = _contextFactory.CreateDbContext();

            long? existing = db.ConfigState
                .AsNoTracking()
                .Where(x => x.Id == SingletonRowId)
                .Select(x => (long?)x.Version)
                .FirstOrDefault();

            if (existing.HasValue)
            {
                return existing.Value;
            }

            string nowText = FormatUtc(_clock.GetUtcNow());
            db.Database.OpenConnection();
            tenant?.Validate(db);

            using (DbCommand command = db.Database.GetDbConnection().CreateCommand())
            {
                command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
                command.CommandText = """
                    INSERT INTO server_config_state (id, version, updated_at_utc)
                    VALUES (1, 1, @updatedAtUtc)
                    ON CONFLICT (id) DO NOTHING;
                    """;
                AddStringParameter(command, "@updatedAtUtc", nowText);
                command.ExecuteNonQuery();
            }

            return db.ConfigState
                .AsNoTracking()
                .Where(x => x.Id == SingletonRowId)
                .Select(x => x.Version)
                .First();
        }
    }

    public long Bump()
    {
        if (ambient.HasActiveUnit)
        {
            using DbContextLease lease = ambient.Lease();
            return Bump(lease.Context);
        }

        using ServerOperationalDbContext db = _contextFactory.CreateDbContext();
        db.Database.OpenConnection();
        return Bump(db);
    }

    private long Bump(DbContext context)
    {
        tenant?.Validate(context);
        var database = context.Database;
        using DbCommand command = database.GetDbConnection().CreateCommand();
        command.Transaction = database.CurrentTransaction?.GetDbTransaction();
        command.CommandText = """
            INSERT INTO server_config_state (id, version, updated_at_utc)
            VALUES (1, 2, @updatedAtUtc)
            ON CONFLICT (id) DO UPDATE SET
                version = server_config_state.version + 1,
                updated_at_utc = @updatedAtUtc
            RETURNING version;
            """;
        AddStringParameter(command, "@updatedAtUtc", FormatUtc(_clock.GetUtcNow()));

        object? scalar = command.ExecuteScalar();
        return Convert.ToInt64(scalar, CultureInfo.InvariantCulture);
    }

    private static void AddStringParameter(DbCommand command, string name, string value)
    {
        DbParameter parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = DbType.String;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private static string FormatUtc(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
}
