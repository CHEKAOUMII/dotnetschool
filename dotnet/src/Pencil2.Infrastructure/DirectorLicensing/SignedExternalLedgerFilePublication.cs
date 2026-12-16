using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace Pencil2.Infrastructure.DirectorLicensing;

/// <summary>
/// Shared durable, concurrency-safe file publication and verification helper
/// for the OpenSSL-compatible detached-signed external checkpoint ledger
/// (<c>&lt;path&gt;</c> + <c>&lt;path&gt;.sig</c>). Used by both Server and
/// Migrator writers so concurrent operations across threads or processes are
/// serialized and interrupted pair publications recover cleanly while tampering
/// still fails closed.
/// </summary>
public static class SignedExternalLedgerFilePublication
{
    public const string BlockerUnavailable = "external-ledger-unavailable";
    public const string BlockerPublicKeyMissing = "external-ledger-public-key-missing";
    public const string BlockerPublicKeyInvalid = "external-ledger-public-key-invalid";
    public const string BlockerSignatureMissing = "external-ledger-signature-missing";
    public const string BlockerSignatureInvalid = "external-ledger-signature-invalid";
    public const string BlockerMalformedEntry = "external-ledger-malformed-entry";

    private const int ReadRetryAttempts = 5;
    private static readonly TimeSpan LockAcquireTimeout = TimeSpan.FromSeconds(30);
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> ProcessGates = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    public static string SignaturePathFor(string ledgerPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ledgerPath);
        return ledgerPath + ".sig";
    }

    public static bool TryReadAndVerify(
        string ledgerPath,
        string publicKeyPemPath,
        out byte[] ledgerBytes,
        out string? errorCode)
    {
        ledgerBytes = [];
        errorCode = null;

        if (string.IsNullOrWhiteSpace(ledgerPath))
        {
            errorCode = BlockerUnavailable;
            return false;
        }

        if (string.IsNullOrWhiteSpace(publicKeyPemPath) || !File.Exists(publicKeyPemPath))
        {
            errorCode = BlockerPublicKeyMissing;
            return false;
        }

        string signaturePath = SignaturePathFor(ledgerPath);
        if (!File.Exists(ledgerPath) && !File.Exists(signaturePath))
        {
            errorCode = BlockerUnavailable;
            return false;
        }

        string fullLedgerPath = Path.GetFullPath(ledgerPath);
        SemaphoreSlim processGate = GetProcessGate(fullLedgerPath);
        processGate.Wait();
        try
        {
            return TryReadAndVerifyCore(ledgerPath, signaturePath, publicKeyPemPath, out ledgerBytes, out errorCode);
        }
        finally
        {
            processGate.Release();
        }
    }

    public static TResult PublishWithLock<TResult>(
        string ledgerPath,
        string privateKeyPemPath,
        string publicKeyPemPath,
        Func<byte[], bool> verifyLedgerContent,
        Func<byte[]?, TResult> prepare,
        Func<TResult, (byte[] PayloadBytes, bool Changed)> serialize)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ledgerPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(privateKeyPemPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(publicKeyPemPath);
        ArgumentNullException.ThrowIfNull(verifyLedgerContent);
        ArgumentNullException.ThrowIfNull(prepare);
        ArgumentNullException.ThrowIfNull(serialize);

        if (!File.Exists(privateKeyPemPath))
        {
            throw new FileNotFoundException("External ledger private signing key file not found.", privateKeyPemPath);
        }

        if (!File.Exists(publicKeyPemPath))
        {
            throw new FileNotFoundException("External ledger public verification key file not found.", publicKeyPemPath);
        }

        string fullLedgerPath = Path.GetFullPath(ledgerPath);
        string signaturePath = SignaturePathFor(fullLedgerPath);
        string? directory = Path.GetDirectoryName(fullLedgerPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string privateKeyPem = File.ReadAllText(privateKeyPemPath, Encoding.UTF8);
        string publicKeyPem = File.ReadAllText(publicKeyPemPath, Encoding.UTF8);

        SemaphoreSlim processGate = GetProcessGate(fullLedgerPath);
        processGate.Wait();
        try
        {
            using FileStream lockHandle = AcquireFileLock(fullLedgerPath + ".lock");
            RecoverIfInterrupted(fullLedgerPath, signaturePath, publicKeyPem, verifyLedgerContent);

            byte[]? existingLedgerBytes = null;
            byte[]? existingSignatureBytes = null;
            bool liveLedgerExists = File.Exists(fullLedgerPath);
            bool liveSignatureExists = File.Exists(signaturePath);
            if (liveLedgerExists || liveSignatureExists)
            {
                if (!liveLedgerExists)
                {
                    throw new InvalidDataException($"Existing external ledger failed verification ({BlockerUnavailable}).");
                }

                if (!liveSignatureExists)
                {
                    throw new InvalidDataException($"Existing external ledger failed verification ({BlockerSignatureMissing}).");
                }

                existingLedgerBytes = ReadAllBytesShared(fullLedgerPath);
                existingSignatureBytes = ReadAllBytesShared(signaturePath);
                if (existingSignatureBytes.Length == 0)
                {
                    throw new InvalidDataException($"Existing external ledger failed verification ({BlockerSignatureMissing}).");
                }

                if (!TryVerifySignature(existingLedgerBytes, existingSignatureBytes, publicKeyPem, out string? sigBlocker))
                {
                    throw new InvalidDataException(
                        $"Existing external ledger failed verification ({sigBlocker ?? BlockerSignatureInvalid}).");
                }

                if (!verifyLedgerContent(existingLedgerBytes))
                {
                    throw new InvalidDataException($"Existing external ledger failed verification ({BlockerMalformedEntry}).");
                }
            }

            TResult prepared = prepare(existingLedgerBytes);
            (byte[] payloadBytes, bool changed) = serialize(prepared);
            if (!changed && liveLedgerExists && liveSignatureExists)
            {
                return prepared;
            }

            byte[] signatureBytes = SignBytes(payloadBytes, privateKeyPem);
            if (!TryVerifySignature(payloadBytes, signatureBytes, publicKeyPem, out string? verifyError)
                || verifyError is not null)
            {
                throw new InvalidOperationException("Signing key does not match the configured public verification key.");
            }

            if (!verifyLedgerContent(payloadBytes))
            {
                throw new InvalidDataException("Prepared external ledger payload failed content verification before write.");
            }

            CommitPairDurable(
                fullLedgerPath,
                signaturePath,
                existingLedgerBytes,
                existingSignatureBytes,
                payloadBytes,
                signatureBytes);

            return prepared;
        }
        finally
        {
            processGate.Release();
        }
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
            keyErrorBlocker = BlockerPublicKeyInvalid;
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

            keyErrorBlocker = BlockerSignatureInvalid;
            return false;
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException)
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

            keyErrorBlocker = BlockerSignatureInvalid;
            return false;
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException)
        {
            keyErrorBlocker = BlockerPublicKeyInvalid;
            return false;
        }
    }

    private static bool TryReadAndVerifyCore(
        string ledgerPath,
        string signaturePath,
        string publicKeyPemPath,
        out byte[] ledgerBytes,
        out string? errorCode)
    {
        ledgerBytes = [];
        errorCode = null;

        for (int attempt = 0; attempt < ReadRetryAttempts; attempt++)
        {
            try
            {
                if (!File.Exists(ledgerPath))
                {
                    errorCode = BlockerUnavailable;
                }
                else if (!File.Exists(signaturePath))
                {
                    errorCode = BlockerSignatureMissing;
                }
                else
                {
                    string publicKeyPem = File.ReadAllText(publicKeyPemPath, Encoding.UTF8);
                    byte[] data = ReadAllBytesShared(ledgerPath);
                    byte[] signature = ReadAllBytesShared(signaturePath);

                    if (signature.Length == 0)
                    {
                        errorCode = BlockerSignatureMissing;
                    }
                    else if (TryVerifySignature(data, signature, publicKeyPem, out string? keyBlocker))
                    {
                        ledgerBytes = data;
                        errorCode = null;
                        return true;
                    }
                    else
                    {
                        errorCode = keyBlocker ?? BlockerSignatureInvalid;
                        if (string.Equals(errorCode, BlockerPublicKeyInvalid, StringComparison.Ordinal))
                        {
                            return false;
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errorCode = BlockerUnavailable;
            }

            if (attempt + 1 < ReadRetryAttempts)
            {
                Thread.Sleep(15 * (attempt + 1));
            }
        }

        return false;
    }

    private static void RecoverIfInterrupted(
        string ledgerPath,
        string signaturePath,
        string publicKeyPem,
        Func<byte[], bool> verifyLedgerContent)
    {
        CleanupOrphanTemps(ledgerPath, signaturePath);

        string pendingLedger = ledgerPath + ".pending";
        string pendingSig = signaturePath + ".pending";
        string backupLedger = ledgerPath + ".bak";
        string backupSig = signaturePath + ".bak";

        bool anyRecoverySidecar = File.Exists(pendingLedger)
            || File.Exists(pendingSig)
            || File.Exists(backupLedger)
            || File.Exists(backupSig);
        if (!anyRecoverySidecar)
        {
            return;
        }

        // A recovery file must match a live half of the published pair. A signed
        // older pair alone cannot establish which revocations are still current.
        if (!VerifyPairFiles(ledgerPath, signaturePath, publicKeyPem, verifyLedgerContent))
        {
            if (TryReadVerifiedPair(ledgerPath, pendingSig, publicKeyPem, verifyLedgerContent, out _, out byte[]? signature))
            {
                WriteDurableReplace(signaturePath, signature!);
            }
            else if (TryReadVerifiedPair(pendingLedger, signaturePath, publicKeyPem, verifyLedgerContent, out byte[]? pending, out _))
            {
                WriteDurableReplace(ledgerPath, pending!);
            }
            else if (TryReadVerifiedPair(backupLedger, signaturePath, publicKeyPem, verifyLedgerContent, out byte[]? previous, out _))
            {
                WriteDurableReplace(ledgerPath, previous!);
            }
            else if (!File.Exists(ledgerPath) && !File.Exists(signaturePath)
                && !File.Exists(backupLedger) && !File.Exists(backupSig)
                && TryReadVerifiedPair(pendingLedger, pendingSig, publicKeyPem, verifyLedgerContent, out byte[]? initial, out byte[]? initialSignature))
            {
                WriteTargetPairDurable(ledgerPath, signaturePath, initial!, initialSignature!);
            }
            else
            {
                throw new InvalidDataException(
                    $"Interrupted external ledger publication could not be recovered ({BlockerSignatureInvalid}).");
            }
        }

        DeleteQuietly(pendingLedger);
        DeleteQuietly(pendingSig);
        DeleteQuietly(backupLedger);
        DeleteQuietly(backupSig);
    }

    private static void CommitPairDurable(
        string ledgerPath,
        string signaturePath,
        byte[]? previousLedgerBytes,
        byte[]? previousSignatureBytes,
        byte[] newLedgerBytes,
        byte[] newSignatureBytes)
    {
        string pendingLedger = ledgerPath + ".pending";
        string pendingSig = signaturePath + ".pending";
        string backupLedger = ledgerPath + ".bak";
        string backupSig = signaturePath + ".bak";

        WriteDurableReplace(pendingLedger, newLedgerBytes);
        WriteDurableReplace(pendingSig, newSignatureBytes);

        if (previousLedgerBytes is not null && previousSignatureBytes is not null)
        {
            WriteDurableReplace(backupLedger, previousLedgerBytes);
            WriteDurableReplace(backupSig, previousSignatureBytes);
        }

        WriteTargetPairDurable(ledgerPath, signaturePath, newLedgerBytes, newSignatureBytes);

        DeleteQuietly(pendingLedger);
        DeleteQuietly(pendingSig);
        DeleteQuietly(backupLedger);
        DeleteQuietly(backupSig);
    }

    private static void WriteTargetPairDurable(
        string ledgerPath,
        string signaturePath,
        byte[] ledgerBytes,
        byte[] signatureBytes)
    {
        WriteDurableReplace(ledgerPath, ledgerBytes);
        WriteDurableReplace(signaturePath, signatureBytes);
    }

    private static void WriteDurableReplace(string targetPath, byte[] bytes)
    {
        string tempPath = targetPath + ".tmp." + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                FileOptions.WriteThrough))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(flushToDisk: true);
            }

            MoveWithRetry(tempPath, targetPath);
        }
        finally
        {
            DeleteQuietly(tempPath);
        }
    }

    private static void MoveWithRetry(string sourcePath, string destinationPath)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(sourcePath, destinationPath, overwrite: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt >= 10)
                {
                    throw;
                }

                Thread.Sleep(10 * (attempt + 1));
            }
        }
    }

    private static bool VerifyPairFiles(
        string ledgerPath,
        string signaturePath,
        string publicKeyPem,
        Func<byte[], bool> verifyLedgerContent) =>
        TryReadVerifiedPair(ledgerPath, signaturePath, publicKeyPem, verifyLedgerContent, out _, out _);

    private static bool TryReadVerifiedPair(
        string ledgerPath,
        string signaturePath,
        string publicKeyPem,
        Func<byte[], bool> verifyLedgerContent,
        out byte[]? ledgerBytes,
        out byte[]? signatureBytes)
    {
        ledgerBytes = null;
        signatureBytes = null;
        if (!File.Exists(ledgerPath) || !File.Exists(signaturePath))
        {
            return false;
        }

        try
        {
            byte[] data = ReadAllBytesShared(ledgerPath);
            byte[] sig = ReadAllBytesShared(signaturePath);
            if (sig.Length == 0
                || !TryVerifySignature(data, sig, publicKeyPem, out string? error)
                || error is not null
                || !verifyLedgerContent(data))
            {
                return false;
            }

            ledgerBytes = data;
            signatureBytes = sig;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static byte[] ReadAllBytesShared(string path)
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > int.MaxValue)
        {
            throw new IOException("External ledger file exceeds supported maximum size.");
        }

        int length = (int)stream.Length;
        byte[] buffer = new byte[length];
        int offset = 0;
        while (offset < length)
        {
            int read = stream.Read(buffer, offset, length - offset);
            if (read == 0)
            {
                break;
            }

            offset += read;
        }

        return offset == length ? buffer : buffer[..offset];
    }

    private static FileStream AcquireFileLock(string lockPath)
    {
        DateTime deadline = DateTime.UtcNow + LockAcquireTimeout;
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                return new FileStream(
                    lockPath,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    bufferSize: 1,
                    FileOptions.None);
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(Math.Min(50, 5 * (attempt + 1)));
            }
        }
    }

    private static SemaphoreSlim GetProcessGate(string fullLedgerPath) =>
        ProcessGates.GetOrAdd(fullLedgerPath, static _ => new SemaphoreSlim(1, 1));

    private static void CleanupOrphanTemps(string ledgerPath, string signaturePath)
    {
        string? dir = Path.GetDirectoryName(ledgerPath);
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
        {
            return;
        }

        string ledgerTempPrefix = Path.GetFileName(ledgerPath) + ".tmp.";
        string sigTempPrefix = Path.GetFileName(signaturePath) + ".tmp.";
        try
        {
            foreach (string path in Directory.EnumerateFiles(dir))
            {
                string name = Path.GetFileName(path);
                if ((name.StartsWith(ledgerTempPrefix, StringComparison.Ordinal)
                        && Guid.TryParseExact(name.AsSpan(ledgerTempPrefix.Length), "N", out _))
                    || (name.StartsWith(sigTempPrefix, StringComparison.Ordinal)
                        && Guid.TryParseExact(name.AsSpan(sigTempPrefix.Length), "N", out _)))
                {
                    DeleteQuietly(path);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup of stale staging files.
        }
    }

    private static void DeleteQuietly(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup.
        }
    }
}
