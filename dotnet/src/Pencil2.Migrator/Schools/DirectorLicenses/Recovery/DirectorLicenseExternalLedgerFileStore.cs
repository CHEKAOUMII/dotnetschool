using System.Text;
using Pencil2.Infrastructure.DirectorLicensing;

namespace Pencil2.Migrator.Schools.DirectorLicenses.Recovery;

/// <summary>
/// Result of loading and verifying an on-disk signed external revocation/purge
/// ledger (<c>&lt;path&gt;</c> + OpenSSL-compatible detached <c>&lt;path&gt;.sig</c>
/// verified with a PEM public key). Fails closed on missing files, invalid
/// signatures, sequence gaps, broken chains, or malformed entries.
/// </summary>
public sealed record DirectorLicenseExternalLedgerLoadResult(
    DirectorLicenseExternalLedgerVerification Verification,
    IReadOnlyList<DirectorLicenseExternalLedgerEntry>? Entries)
{
    public bool IsValid => Verification.IsValid && Entries is not null;
}

/// <summary>
/// File-backed, OpenSSL-compatible detached-signature store for
/// <see cref="DirectorLicenseExternalLedger"/> (contracts §9, A2).
/// Signatures use raw SHA-256 PKCS#1 v1.5 (RSA) or RFC-3279 DER (ECDSA),
/// matching <c>openssl dgst -sha256 -sign / -verify</c> byte-for-byte.
/// Delegates locking, crash recovery, and durable pair publication to
/// <see cref="SignedExternalLedgerFilePublication"/>.
/// </summary>
public static class DirectorLicenseExternalLedgerFileStore
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static string SignaturePathFor(string ledgerPath) =>
        SignedExternalLedgerFilePublication.SignaturePathFor(ledgerPath);

    /// <summary>
    /// Loads and verifies the signed JSONL ledger at <paramref name="ledgerPath"/>
    /// against <paramref name="publicKeyPemPath"/> and its detached <c>.sig</c>
    /// file. Never trusts unauthenticated or partially written contents.
    /// </summary>
    public static DirectorLicenseExternalLedgerLoadResult LoadAndVerify(
        string ledgerPath,
        string publicKeyPemPath,
        byte[]? hmacAuthenticationKey = null)
    {
        if (!SignedExternalLedgerFilePublication.TryReadAndVerify(
                ledgerPath, publicKeyPemPath, out byte[] ledgerBytes, out string? errorCode))
        {
            return Failed(errorCode ?? DirectorLicenseRecoveryBlockers.ExternalLedgerSignatureInvalid);
        }

        if (!TryImportBytes(ledgerBytes, hmacAuthenticationKey, out DirectorLicenseExternalLedger? imported, out IReadOnlyList<string> blockers))
        {
            return new DirectorLicenseExternalLedgerLoadResult(
                new DirectorLicenseExternalLedgerVerification(
                    IsValid: false,
                    Blockers: blockers,
                    LastSequence: 0,
                    LastFingerprint: DirectorLicenseExternalLedger.GenesisFingerprint),
                Entries: null);
        }

        DirectorLicenseExternalLedgerVerification verification =
            DirectorLicenseExternalLedger.Verify(imported!.Entries, hmacAuthenticationKey);
        return new DirectorLicenseExternalLedgerLoadResult(verification, imported.Entries);
    }

    /// <summary>
    /// Appends <paramref name="requests"/> idempotently (by EventId) to
    /// <paramref name="ledgerPath"/> and writes an updated OpenSSL-compatible
    /// detached signature at <c>&lt;ledgerPath&gt;.sig</c> atomically. If the
    /// ledger file already exists, it must first verify cleanly against
    /// <paramref name="publicKeyPemPath"/> (or recover from an interrupted
    /// publication); tampered files are never overwritten.
    /// </summary>
    public static DirectorLicenseExternalLedger AppendAndSignAtomic(
        string ledgerPath,
        string privateKeyPemPath,
        string publicKeyPemPath,
        IEnumerable<DirectorLicenseExternalLedgerAppendRequest> requests,
        byte[]? hmacAuthenticationKey = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ledgerPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(privateKeyPemPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(publicKeyPemPath);
        ArgumentNullException.ThrowIfNull(requests);

        List<DirectorLicenseExternalLedgerAppendRequest> requestList = requests as List<DirectorLicenseExternalLedgerAppendRequest>
            ?? requests.ToList();

        (DirectorLicenseExternalLedger Ledger, int Added) result =
            SignedExternalLedgerFilePublication.PublishWithLock<(DirectorLicenseExternalLedger Ledger, int Added)>(
                ledgerPath,
                privateKeyPemPath,
                publicKeyPemPath,
                verifyLedgerContent: bytes => TryImportBytes(bytes, hmacAuthenticationKey, out _, out _),
                prepare: existingBytes =>
                {
                    DirectorLicenseExternalLedger ledger;
                    if (existingBytes is not null)
                    {
                        if (!TryImportBytes(existingBytes, hmacAuthenticationKey, out DirectorLicenseExternalLedger? existing, out IReadOnlyList<string> blockers))
                        {
                            throw new InvalidDataException(
                                "Existing external ledger failed verification ("
                                + string.Join(",", blockers)
                                + "); refusing to append.");
                        }

                        ledger = new DirectorLicenseExternalLedger(hmacAuthenticationKey);
                        foreach (DirectorLicenseExternalLedgerEntry entry in existing!.Entries)
                        {
                            ledger.Append(new DirectorLicenseExternalLedgerAppendRequest(
                                entry.EventId,
                                entry.Kind,
                                entry.TenantId,
                                entry.Generation,
                                entry.ArchiveId,
                                entry.OccurredAtUtc,
                                entry.CutoffAtUtc,
                                entry.PurgeAtUtc,
                                entry.ArchiveGeneration,
                                entry.AccessGeneration));
                        }
                    }
                    else
                    {
                        ledger = new DirectorLicenseExternalLedger(hmacAuthenticationKey);
                    }

                    long beforeCount = ledger.LastSequence;
                    foreach (DirectorLicenseExternalLedgerAppendRequest request in requestList)
                    {
                        ledger.Append(request);
                    }

                    int added = checked((int)(ledger.LastSequence - beforeCount));
                    return (ledger, added);
                },
                serialize: prepared =>
                {
                    IReadOnlyList<string> lines = prepared.Ledger.ExportLines();
                    string serialized = lines.Count == 0
                        ? string.Empty
                        : string.Join('\n', lines) + "\n";
                    return (Utf8NoBom.GetBytes(serialized), prepared.Added > 0);
                });

        return result.Ledger;
    }

    public static byte[] SignBytes(byte[] data, string privateKeyPem) =>
        SignedExternalLedgerFilePublication.SignBytes(data, privateKeyPem);

    public static bool TryVerifySignature(
        byte[] data,
        byte[] signature,
        string publicKeyPem,
        out string? keyErrorBlocker) =>
        SignedExternalLedgerFilePublication.TryVerifySignature(data, signature, publicKeyPem, out keyErrorBlocker);

    private static bool TryImportBytes(
        byte[] ledgerBytes,
        byte[]? hmacAuthenticationKey,
        out DirectorLicenseExternalLedger? imported,
        out IReadOnlyList<string> blockers)
    {
        imported = null;
        string content;
        try
        {
            content = Utf8NoBom.GetString(ledgerBytes);
        }
        catch (DecoderFallbackException)
        {
            blockers = [DirectorLicenseRecoveryBlockers.ExternalLedgerMalformedEntry];
            return false;
        }

        string[] lines = content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        try
        {
            imported = DirectorLicenseExternalLedger.ImportLines(lines, hmacAuthenticationKey);
            blockers = [];
            return true;
        }
        catch (InvalidDataException ex)
        {
            var found = new List<string>();
            foreach (string known in new[]
            {
                DirectorLicenseRecoveryBlockers.ExternalLedgerSequenceGap,
                DirectorLicenseRecoveryBlockers.ExternalLedgerFingerprintMismatch,
                DirectorLicenseRecoveryBlockers.ExternalLedgerAuthenticationFailed,
                DirectorLicenseRecoveryBlockers.ExternalLedgerDuplicateEvent,
                DirectorLicenseRecoveryBlockers.ExternalLedgerPurgeDeadlineMismatch,
                DirectorLicenseRecoveryBlockers.ExternalLedgerMalformedEntry,
            })
            {
                if (ex.Message.Contains(known, StringComparison.Ordinal))
                {
                    found.Add(known);
                }
            }

            if (found.Count == 0)
            {
                found.Add(DirectorLicenseRecoveryBlockers.ExternalLedgerMalformedEntry);
            }

            blockers = found;
            return false;
        }
    }

    private static DirectorLicenseExternalLedgerLoadResult Failed(string blocker) =>
        new(
            new DirectorLicenseExternalLedgerVerification(
                IsValid: false,
                Blockers: [blocker],
                LastSequence: 0,
                LastFingerprint: DirectorLicenseExternalLedger.GenesisFingerprint),
            Entries: null);
}
