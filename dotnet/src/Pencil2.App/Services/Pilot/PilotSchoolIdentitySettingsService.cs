using Pencil2.Application.SettingsMin;
using Pencil2.Contracts;
using Pencil2.Domain.Common;

namespace Pencil2.App.Services.Pilot;

internal sealed class PilotSchoolIdentitySettingsService(
    PilotSessionState session, PilotIdempotentOperationRunner operations)
    : ISchoolIdentityService, ISchoolIdentitySchoolCodeLock, ISchoolIdentityMetadata
{
    private string? revision;
    private bool _isSchoolCodeReadOnly;
    private string? _registeredSchoolCode;
    private string? _administrativeName;
    private bool _isSchoolNameProvisional;

    /// <summary>Server-reported lock from the latest identity response; older servers omit it and the field stays editable.</summary>
    public bool IsSchoolCodeReadOnly => _isSchoolCodeReadOnly;

    /// <summary>Registered official code reported by the server, when present.</summary>
    public string? RegisteredSchoolCode => _registeredSchoolCode;

    /// <summary>Separate administrative/reference label reported by the server, when present.</summary>
    public string? AdministrativeName => _administrativeName;

    /// <summary>True when the saved document school name is marked provisional.</summary>
    public bool IsSchoolNameProvisional => _isSchoolNameProvisional;

    public async Task<SchoolIdentity> GetAsync(CancellationToken ct = default)
    {
        SchoolIdentityResponse response = await session.ExecuteAsync(
            static (client, token) => client.GetSchoolIdentityAsync(token), ct).ConfigureAwait(false);
        ApplyResponseMetadata(response);
        return response.Identity;
    }

    public async Task<SchoolIdentity> SaveAsync(SchoolIdentitySaveCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        string expected = revision ?? throw new BusinessRuleException("حمّل إعدادات المؤسسة قبل الحفظ.", "SCHOOL_IDENTITY_NOT_LOADED");
        SchoolIdentitySaveCommand sanitized = command with
        {
            SchoolName = SchoolIdentity.NormalizeDocumentSchoolName(command.SchoolName),
        };
        PilotSessionState.RequestScope scope = session.CaptureScope();
        SchoolIdentityUpdateRequest request = new(expected, sanitized);
        SchoolIdentityResponse response = await operations.ExecuteAsync(
            "settings.school-identity", scope.CycleCode ?? string.Empty, scope.SchoolYear ?? string.Empty, request,
            (operationId, token) => session.ExecuteAsync(scope,
                (client, operationToken) => client.SaveSchoolIdentityAsync(request, operationId, operationToken), token), ct)
            .ConfigureAwait(false);
        ApplyResponseMetadata(response);
        return response.Identity;
    }

    private void ApplyResponseMetadata(SchoolIdentityResponse response)
    {
        revision = response.Revision;
        _isSchoolCodeReadOnly = response.IsSchoolCodeReadOnly;
        _registeredSchoolCode = response.RegisteredSchoolCode;
        _administrativeName = string.IsNullOrWhiteSpace(response.AdministrativeName)
            ? null
            : response.AdministrativeName.Trim();
        _isSchoolNameProvisional = response.IsSchoolNameProvisional || response.Identity.IsSchoolNameProvisional;
    }

    public async Task<DocumentBrandingSnapshot> CaptureBrandingAsync(
        string? documentSchoolYear = null, bool showSeal = false, string? documentRef = null, CancellationToken ct = default)
    {
        SchoolIdentity identity = await GetAsync(ct).ConfigureAwait(false);
        return DocumentBrandingSnapshot.FromIdentity(identity, documentSchoolYear, showSeal, documentRef);
    }
}
