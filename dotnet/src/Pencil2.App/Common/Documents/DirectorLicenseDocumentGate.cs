using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Common;

namespace Pencil2.App.Common.Documents;

/// <summary>
/// Fresh connected session check used at document delivery (display, print,
/// export) when director licensing is opted in. Implementations must perform
/// a new authenticated server round-trip on every call and return the school
/// identity the server currently reports for the session; they must never
/// return a cached/local allow decision (plan P11, contracts section 6,
/// verification V30).
/// </summary>
public interface IDirectorLicenseDocumentVerifier
{
    /// <returns>
    /// The server-reported school identity for the active session, or null
    /// when the server reports none. Throws when the check cannot complete
    /// (no session, transport failure, server refusal).
    /// </returns>
    Task<SchoolSessionIdentity?> RefreshSessionAsync(CancellationToken ct = default);
}

/// <summary>
/// Adapter over the existing authenticated pilot transport:
/// <see cref="PilotSessionState.RefreshMeAsync"/> performs a fresh
/// <c>GetMeAsync</c> round-trip, fails closed when no client/session exists,
/// clears the local session and throws on a school/access-generation drift
/// reported by the server, and propagates transport failures.
/// </summary>
public sealed class PilotSessionDirectorLicenseVerifier : IDirectorLicenseDocumentVerifier
{
    private readonly Services.Pilot.PilotSessionState _session;

    public PilotSessionDirectorLicenseVerifier(Services.Pilot.PilotSessionState session)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
    }

    public async Task<SchoolSessionIdentity?> RefreshSessionAsync(CancellationToken ct = default)
    {
        await _session.RefreshMeAsync(ct).ConfigureAwait(false);
        return _session.School;
    }
}

/// <summary>
/// Opt-in connected-verification gate for previously prepared documents
/// (director personal licence, plan P11/P15, verification V15/V30).
/// Disabled by default: every method preserves the existing local
/// tenant-pin semantics exactly and never touches the verifier. When enabled
/// (configuration key <c>ServerPilot:DirectorLicensingEnabled</c>, absent =
/// false), delivery additionally requires a fresh server round-trip whose
/// reported school identity still equals the capture pin; a missing
/// verifier, a missing pin, a transport failure or a server refusal all
/// fail closed.
/// </summary>
public sealed class DirectorLicenseDocumentGate
{
    public const string VerificationUnavailableCode = "DOCUMENT_VERIFICATION_UNAVAILABLE";
    public const string VerificationUnavailableMessage =
        "تعذّر التحقق المتصل من صلاحية الجلسة؛ لم تُسلَّم الوثيقة. تحقق من الاتصال ثم أعد المحاولة.";
    public const string ConfigurationSectionName = "ServerPilot";
    public const string ConfigurationKey = "DirectorLicensingEnabled";
    public const string ConfigurationFullKey = ConfigurationSectionName + ":" + ConfigurationKey;

    private readonly IDirectorLicenseDocumentVerifier? _verifier;
    private readonly Func<SchoolSessionIdentity?>? _currentSchool;

    public DirectorLicenseDocumentGate(
        bool enabled,
        IDirectorLicenseDocumentVerifier? verifier = null,
        Func<SchoolSessionIdentity?>? currentSchool = null)
    {
        IsEnabled = enabled;
        _verifier = verifier;
        _currentSchool = currentSchool;
    }

    public bool IsEnabled { get; }

    public static DirectorLicenseDocumentGate Disabled { get; } = new(enabled: false);

    /// <summary>
    /// Reads the opt-in flag (<c>ServerPilot:DirectorLicensingEnabled</c>)
    /// from configuration. Absent configuration or key means disabled, which
    /// preserves today's desktop behavior.
    /// </summary>
    public static bool ReadEnabled(IConfiguration? configuration) =>
        configuration?.GetSection(ConfigurationSectionName).GetValue(ConfigurationKey, false) ?? false;

    /// <summary>
    /// Returns this gate with a local current-school provider attached when
    /// one is not already present, so composition roots may supply the
    /// provider at the document service instead of at gate construction.
    /// </summary>
    public DirectorLicenseDocumentGate WithCurrentSchoolProvider(Func<SchoolSessionIdentity?>? currentSchool)
    {
        if (_currentSchool is not null || currentSchool is null)
        {
            return this;
        }

        return new DirectorLicenseDocumentGate(IsEnabled, _verifier, currentSchool);
    }

