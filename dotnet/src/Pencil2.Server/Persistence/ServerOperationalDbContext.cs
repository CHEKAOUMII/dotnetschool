using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Server.Persistence;

/// <summary>
/// Dedicated EF Core DbContext for Pencil2.Server operational tables (opaque sessions,
/// idempotency outcomes, config version, ADR-0002 import leases/fencing, and server-side staged uploads).
/// Kept separate from <see cref="Pencil2.Infrastructure.Data.Pencil2DbContext"/> so school domain
/// schema migrations and SQLite-to-PostgreSQL reconciliation remain 1:1 with domain tables.
/// </summary>
public sealed class ServerOperationalDbContext(DbContextOptions<ServerOperationalDbContext> options)
    : DbContext(options)
{
    public DbSet<ServerSessionRow> Sessions => Set<ServerSessionRow>();
    public DbSet<ServerPasswordChangeReferenceRow> PasswordChangeReferences => Set<ServerPasswordChangeReferenceRow>();
    public DbSet<ServerUserSessionGenerationRow> UserGenerations => Set<ServerUserSessionGenerationRow>();
    public DbSet<ServerIdempotencyRow> IdempotencyOutcomes => Set<ServerIdempotencyRow>();
    public DbSet<ServerConfigStateRow> ConfigState => Set<ServerConfigStateRow>();
    public DbSet<ServerImportLeaseRow> ImportLeases => Set<ServerImportLeaseRow>();
    public DbSet<ServerImportAttemptFenceRow> ImportAttemptFences => Set<ServerImportAttemptFenceRow>();
    public DbSet<ServerStagedUploadRow> StagedUploads => Set<ServerStagedUploadRow>();

    internal async Task JoinUnitAsync(AmbientDbScope ambient, TenantOperationScope? tenant, CancellationToken ct)
    {
        // Check both stamps before replacing the connection. A connection swap must never
        // conceal a context that was created for a different operation.
        tenant?.Validate(this);
        await using var lease = ambient.Lease();
        tenant?.Validate(lease.Context);
        var transaction = lease.Context.Database.CurrentTransaction?.GetDbTransaction()
            ?? throw new InvalidOperationException("An active school transaction is required.");
        Database.SetDbConnection(lease.Context.Database.GetDbConnection());
        await Database.UseTransactionAsync(transaction, ct).ConfigureAwait(false);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<ServerSessionRow>(b =>
        {
            b.ToTable("server_sessions");
            b.HasKey(x => x.TokenHash);
            b.Property(x => x.TokenHash).HasColumnName("token_hash").HasMaxLength(64);
            b.Property(x => x.UserId).HasColumnName("user_id");
            b.Property(x => x.UserName).HasColumnName("user_name");
            b.Property(x => x.Email).HasColumnName("email");
            b.Property(x => x.Role).HasColumnName("role");
            b.Property(x => x.AllowedCyclesJson).HasColumnName("allowed_cycles_json");
            b.Property(x => x.LoginGeneration).HasColumnName("login_generation");
            b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
            b.Property(x => x.AbsoluteExpiresAtUtc).HasColumnName("absolute_expires_at_utc");
            b.Property(x => x.SlidingExpiresAtUtc).HasColumnName("sliding_expires_at_utc");
            b.Property(x => x.TenantId).HasColumnName("tenant_id");
            b.Property(x => x.AccessGeneration).HasColumnName("access_generation");
            b.HasIndex(x => x.UserId).HasDatabaseName("ix_server_sessions_user_id");
        });

        modelBuilder.Entity<ServerPasswordChangeReferenceRow>(b =>
        {
            b.ToTable("server_password_change_references");
            b.HasKey(x => x.ReferenceHash);
            b.Property(x => x.ReferenceHash).HasColumnName("reference_hash").HasMaxLength(64);
            b.Property(x => x.TenantId).HasColumnName("tenant_id");
            b.Property(x => x.UserId).HasColumnName("user_id");
            b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
            b.Property(x => x.ExpiresAtUtc).HasColumnName("expires_at_utc");
            b.Property(x => x.ConsumedAtUtc).HasColumnName("consumed_at_utc");
        });

        modelBuilder.Entity<ServerUserSessionGenerationRow>(b =>
        {
            b.ToTable("server_user_session_generations");
            b.HasKey(x => x.UserId);
            b.Property(x => x.UserId).HasColumnName("user_id").ValueGeneratedNever();
            b.Property(x => x.LatestGeneration).HasColumnName("latest_generation");
            b.Property(x => x.MinValidGeneration).HasColumnName("min_valid_generation");
            b.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
        });

        modelBuilder.Entity<ServerIdempotencyRow>(b =>
        {
            b.ToTable("server_idempotency_outcomes");
            b.HasKey(x => new { x.UserId, x.RouteKey, x.OperationId });
            b.Property(x => x.UserId).HasColumnName("user_id");
            b.Property(x => x.RouteKey).HasColumnName("route_key");
            b.Property(x => x.OperationId).HasColumnName("operation_id");
            b.Property(x => x.RequestHash).HasColumnName("request_hash");
            b.Property(x => x.IsInFlight).HasColumnName("is_in_flight");
            b.Property(x => x.StatusCode).HasColumnName("status_code");
            b.Property(x => x.ContentType).HasColumnName("content_type");
            b.Property(x => x.ResponseBodyJson).HasColumnName("response_body_json");
            b.Property(x => x.RecordedAtUtc).HasColumnName("recorded_at_utc");
        });

        modelBuilder.Entity<ServerConfigStateRow>(b =>
        {
            b.ToTable("server_config_state");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
            b.Property(x => x.Version).HasColumnName("version");
            b.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
        });

        modelBuilder.Entity<ServerImportLeaseRow>(b =>
        {
            b.ToTable("server_import_leases");
            b.HasKey(x => x.LeaseId);
            b.Property(x => x.LeaseId).HasColumnName("lease_id");
            b.Property(x => x.AttemptId).HasColumnName("attempt_id");
            b.Property(x => x.FencingToken).HasColumnName("fencing_token");
            b.Property(x => x.ActorUserId).HasColumnName("actor_user_id");
            b.Property(x => x.CycleCode).HasColumnName("cycle_code");
            b.Property(x => x.SchoolYear).HasColumnName("school_year");
            b.Property(x => x.TargetKind).HasColumnName("target_kind");
            b.Property(x => x.Status).HasColumnName("status");
            b.Property(x => x.AcquiredAtUtc).HasColumnName("acquired_at_utc");
            b.Property(x => x.LastHeartbeatAtUtc).HasColumnName("last_heartbeat_at_utc");
            b.Property(x => x.ExpiresAtUtc).HasColumnName("expires_at_utc");
            b.Property(x => x.ReleasedAtUtc).HasColumnName("released_at_utc");
            b.HasIndex(x => new { x.AttemptId, x.Status }).HasDatabaseName("ix_server_import_leases_attempt_status");
        });

        modelBuilder.Entity<ServerImportAttemptFenceRow>(b =>
        {
            b.ToTable("server_import_attempt_fences");
            b.HasKey(x => x.AttemptId);
            b.Property(x => x.AttemptId).HasColumnName("attempt_id").ValueGeneratedNever();
            b.Property(x => x.HighestFencingToken).HasColumnName("highest_fencing_token");
            b.Property(x => x.MarkedInterrupted).HasColumnName("marked_interrupted");
            b.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
        });

        modelBuilder.Entity<ServerStagedUploadRow>(b =>
        {
            b.ToTable("server_staged_uploads");
            b.HasKey(x => x.UploadId);
            b.Property(x => x.UploadId).HasColumnName("upload_id");
            b.Property(x => x.ActorUserId).HasColumnName("actor_user_id");
            b.Property(x => x.SessionTokenHash).HasColumnName("session_token_hash");
            b.Property(x => x.CycleCode).HasColumnName("cycle_code");
            b.Property(x => x.SchoolYear).HasColumnName("school_year");
            b.Property(x => x.TargetKind).HasColumnName("target_kind");
            b.Property(x => x.OriginalFileName).HasColumnName("original_file_name");
            b.Property(x => x.ContentSha256).HasColumnName("content_sha256");
            b.Property(x => x.SizeBytes).HasColumnName("size_bytes");
            b.Property(x => x.StorageRelativePath).HasColumnName("storage_relative_path");
            b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
            b.Property(x => x.ExpiresAtUtc).HasColumnName("expires_at_utc");
            b.Property(x => x.Consumed).HasColumnName("consumed");
            b.HasIndex(x => new { x.ActorUserId, x.SessionTokenHash }).HasDatabaseName("ix_server_staged_uploads_actor_session");
        });
    }

    /// <summary>
    /// Idempotently creates the server operational tables on both PostgreSQL and SQLite
    /// without conflicting with <see cref="Pencil2.Infrastructure.Data.Pencil2DbContext"/> tables.
    /// </summary>
    public async Task EnsureOperationalSchemaAsync(CancellationToken ct = default)
    {
        bool isPostgres = Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true;
        string boolType = isPostgres ? "BOOLEAN" : "INTEGER";
        string falseLit = isPostgres ? "FALSE" : "0";
        string tenantIdType = isPostgres ? "UUID" : "TEXT";

        string[] statements =
        [
            $"""
            CREATE TABLE IF NOT EXISTS server_sessions (
                token_hash TEXT PRIMARY KEY,
                user_id BIGINT NOT NULL,
                user_name TEXT NOT NULL,
                email TEXT NULL,
                role TEXT NOT NULL,
                allowed_cycles_json TEXT NOT NULL,
                login_generation BIGINT NOT NULL,
                created_at_utc TEXT NOT NULL,
                absolute_expires_at_utc TEXT NOT NULL,
                sliding_expires_at_utc TEXT NOT NULL,
                tenant_id {tenantIdType} NULL,
                access_generation BIGINT NULL
            )
            """,
            $"""
            CREATE TABLE IF NOT EXISTS server_password_change_references (
                reference_hash TEXT PRIMARY KEY,
                tenant_id {tenantIdType} NOT NULL,
                user_id BIGINT NOT NULL,
                created_at_utc TEXT NOT NULL,
                expires_at_utc TEXT NOT NULL,
                consumed_at_utc TEXT NULL
            )
            """,
            "CREATE INDEX IF NOT EXISTS ix_server_sessions_user_id ON server_sessions (user_id)",
            """
            CREATE TABLE IF NOT EXISTS server_user_session_generations (
                user_id BIGINT PRIMARY KEY,
                latest_generation BIGINT NOT NULL,
                min_valid_generation BIGINT NOT NULL,
                updated_at_utc TEXT NOT NULL
            )
            """,
            $"""
            CREATE TABLE IF NOT EXISTS server_idempotency_outcomes (
                user_id BIGINT NOT NULL,
                route_key TEXT NOT NULL,
                operation_id TEXT NOT NULL,
                request_hash TEXT NOT NULL,
                is_in_flight {boolType} NOT NULL DEFAULT {falseLit},
                status_code INTEGER NOT NULL,
                content_type TEXT NOT NULL,
                response_body_json TEXT NOT NULL,
                recorded_at_utc TEXT NOT NULL,
                PRIMARY KEY (user_id, route_key, operation_id)
            )
            """,
            """
            CREATE TABLE IF NOT EXISTS server_config_state (
                id INTEGER PRIMARY KEY,
                version BIGINT NOT NULL,
                updated_at_utc TEXT NOT NULL
            )
            """,
            """
            CREATE TABLE IF NOT EXISTS server_import_leases (
                lease_id TEXT PRIMARY KEY,
                attempt_id BIGINT NOT NULL,
                fencing_token BIGINT NOT NULL,
                actor_user_id BIGINT NOT NULL,
                cycle_code TEXT NOT NULL,
                school_year TEXT NOT NULL,
                target_kind TEXT NOT NULL,
                status TEXT NOT NULL,
                acquired_at_utc TEXT NOT NULL,
                last_heartbeat_at_utc TEXT NOT NULL,
                expires_at_utc TEXT NOT NULL,
                released_at_utc TEXT NULL
            )
            """,
            "CREATE INDEX IF NOT EXISTS ix_server_import_leases_attempt_status ON server_import_leases (attempt_id, status)",
            $"""
            CREATE TABLE IF NOT EXISTS server_import_attempt_fences (
                attempt_id BIGINT PRIMARY KEY,
                highest_fencing_token BIGINT NOT NULL,
                marked_interrupted {boolType} NOT NULL DEFAULT {falseLit},
                updated_at_utc TEXT NOT NULL
            )
            """,
            $"""
            CREATE TABLE IF NOT EXISTS server_staged_uploads (
                upload_id TEXT PRIMARY KEY,
                actor_user_id BIGINT NOT NULL,
                session_token_hash TEXT NOT NULL,
                cycle_code TEXT NOT NULL,
                school_year TEXT NOT NULL,
                target_kind TEXT NOT NULL,
                original_file_name TEXT NOT NULL,
                content_sha256 TEXT NOT NULL,
                size_bytes BIGINT NOT NULL,
                storage_relative_path TEXT NOT NULL,
                created_at_utc TEXT NOT NULL,
                expires_at_utc TEXT NOT NULL,
                consumed {boolType} NOT NULL DEFAULT {falseLit}
            )
            """,
            "CREATE INDEX IF NOT EXISTS ix_server_staged_uploads_actor_session ON server_staged_uploads (actor_user_id, session_token_hash)",
        ];

        foreach (string sql in statements)
        {
            await Database.ExecuteSqlRawAsync(sql, ct).ConfigureAwait(false);
        }

        // Tables created before the tenant binding existed keep working: add the
        // nullable columns in place (PostgreSQL-native syntax, SQLite via a
        // duplicate-column tolerant ALTER).
        if (isPostgres)
        {
            await Database.ExecuteSqlRawAsync(
                "ALTER TABLE server_sessions ADD COLUMN IF NOT EXISTS tenant_id UUID NULL", ct).ConfigureAwait(false);
            await Database.ExecuteSqlRawAsync(
                "ALTER TABLE server_sessions ADD COLUMN IF NOT EXISTS access_generation BIGINT NULL", ct).ConfigureAwait(false);
        }
        else
        {
            await AddColumnIfMissingAsync("ALTER TABLE server_sessions ADD COLUMN tenant_id TEXT NULL", ct).ConfigureAwait(false);
            await AddColumnIfMissingAsync("ALTER TABLE server_sessions ADD COLUMN access_generation BIGINT NULL", ct).ConfigureAwait(false);
        }
    }

    private async Task AddColumnIfMissingAsync(string sql, CancellationToken ct)
    {
        try
        {
            await Database.ExecuteSqlRawAsync(sql, ct).ConfigureAwait(false);
        }
        catch (DbException ex) when (ex.Message.Contains("duplicate column", StringComparison.OrdinalIgnoreCase))
        {
            // Column already present on a database created by a newer schema path.
        }
    }
}
