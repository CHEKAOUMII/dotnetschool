using System.Security.Cryptography;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Pencil2.Migrator.Schools;

namespace Pencil2.Migrator.Schools.Invitations;

/// <summary>
/// Secret-free receipt for one protected invitation delivery. The plaintext
/// token is never a property of this type and <see cref="ToString"/> cannot
/// reveal it.
/// </summary>
public sealed record ProtectedInvitationDeliveryReceipt(
    Guid TenantId,
    Guid InvitationId,
    string LoginCodeNormalized,
    DateTimeOffset ExpiresAtUtc,
    string ActivationLink,
    string ChannelKind,
    string DeliveryFileName,
    bool SupersededPrevious)
{
    public override string ToString() =>
        $"ProtectedInvitationDeliveryReceipt(Invitation={InvitationId:D}, Tenant={TenantId:D}, Channel={ChannelKind}, Token=<redacted>)";
}

/// <summary>
/// Writes an invitation token once into an operator-private directory and
/// never returns the token to the caller. A second write of the same
/// invitation file is refused. Reissue uses a new invitation id; older token
/// files for the same tenant are removed after the new file exists.
/// </summary>
public static class ProtectedSingleUseInvitationDelivery
{
    public const string ChannelKind = "protected-single-use-file";
    public const string DirectoryVariable = "PENCIL2_SCHOOL_INVITATION_DELIVERY";

    public static ProtectedInvitationDeliveryReceipt DeliverOnce(
        string deliveryDirectory,
        RegistryInvitationIssuance issuance,
        bool supersededPrevious)
    {
        ArgumentNullException.ThrowIfNull(issuance);
        RequireDirectory(deliveryDirectory);

        string fileName = FileName(issuance.Invitation.TenantId, issuance.Invitation.InvitationId);
        string path = Path.Combine(deliveryDirectory, fileName);
        string token = issuance.PlaintextToken;
        byte[] bytes = Encoding.UTF8.GetBytes(token);
        bool created = false;
        try
        {
            using var stream = CreatePrivateFile(path);
            created = true;
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush(flushToDisk: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (created)
            {
                TryDelete(path);
            }

            throw new SchoolProvisionException(
                SchoolProvisionErrorCodes.DeliveryUnavailable,
                "The one-time invitation file could not be created.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }

        OneTimeInvitationDeliveryHandoff handoff;
        try
        {
            handoff = issuance.ToOneTimeDeliveryHandoff();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            TryDelete(path);
            throw new SchoolProvisionException(
                SchoolProvisionErrorCodes.DeliveryUnavailable,
                "The activation link was refused because it was not secret-free.");
        }

        RemoveOlderTokenFiles(deliveryDirectory, issuance.Invitation.TenantId, fileName);
        return new ProtectedInvitationDeliveryReceipt(
            issuance.Invitation.TenantId,
            issuance.Invitation.InvitationId,
            issuance.Invitation.LoginCodeNormalized,
            issuance.Invitation.ExpiresAtUtc,
            handoff.ActivationLink,
            ChannelKind,
            fileName,
            supersededPrevious);
    }

    public static void RequireDirectory(string? deliveryDirectory)
    {
        if (string.IsNullOrWhiteSpace(deliveryDirectory)
            || !Path.IsPathFullyQualified(deliveryDirectory)
            || !Directory.Exists(deliveryDirectory)
            || HasReparsePoint(deliveryDirectory))
        {
            throw new SchoolProvisionException(
                SchoolProvisionErrorCodes.DeliveryUnavailable,
                "PENCIL2_SCHOOL_INVITATION_DELIVERY must be a fully qualified existing directory without links.");
        }
    }

    public static int ReadLifetimeHours()
    {
        string? raw = Environment.GetEnvironmentVariable(SchoolInviteOperator.LifetimeHoursVariable);
        if (!int.TryParse(raw, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int hours)
            || hours is < 1 or > 720)
        {
            throw new SchoolProvisionException(
                SchoolProvisionErrorCodes.InvalidRequest,
                $"{SchoolInviteOperator.LifetimeHoursVariable} must be an integer in [1,720].");
        }

        return hours;
    }

    private static string FileName(Guid tenantId, Guid invitationId) =>
        $"{tenantId:N}.{invitationId:N}.invitation";

    private static void RemoveOlderTokenFiles(string directory, Guid tenantId, string keepFileName)
    {
        foreach (string existing in Directory.EnumerateFiles(directory, $"{tenantId:N}.*.invitation"))
        {
            if (!string.Equals(Path.GetFileName(existing), keepFileName, StringComparison.OrdinalIgnoreCase))
            {
                TryDelete(existing);
            }
        }
    }

    private static void TryDelete(string path)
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
            // The registry row is already superseded or revoked. A leftover
            // file is not returned to the caller and is not logged.
        }
    }

    private static FileStream CreatePrivateFile(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            var owner = identity.User ?? throw new UnauthorizedAccessException();
            var security = new FileSecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new FileSystemAccessRule(owner, FileSystemRights.FullControl, AccessControlType.Allow));
            return new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.Write,
                FileShare.None, 256, FileOptions.WriteThrough, security);
        }

        return new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            Options = FileOptions.WriteThrough,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
        });
    }

    private static bool HasReparsePoint(string path)
    {
        for (DirectoryInfo? current = new(Path.GetFullPath(path)); current is not null; current = current.Parent)
        {
            if (current.LinkTarget is not null
                || (current.Exists && current.Attributes.HasFlag(FileAttributes.ReparsePoint)))
            {
                return true;
            }
        }

        return false;
    }
}
