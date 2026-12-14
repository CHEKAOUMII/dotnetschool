using System.Runtime.CompilerServices;
using Xunit;

namespace Pencil2.Migrator.Tests;

/// <summary>
/// Wave-8 track 6 (independent verifier): static contract regressions for
/// the batch-14 invitation registry schema on synthetic text only. Pins
/// fingerprint-only storage, one-outstanding uniqueness, lifetime shape,
/// disabled-by-default posture and store/migration parity. Live database
/// behaviour stays covered by Batch14WiredInvitationTests; this file needs
/// no PostgreSQL and grants no D01-D08 decision.
/// </summary>
public sealed class Wave8InvitationContractTests
{
    private const string MigrationRelative =
        "dotnet/src/Pencil2.Migrator/Schools/Invitations/registry-invitations-migration.sql.txt";
    private const string StoreRelative =
        "dotnet/src/Pencil2.Migrator/Schools/Invitations/RegistryInvitationStore.cs";

    [Fact]
    public void MigrationStoresOnlyFingerprintsWithLifetimeAndUniquenessGuards()
    {
        string sql = ReadRepoFile(MigrationRelative);

        // Fingerprint-only: 64 lowercase hex, never a plaintext token column.
        Assert.Contains("ck_invitations_fingerprint", sql, StringComparison.Ordinal);
        Assert.Contains("token_fingerprint_hex", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("invitation_token text", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("token text", sql, StringComparison.OrdinalIgnoreCase);

        // One outstanding invitation per tenant; lifetime strictly positive.
        Assert.Contains("ux_invitations_one_outstanding_per_tenant", sql, StringComparison.Ordinal);
        Assert.Contains("ck_invitations_lifetime", sql, StringComparison.Ordinal);
        Assert.Contains("expires_at_utc > issued_at_utc", sql, StringComparison.Ordinal);

        // Closed status vocabulary mirrors the isolated candidate.
        Assert.Contains("('Issued', 'Reserved', 'Consumed', 'Revoked', 'Superseded')", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void MigrationHeaderKeepsFeatureDisabledAndLifetimeUnapproved()
    {
        string sql = ReadRepoFile(MigrationRelative);
        string lower = sql.ToLowerInvariant();

        Assert.Contains("disabled by default", lower, StringComparison.Ordinal);
        Assert.Contains("unapproved", lower, StringComparison.Ordinal);
        Assert.DoesNotContain("24-hour value from the multi-school spec section 5.1 is an approved", lower, StringComparison.Ordinal);
    }

    // The store embeds the identical schema body; drift between the .txt
    // proposal and the embedded MigrateAsync SQL must fail loudly here.
    [Fact]
    public void StoreEmbeddedSchemaMatchesMigrationContract()
    {
        string store = ReadRepoFile(StoreRelative);

        Assert.Contains("token_fingerprint_hex", store, StringComparison.Ordinal);
        Assert.Contains("ck_invitations_fingerprint", store, StringComparison.Ordinal);
        Assert.Contains("ux_invitations_one_outstanding_per_tenant", store, StringComparison.Ordinal);
        Assert.Contains("status = 'Issued'", store, StringComparison.Ordinal);
        Assert.Contains("AwaitingActivation", store, StringComparison.Ordinal);
    }

    private static string ReadRepoFile(string relativePath, [CallerFilePath] string callerFile = "")
    {
        DirectoryInfo? dir = new(Path.GetDirectoryName(callerFile) ?? ".");
        for (int depth = 0; depth < 12 && dir is not null; depth++)
        {
            string candidate = Path.Combine(dir.FullName, relativePath);
            if (File.Exists(candidate)
                && Directory.Exists(Path.Combine(dir.FullName, "dotnet"))
                && Directory.Exists(Path.Combine(dir.FullName, "deploy")))
            {
                return File.ReadAllText(candidate);
            }

            dir = dir.Parent;
        }

        throw new FileNotFoundException($"Repo file not found by walking up from the test source: {relativePath}");
    }
}
