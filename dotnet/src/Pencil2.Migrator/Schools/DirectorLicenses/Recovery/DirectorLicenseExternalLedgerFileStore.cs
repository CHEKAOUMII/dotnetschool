using System.Security.Cryptography;
using System.Text;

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
/// </summary>
public static class DirectorLicenseExternalLedgerFileStore
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static string SignaturePathFor(string ledgerPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ledgerPath);
        return ledgerPath + ".sig";
    }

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
        if (string.IsNullOrWhiteSpace(ledgerPath) || !File.Exists(ledgerPath))
        {
            return Failed(DirectorLicenseRecoveryBlockers.ExternalLedgerUnavailable);
        }

        if (string.IsNullOrWhiteSpace(publicKeyPemPath) || !File.Exists(publicKeyPemPath))
        {
            return Failed(DirectorLicenseRecoveryBlockers.ExternalLedgerPublicKeyMissing);
        }

        string signaturePath = SignaturePathFor(ledgerPath);
        if (!File.Exists(signaturePath))
        {
            return Failed(DirectorLicenseRecoveryBlockers.ExternalLedgerSignatureMissing);
        }

        string publicKeyPem;
        byte[] ledgerBytes;
        byte[] signatureBytes;
        try
        {
            publicKeyPem = File.ReadAllText(publicKeyPemPath, Encoding.UTF8);
            ledgerBytes = File.ReadAllBytes(ledgerPath);
            signatureBytes = File.ReadAllBytes(signaturePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Failed(DirectorLicenseRecoveryBlockers.ExternalLedgerUnavailable);
        }

        if (signatureBytes.Length == 0)
        {
            return Failed(DirectorLicenseRecoveryBlockers.ExternalLedgerSignatureMissing);
        }

        if (!TryVerifySignature(ledgerBytes, signatureBytes, publicKeyPem, out string? keyBlocker))
        {
            return Failed(keyBlocker ?? DirectorLicenseRecoveryBlockers.ExternalLedgerSignatureInvalid);
        }

        string content;
        try
        {
            content = Utf8NoBom.GetString(ledgerBytes);
        }
        catch (DecoderFallbackException)
        {
            return Failed(DirectorLicenseRecoveryBlockers.ExternalLedgerMalformedEntry);
        }

        string[] lines = content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        DirectorLicenseExternalLedger imported;
        try
        {
            imported = DirectorLicenseExternalLedger.ImportLines(lines, hmacAuthenticationKey);
        }
        catch (InvalidDataException ex)
        {
            var blockers = new List<string>();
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
                    blockers.Add(known);
                }
            }

            if (blockers.Count == 0)
            {
                blockers.Add(DirectorLicenseRecoveryBlockers.ExternalLedgerMalformedEntry);
            }

            return new DirectorLicenseExternalLedgerLoadResult(
                new DirectorLicenseExternalLedgerVerification(
                    IsValid: false,
                    Blockers: blockers,
                    LastSequence: 0,
                    LastFingerprint: DirectorLicenseExternalLedger.GenesisFingerprint),
                Entries: null);
        }

        DirectorLicenseExternalLedgerVerification verification =
            DirectorLicenseExternalLedger.Verify(imported.Entries, hmacAuthenticationKey);
        return new DirectorLicenseExternalLedgerLoadResult(verification, imported.Entries);
    }

    /// <summary>
    /// Appends <paramref name="requests"/> idempotently (by EventId) to
    /// <paramref name="ledgerPath"/> and writes an updated OpenSSL-compatible
    /// detached signature at <c>&lt;ledgerPath&gt;.sig</c> atomically. If the
    /// ledger file already exists, it must first verify cleanly against
    /// <paramref name="publicKeyPemPath"/>; tampered files are never overwritten.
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

        if (!File.Exists(privateKeyPemPath))
        {
            throw new FileNotFoundException("External ledger private signing key file not found.", privateKeyPemPath);
        }

        if (!File.Exists(publicKeyPemPath))
        {
            throw new FileNotFoundException("External ledger public verification key file not found.", publicKeyPemPath);
        }

        string privateKeyPem = File.ReadAllText(privateKeyPemPath, Encoding.UTF8);
        string publicKeyPem = File.ReadAllText(publicKeyPemPath, Encoding.UTF8);

        DirectorLicenseExternalLedger ledger;
        if (File.Exists(ledgerPath))
        {
            DirectorLicenseExternalLedgerLoadResult existing =
                LoadAndVerify(ledgerPath, publicKeyPemPath, hmacAuthenticationKey);
            if (!existing.IsValid)
            {
                throw new InvalidDataException(
                    "Existing external ledger failed verification ("
                    + string.Join(",", existing.Verification.Blockers)
                    + "); refusing to append.");
            }

            ledger = new DirectorLicenseExternalLedger(hmacAuthenticationKey);
            foreach (DirectorLicenseExternalLedgerEntry entry in existing.Entries!)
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

        foreach (DirectorLicenseExternalLedgerAppendRequest request in requests)
        {
            ledger.Append(request);
        }

        string? directory = Path.GetDirectoryName(Path.GetFullPath(ledgerPath));
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        IReadOnlyList<string> lines = ledger.ExportLines();
        string serialized = lines.Count == 0
            ? string.Empty
            : string.Join('\n', lines) + "\n";
        byte[] payloadBytes = Utf8NoBom.GetBytes(serialized);
        byte[] signatureBytes = SignBytes(payloadBytes, privateKeyPem);

        if (!TryVerifySignature(payloadBytes, signatureBytes, publicKeyPem, out string? verifyError) || verifyError is not null)
        {
            throw new InvalidOperationException("Signing key does not match the configured public verification key.");
        }

        string signaturePath = SignaturePathFor(ledgerPath);
        string tempLedger = ledgerPath + ".tmp." + Guid.NewGuid().ToString("N");
        string tempSig = signaturePath + ".tmp." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(tempLedger, payloadBytes);
            File.WriteAllBytes(tempSig, signatureBytes);
            File.Move(tempLedger, ledgerPath, overwrite: true);
            File.Move(tempSig, signaturePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempLedger))
            {
                File.Delete(tempLedger);
            }

            if (File.Exists(tempSig))
            {
                File.Delete(tempSig);
            }
        }

        return ledger;
    }

    public static byte[] SignBytes(byte[] data, string privateKeyPem)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentException.ThrowIfNullOrWhiteSpace(privateKeyPem);

        try
        {
            using RSA rsa = RSA.Create();
            rsa.ImportFromPem(privateKeyPem);
            return rsa.SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        }
        catch (CryptographicException)
        {
            using ECDsa ecdsa = ECDsa.Create();
            ecdsa.ImportFromPem(privateKeyPem);
            return ecdsa.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        }
    }

    public static bool TryVerifySignature(
        byte[] data,
        byte[] signature,
        string publicKeyPem,
        out string? keyErrorBlocker)
    {
        keyErrorBlocker = null;
        if (string.IsNullOrWhiteSpace(publicKeyPem))
        {
            keyErrorBlocker = DirectorLicenseRecoveryBlockers.ExternalLedgerPublicKeyInvalid;
            return false;
        }

        try
        {
            using RSA rsa = RSA.Create();
            rsa.ImportFromPem(publicKeyPem);
            if (rsa.VerifyData(data, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
            {
                return true;
            }

            keyErrorBlocker = DirectorLicenseRecoveryBlockers.ExternalLedgerSignatureInvalid;
            return false;
        }
        catch (CryptographicException)
        {
            // Try ECDSA below.
        }
        catch (ArgumentException)
        {
            // Try ECDSA below.
        }

        try
        {
            using ECDsa ecdsa = ECDsa.Create();
            ecdsa.ImportFromPem(publicKeyPem);
            if (ecdsa.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))
            {
                return true;
            }

            keyErrorBlocker = DirectorLicenseRecoveryBlockers.ExternalLedgerSignatureInvalid;
            return false;
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException)
        {
            keyErrorBlocker = DirectorLicenseRecoveryBlockers.ExternalLedgerPublicKeyInvalid;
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
