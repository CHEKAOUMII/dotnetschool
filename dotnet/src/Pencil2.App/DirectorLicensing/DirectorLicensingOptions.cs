namespace Pencil2.App.DirectorLicensing;

/// <summary>
/// Local opt-in for the stage-13 director-account journeys in the desktop
/// login window. Disabled by default: when <see cref="Enabled"/> is false no
/// director entry is shown and no director endpoint is called, so school
/// sign-in stays byte-identical to the pre-feature login window. Enabling
/// locally is only half of the gate — the configured server must also report
/// <c>directorLicensing: true</c> from <c>GET /api/v1/capabilities</c> before
/// the panel opens. This type intentionally lives outside
/// <c>ServerPilotOptions</c> so the shipped <c>appsettings.json</c> needs no
/// new key; the parent can later wire a configuration value into the same
/// record without changing call sites.
/// </summary>
public sealed record DirectorLicensingOptions(bool Enabled = false)
{
    /// <summary>Environment variable that opts this workstation in (<c>1</c> or <c>true</c>).</summary>
    public const string EnabledEnvironmentVariable = "PENCIL2_DIRECTOR_LICENSING_ENABLED";

    /// <summary>The disabled-by-default value used when nothing opts in.</summary>
    public static DirectorLicensingOptions Disabled { get; } = new(Enabled: false);

    /// <summary>Reads the opt-in from the process environment (disabled when unset).</summary>
    public static DirectorLicensingOptions FromEnvironment(
        Func<string, string?>? environmentVariableGetter = null) =>
        new(IsEnabledValue(
            (environmentVariableGetter ?? Environment.GetEnvironmentVariable)(EnabledEnvironmentVariable)));

    /// <summary>Only <c>1</c> and <c>true</c> (trimmed, case-insensitive) enable the feature.</summary>
    public static bool IsEnabledValue(string? raw) =>
        raw is not null
        && (string.Equals(raw.Trim(), "1", StringComparison.Ordinal)
            || string.Equals(raw.Trim(), "true", StringComparison.OrdinalIgnoreCase));
}
