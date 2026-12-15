using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Server.Tenancy.Invitations;

/// <summary>
/// Tenant-bound attestation proving that an <c>AwaitingActivation</c> school
/// database was verified empty of user accounts, academic records, and prior
/// activation markers for one specific <c>(TenantId, LoginCodeNormalized, DatabaseName)</c>.
/// Verified inside the activation <c>Serializable</c> transaction; an absent,
/// expired, forged, or foreign-tenant proof prevents creating the first account.
/// </summary>
public sealed record InvitationEmptinessProof(
    Guid TenantId,
    string LoginCodeNormalized,
    string DatabaseName,
    DateTimeOffset VerifiedAtUtc,
    string ProofMacHex)
{
    public override string ToString() =>
        $"InvitationEmptinessProof(TenantId={TenantId:D}, LoginCode={LoginCodeNormalized}, DatabaseName={DatabaseName}, VerifiedAtUtc={VerifiedAtUtc:O})";
}

/// <summary>Context passed to an <see cref="ISchoolDatabaseEmptinessProofProvider"/>.</summary>
public sealed record InvitationEmptinessVerificationContext(
    Guid TenantId,
    string LoginCodeNormalized,
    string TenantStatus,
    string DatabaseName,
    IDbContextFactory<Pencil2DbContext> SchoolFactory);

/// <summary>Produces a tenant-bound <see cref="InvitationEmptinessProof"/> for an empty school database.</summary>
public interface ISchoolDatabaseEmptinessProofProvider
{
    Task<InvitationEmptinessProof?> VerifyEmptyAsync(
        InvitationEmptinessVerificationContext context, CancellationToken ct);
}

/// <summary>
/// Ephemeral per-host HMAC-SHA256 authority for issuing and verifying
/// <see cref="InvitationEmptinessProof"/> values. Keys live in memory only for
/// the lifetime of the host instance so a caller cannot forge a proof or reuse
/// one across tenants or databases.
/// </summary>
public sealed class InvitationEmptinessProofAuthority
{
    private static readonly TimeSpan MaxProofAge = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan MaxClockSkew = TimeSpan.FromMinutes(1);

    internal static InvitationEmptinessProofAuthority ProcessDefault { get; } = new(TimeProvider.System);

    private readonly byte[] _key;
    private readonly TimeProvider _clock;

    public InvitationEmptinessProofAuthority(TimeProvider? clock = null)
    {
        _key = RandomNumberGenerator.GetBytes(32);
        _clock = clock ?? TimeProvider.System;
    }

    public InvitationEmptinessProof Issue(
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
        return new InvitationEmptinessProof(tenantId, code, dbName, timestamp, macHex);
    }

    public bool Verify(
        InvitationEmptinessProof? proof,
        Guid expectedTenantId,
        string expectedLoginCodeNormalized,
        string? actualDatabaseName,
        DateTimeOffset? nowUtc = null)
    {
        if (proof is null
            || expectedTenantId == Guid.Empty
            || proof.TenantId != expectedTenantId
            || string.IsNullOrWhiteSpace(expectedLoginCodeNormalized)
            || !string.Equals(proof.LoginCodeNormalized, expectedLoginCodeNormalized, StringComparison.Ordinal)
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
/// Live server emptiness verifier: confirms the tenant is still
/// <c>AwaitingActivation</c>, opens the resolved school database in a read-only
/// repeatable-read transaction, confirms <c>current_database()</c> and
/// <c>school_identity.identity</c>, confirms zero users, zero school/academic
/// rows across all operational tables, and zero prior activation markers, then
/// issues a signed tenant-bound <see cref="InvitationEmptinessProof"/>.
/// </summary>
public sealed class LiveSchoolDatabaseEmptinessProofProvider(
    InvitationEmptinessProofAuthority authority,
    TimeProvider? clock = null) : ISchoolDatabaseEmptinessProofProvider
{
    private readonly InvitationEmptinessProofAuthority _authority =
        authority ?? throw new ArgumentNullException(nameof(authority));
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public async Task<InvitationEmptinessProof?> VerifyEmptyAsync(
        InvitationEmptinessVerificationContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!string.Equals(context.TenantStatus, "AwaitingActivation", StringComparison.Ordinal)
            || context.TenantId == Guid.Empty
            || string.IsNullOrWhiteSpace(context.LoginCodeNormalized)
            || string.IsNullOrWhiteSpace(context.DatabaseName))
        {
            return null;
        }

        try
        {
            await using Pencil2DbContext db =
                await context.SchoolFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            await using IDbContextTransaction tx = await db.Database
                .BeginTransactionAsync(IsolationLevel.RepeatableRead, ct)
                .ConfigureAwait(false);

            bool matches = await SchoolDatabaseEmptinessInTxVerifier.IsDatabaseIdentifiableAndEmptyAsync(
                db, context.TenantId, context.DatabaseName, ct).ConfigureAwait(false);
            await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);

            return matches
                ? _authority.Issue(
                    context.TenantId,
                    context.LoginCodeNormalized,
                    context.DatabaseName,
                    _clock.GetUtcNow().ToUniversalTime())
                : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }
    }
}

/// <summary>
/// In-transaction verification shared by the live proof provider and
/// <see cref="InvitationActivationPortAdapter"/> inside its <c>Serializable</c>
/// account-creation transaction.
/// </summary>
internal static class SchoolDatabaseEmptinessInTxVerifier
{
    internal static async Task<bool> VerifyProofAndEmptinessInTransactionAsync(
        Pencil2DbContext db,
        Guid expectedTenantId,
        string expectedLoginCodeNormalized,
        InvitationEmptinessProof? proof,
        InvitationEmptinessProofAuthority authority,
        CancellationToken ct,
        DateTimeOffset? nowUtc = null)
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

        if (!authority.Verify(proof, expectedTenantId, expectedLoginCodeNormalized, actualDatabaseName, nowUtc))
        {
            return false;
        }

        return await IsDatabaseIdentifiableAndEmptyAsync(
            db, expectedTenantId, proof.DatabaseName, ct).ConfigureAwait(false);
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
}
