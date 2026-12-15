using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Migrator.Schools.Invitations;

/// <summary>
/// Tenant-bound attestation proving that an <c>AwaitingActivation</c> school
/// database was verified empty of user accounts, academic records, and prior
/// activation markers for one specific <c>(TenantId, LoginCodeNormalized, DatabaseName)</c>.
/// Verified inside the activation <c>Serializable</c> transaction; an absent,
/// expired, forged, or foreign-tenant proof prevents creating the first account.
/// </summary>
public sealed record SchoolDatabaseEmptinessProof(
    Guid TenantId,
    string LoginCodeNormalized,
    string DatabaseName,
    DateTimeOffset VerifiedAtUtc,
    string ProofMacHex)
{
    public override string ToString() =>
        $"SchoolDatabaseEmptinessProof(TenantId={TenantId:D}, LoginCode={LoginCodeNormalized}, DatabaseName={DatabaseName}, VerifiedAtUtc={VerifiedAtUtc:O})";
}

/// <summary>
/// Ephemeral HMAC-SHA256 authority for issuing and verifying
/// <see cref="SchoolDatabaseEmptinessProof"/> values in memory.
/// </summary>
public sealed class SchoolDatabaseEmptinessProofAuthority
{
    private static readonly TimeSpan MaxProofAge = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan MaxClockSkew = TimeSpan.FromMinutes(1);

    internal static SchoolDatabaseEmptinessProofAuthority ProcessDefault { get; } = new(TimeProvider.System);

    private readonly byte[] _key;
    private readonly TimeProvider _clock;

    public SchoolDatabaseEmptinessProofAuthority(TimeProvider? clock = null)
    {
        _key = RandomNumberGenerator.GetBytes(32);
        _clock = clock ?? TimeProvider.System;
    }

