using System.Security.AccessControl;
using System.Security.Principal;

namespace Pencil2.App.Services;

/// <summary>
/// Restricts the local data directory (pilot-login.json, logs, settings) to the current
/// Windows user (plus SYSTEM). On shared-profile workstations the default inherited ACL
/// would otherwise expose these files to other local users (security review M3).
/// Best-effort: any failure leaves the directory untouched and never blocks startup.
/// </summary>
public static class LocalDataDirectoryAcl
{
    public static void EnsureCurrentUserOnly(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        Directory.CreateDirectory(directory);
        DirectoryInfo info = new(directory);
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new IOException("The Pencil2 data directory must not be a reparse point.");
        }

        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        SecurityIdentifier currentUser = identity.User
            ?? throw new InvalidOperationException("Cannot resolve the current Windows user identity.");

        DirectorySecurity security = info.GetAccessControl();

        // Drop every existing ACE, then re-add only the current user and SYSTEM.
        HashSet<SecurityIdentifier> identities = [];
        foreach (FileSystemAccessRule rule in security.GetAccessRules(true, false, typeof(SecurityIdentifier)))
        {
            if (rule.IdentityReference is SecurityIdentifier sid)
            {
                identities.Add(sid);
            }
        }

        foreach (SecurityIdentifier sid in identities)
        {
            security.PurgeAccessRules(sid);
        }

        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.SetOwner(currentUser);

        const InheritanceFlags inheritance = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        security.SetAccessRule(new FileSystemAccessRule(
            currentUser, FileSystemRights.FullControl, inheritance, PropagationFlags.None, AccessControlType.Allow));
        security.SetAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier("S-1-5-18"),
            FileSystemRights.FullControl, inheritance, PropagationFlags.None, AccessControlType.Allow));

        info.SetAccessControl(security);
    }

    /// <summary>Returns false when the ACL could not be applied; callers log and continue.</summary>
    public static bool TryEnsureCurrentUserOnly(string directory)
    {
        try
        {
            EnsureCurrentUserOnly(directory);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or System.Security.SecurityException or InvalidOperationException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    internal static bool IsDefaultDataDirectory(string directory) => string.Equals(
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)),
        Pencil2Options.DataDirectory(),
        StringComparison.OrdinalIgnoreCase);
}
