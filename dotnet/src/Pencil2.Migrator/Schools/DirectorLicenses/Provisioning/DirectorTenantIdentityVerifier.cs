using Npgsql;

namespace Pencil2.Migrator.Schools.DirectorLicenses.Provisioning;

/// <summary>
/// Tenant-database identity proof used by the trusted provisioner before an
/// invitation may be issued. The caller opens the tenant connection itself
/// (with its provisioner-owned credentials, outside HTTP) and this verifier
/// proves, on that live connection, that it is really talking to the
/// expected database carrying the expected fixed tenant identity:
/// <c>current_database()</c> equals the destination name, the
/// <c>school_identity.identity</c> table holds exactly one row for the
/// expected tenant, and a stamped <c>school_code</c> (when the school schema
/// version present carries one) matches the approved request code. Any
/// mismatch — including a missing identity table — is a plain
/// <c>false</c> (fail-closed); infrastructure errors propagate.
/// </summary>
public static class DirectorTenantIdentityVerifier
{
    public static async Task<bool> VerifyAsync(
        NpgsqlConnection tenantConnection,
        Guid tenantId,
        string databaseName,
        string? schoolCode = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(tenantConnection);
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId, Guid.Empty);
        ArgumentException.ThrowIfNullOrWhiteSpace(databaseName);
        if (tenantConnection.State != System.Data.ConnectionState.Open)
        {
            throw new ArgumentException("The tenant connection must already be open.", nameof(tenantConnection));
        }

        string? currentDatabase = await ScalarStringAsync(
            tenantConnection, "SELECT current_database()", ct).ConfigureAwait(false);
        if (!string.Equals(currentDatabase?.Trim(), databaseName.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string? identityTable = await ScalarStringAsync(
            tenantConnection, "SELECT to_regclass('school_identity.identity')::text", ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(identityTable))
        {
            return false;
        }

        await using (var identity = new NpgsqlCommand(
            "SELECT tenant_id FROM school_identity.identity LIMIT 2", tenantConnection))
        {
            await using NpgsqlDataReader reader = await identity.ExecuteReaderAsync(ct).ConfigureAwait(false);
            Guid? onlyTenant = null;
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                if (onlyTenant is not null || reader.IsDBNull(0) || reader.GetGuid(0) != tenantId)
                {
                    return false;
                }

                onlyTenant = reader.GetGuid(0);
            }

            if (onlyTenant is null)
            {
                return false;
            }
        }

        if (!string.IsNullOrWhiteSpace(schoolCode))
        {
            string? schoolIdentityTable = await ScalarStringAsync(
                tenantConnection, "SELECT to_regclass('public.school_identity')::text", ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(schoolIdentityTable))
            {
                await using var stamp = new NpgsqlCommand("""
                    SELECT value FROM public.school_identity WHERE key = 'school_code' LIMIT 2
                    """, tenantConnection);
                await using NpgsqlDataReader reader = await stamp.ExecuteReaderAsync(ct).ConfigureAwait(false);
                int rows = 0;
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    rows++;
                    string? stamped = reader.IsDBNull(0) ? null : reader.GetString(0);
                    if (!string.Equals(stamped?.Trim(), schoolCode.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }
                }

                if (rows > 1)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static async Task<string?> ScalarStringAsync(
        NpgsqlConnection connection, string sql, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        object? scalar = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return scalar as string;
    }
}