    public SchoolDatabaseEmptinessProof Issue(
        Guid tenantId,
        string loginCodeNormalized,
        string databaseName,
        DateTimeOffset? verifiedAtUtc = null)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId, Guid.Empty);
        ArgumentException.ThrowIfNullOrWhiteSpace(loginCodeNormalized);
        ArgumentException.ThrowIfNullOrWhiteSpace(databaseName);

        DateTimeOffset timestamp = (verifiedAtUtc ?? _clock.GetUtcNow()).ToUniversalTime();
        string code = loginCodeNormalized.Trim();
        string dbName = databaseName.Trim();
        byte[] mac = ComputeMac(tenantId, code, dbName, timestamp);
        string macHex = Convert.ToHexString(mac).ToLowerInvariant();
        return new SchoolDatabaseEmptinessProof(tenantId, code, dbName, timestamp, macHex);
    }

    public bool Verify(
        SchoolDatabaseEmptinessProof? proof,
        Guid expectedTenantId,
        string? actualDatabaseName,
        DateTimeOffset? nowUtc = null)
    {
        if (proof is null
            || expectedTenantId == Guid.Empty
            || proof.TenantId != expectedTenantId
            || string.IsNullOrWhiteSpace(proof.LoginCodeNormalized)
            || string.IsNullOrWhiteSpace(proof.DatabaseName)
            || (actualDatabaseName is not null
                && !string.Equals(proof.DatabaseName, actualDatabaseName, StringComparison.Ordinal)))
        {
            return false;
        }

        if (!IsLowercaseHex64(proof.ProofMacHex))
        {
            return false;
        }

        DateTimeOffset now = (nowUtc ?? _clock.GetUtcNow()).ToUniversalTime();
        DateTimeOffset verifiedAt = proof.VerifiedAtUtc.ToUniversalTime();
        if (verifiedAt > now.Add(MaxClockSkew) || now - verifiedAt > MaxProofAge)
        {
            return false;
        }

        byte[] expectedMac = ComputeMac(
            proof.TenantId, proof.LoginCodeNormalized, proof.DatabaseName, verifiedAt);
        byte[] actualMac = Convert.FromHexString(proof.ProofMacHex);
        return CryptographicOperations.FixedTimeEquals(expectedMac, actualMac);
    }

    private byte[] ComputeMac(
        Guid tenantId, string loginCodeNormalized, string databaseName, DateTimeOffset verifiedAtUtc)
    {
        string payload = string.Create(
            CultureInfo.InvariantCulture,
            $"v1|{tenantId:N}|{loginCodeNormalized}|{databaseName}|{verifiedAtUtc.UtcTicks}");
        return HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(payload));
    }

    private static bool IsLowercaseHex64(string? hex)
    {
        if (hex is null || hex.Length != 64)
        {
            return false;
        }

        foreach (char c in hex)
        {
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>
/// Issues and verifies tenant-bound <see cref="SchoolDatabaseEmptinessProof"/>
/// values for the migrator activation path, checking database emptiness both
/// before and inside the activation <c>Serializable</c> transaction.
/// </summary>
public static class SchoolDatabaseEmptinessVerifier
{
    public static async Task<SchoolDatabaseEmptinessProof?> VerifyAndIssueProofAsync(
        IDbContextFactory<Pencil2DbContext> schoolFactory,
        Guid tenantId,
        string loginCodeNormalized,
        SchoolDatabaseEmptinessProofAuthority? authority = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(schoolFactory);
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId, Guid.Empty);
        ArgumentException.ThrowIfNullOrWhiteSpace(loginCodeNormalized);

        SchoolDatabaseEmptinessProofAuthority effectiveAuthority =
            authority ?? SchoolDatabaseEmptinessProofAuthority.ProcessDefault;

        await using Pencil2DbContext db = await schoolFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await using IDbContextTransaction tx = await db.Database
            .BeginTransactionAsync(IsolationLevel.RepeatableRead, ct)
            .ConfigureAwait(false);

        string databaseName = await ResolveDatabaseNameAsync(db, tenantId, ct).ConfigureAwait(false);
        bool empty = await IsDatabaseIdentifiableAndEmptyAsync(db, tenantId, databaseName, ct).ConfigureAwait(false);
        await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);

        return empty
            ? effectiveAuthority.Issue(tenantId, loginCodeNormalized, databaseName)
            : null;
    }

    internal static async Task<bool> VerifyProofAndEmptinessInTransactionAsync(
        Pencil2DbContext db,
        Guid expectedTenantId,
        SchoolDatabaseEmptinessProof? proof,
        SchoolDatabaseEmptinessProofAuthority authority,
        CancellationToken ct)
    {
        if (proof is null)
        {
            return false;
        }

        string? actualDatabaseName = null;
        if (db.Database.IsNpgsql())
        {
            List<string> dbNames = await db.Database
                .SqlQuery<string>($"SELECT current_database() AS \"Value\"")
                .ToListAsync(ct)
                .ConfigureAwait(false);
            if (dbNames.Count != 1 || string.IsNullOrWhiteSpace(dbNames[0]))
            {
                return false;
            }

            actualDatabaseName = dbNames[0];
        }

        if (!authority.Verify(proof, expectedTenantId, actualDatabaseName))
        {
            return false;
        }

        return await IsDatabaseIdentifiableAndEmptyAsync(db, expectedTenantId, proof.DatabaseName, ct)
            .ConfigureAwait(false);
    }

    internal static async Task<bool> IsDatabaseIdentifiableAndEmptyAsync(
        Pencil2DbContext db,
        Guid expectedTenantId,
        string expectedDatabaseName,
        CancellationToken ct)
    {
        if (db.Database.IsNpgsql())
        {
            List<string> dbNames = await db.Database
                .SqlQuery<string>($"SELECT current_database() AS \"Value\"")
                .ToListAsync(ct)
                .ConfigureAwait(false);
            if (dbNames.Count != 1
                || !string.Equals(dbNames[0], expectedDatabaseName, StringComparison.Ordinal))
            {
                return false;
            }

            List<string> present = await db.Database
                .SqlQuery<string>($"SELECT COALESCE(to_regclass('school_identity.identity')::text, '') AS \"Value\"")
                .ToListAsync(ct)
                .ConfigureAwait(false);
            if (present.Count == 0 || string.IsNullOrEmpty(present[0]))
            {
                return false;
            }

            List<Guid> ids = await db.Database
                .SqlQuery<Guid>($"SELECT tenant_id AS \"Value\" FROM school_identity.identity LIMIT 2")
                .ToListAsync(ct)
                .ConfigureAwait(false);
            if (ids.Count != 1 || ids[0] != expectedTenantId)
            {
                return false;
            }
        }

        if (await db.Users.IgnoreQueryFilters().AnyAsync(ct).ConfigureAwait(false))
        {
            return false;
        }

        if (await db.Students.IgnoreQueryFilters().AnyAsync(ct).ConfigureAwait(false)
            || await db.StudentFiles.IgnoreQueryFilters().AnyAsync(ct).ConfigureAwait(false)
            || await db.Teachers.IgnoreQueryFilters().AnyAsync(ct).ConfigureAwait(false)
            || await db.Sections.IgnoreQueryFilters().AnyAsync(ct).ConfigureAwait(false)
            || await db.Grades.IgnoreQueryFilters().AnyAsync(ct).ConfigureAwait(false)
            || await db.Absences.IgnoreQueryFilters().AnyAsync(ct).ConfigureAwait(false)
            || await db.AbsenceDays.IgnoreQueryFilters().AnyAsync(ct).ConfigureAwait(false)
            || await db.ClassSessionStatuses.IgnoreQueryFilters().AnyAsync(ct).ConfigureAwait(false)
            || await db.GradeImportBatches.IgnoreQueryFilters().AnyAsync(ct).ConfigureAwait(false)
            || await db.ImportBatches.IgnoreQueryFilters().AnyAsync(ct).ConfigureAwait(false)
            || await db.TimetableData.IgnoreQueryFilters().AnyAsync(ct).ConfigureAwait(false))
        {
            return false;
        }

        bool hasPriorMarkers = await db.Settings.AsNoTracking()
            .AnyAsync(
                s => s.Key.StartsWith("first_directeur.") || s.Key.StartsWith("first_setup.progress"),
                ct)
            .ConfigureAwait(false);
        return !hasPriorMarkers;
    }

    private static async Task<string> ResolveDatabaseNameAsync(
        Pencil2DbContext db, Guid tenantId, CancellationToken ct)
    {
        if (db.Database.IsNpgsql())
        {
            List<string> dbNames = await db.Database
                .SqlQuery<string>($"SELECT current_database() AS \"Value\"")
                .ToListAsync(ct)
                .ConfigureAwait(false);
            if (dbNames.Count == 1 && !string.IsNullOrWhiteSpace(dbNames[0]))
            {
                return dbNames[0];
            }
        }

        return $"sqlite_{tenantId:N}";
    }
}
