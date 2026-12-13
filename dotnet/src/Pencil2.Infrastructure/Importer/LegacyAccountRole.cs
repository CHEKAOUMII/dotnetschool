using Pencil2.Application.Auth;

namespace Pencil2.Infrastructure.Importer;

/// <summary>Conversion at the import boundary only. Never use for sign-in or authorization.</summary>
public static class LegacyAccountRole
{
    public static (string? Role, bool ForceDisabled) ConvertRole(string? original) =>
        original?.Trim().ToLowerInvariant() switch
        {
            "admin" or "principal" or "director" or "staff" or Roles.Directeur => (Roles.Directeur, false),
            "supervisor" or Roles.Censeur => (Roles.Censeur, false),
            "external-guardian" or "internal-guardian" or Roles.Surveillant => (Roles.Surveillant, false),
            "educational-specialist" or "social-specialist" or Roles.Specialiste => (Roles.Specialiste, false),
            "teacher" or "admin-assistant" or "viewer" => (Roles.Specialiste, true),
            _ => (null, false),
        };
}