    /// <summary>
    /// Requires a fresh connected verification for a document carrying the
    /// given metadata pin. No-op while disabled.
    /// </summary>
    public Task RequireFreshAsync(PdfDocumentMetadata metadata, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        if (!IsEnabled)
        {
            return Task.CompletedTask;
        }

        SchoolSessionIdentity? pinned = metadata.School ?? metadata.Branding.ToSessionIdentity();
        return RequireFreshCoreAsync(
            pinned,
            _currentSchool is null
                ? null
                : () => DocumentTenantGuard.IsCurrent(metadata, _currentSchool()),
            ct);
    }

    /// <summary>
    /// Requires a fresh connected verification for a capture pinned to
    /// <paramref name="pinned"/> (used by byte-returning document services
    /// that capture the pin before rendering). No-op while disabled.
    /// </summary>
    public Task RequireFreshAsync(SchoolSessionIdentity? pinned, CancellationToken ct = default)
    {
        if (!IsEnabled)
        {
            return Task.CompletedTask;
        }

        return RequireFreshCoreAsync(
            pinned,
            _currentSchool is null
                ? null
                : () => DocumentTenantGuard.SameSchool(pinned, _currentSchool()),
            ct);
    }

    /// <summary>
    /// Synchronous delivery (the modal print dialog) cannot await a connected
    /// check without blocking the UI thread, so an enabled gate fails closed
    /// here and callers must use the async print entry point instead.
    /// </summary>
    public void RequireSynchronousDeliveryAllowed()
    {
        if (IsEnabled)
        {
            throw Unavailable(null);
        }
    }

    /// <summary>
    /// Temp-storage scope for a prepared document when licensing is enabled:
    /// a SHA-256 hash of tenant, login code, access generation and user id.
    /// Only the hash is ever placed in a path, never the school code or user
    /// id themselves. Returns null while disabled or unpinned.
    /// </summary>
    public string? GetTempScopeHash(PdfDocumentMetadata metadata, long? userId)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        if (!IsEnabled)
        {
            return null;
        }

        SchoolSessionIdentity? pinned = metadata.School ?? metadata.Branding.ToSessionIdentity();
        return pinned is null ? null : ComputeTempScopeHash(pinned, userId);
    }

    public static string ComputeTempScopeHash(SchoolSessionIdentity school, long? userId)
    {
        ArgumentNullException.ThrowIfNull(school);
        string raw = string.Create(
            CultureInfo.InvariantCulture,
            $"{school.TenantId:D}|{school.LoginCode.Trim().ToUpperInvariant()}|{school.AccessGeneration}|{userId}");
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private async Task RequireFreshCoreAsync(
        SchoolSessionIdentity? pinned,
        Func<bool>? localStillCurrent,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (pinned is null)
        {
            // Enabled mode never delivers a capture made outside a tenant
            // session: there is no pin to re-verify against.
            throw Unavailable(null);
        }

        if (localStillCurrent?.Invoke() == false)
        {
            throw TenantChanged(null);
        }

        if (_verifier is null)
        {
            throw Unavailable(null);
        }

        SchoolSessionIdentity? fresh;
        try
        {
            fresh = await _verifier.RefreshSessionAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Pencil2ApiException ex) when (ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            // The server definitively refused this session (revoked,
            // school drift, forced password change): permission is gone,
            // not merely unreachable.
            throw TenantChanged(ex);
        }
        catch (Exception ex)
        {
            // Registry/transport unreachable (V30): no cached allow may be
            // substituted, so delivery is refused and may be retried only
            // after a later fresh check.
            throw Unavailable(ex);
        }

        ct.ThrowIfCancellationRequested();
        if (fresh is null)
        {
            throw Unavailable(null);
        }

        if (!DocumentTenantGuard.SameSchool(pinned, fresh))
        {
            throw TenantChanged(null);
        }

        if (localStillCurrent?.Invoke() == false)
        {
            throw TenantChanged(null);
        }
    }

    private static BusinessRuleException Unavailable(Exception? inner) =>
        new(VerificationUnavailableMessage, VerificationUnavailableCode, inner);

    private static BusinessRuleException TenantChanged(Exception? inner) =>
        new(DocumentTenantGuard.TenantChangedMessage, DocumentTenantGuard.TenantChangedCode, inner);
}
