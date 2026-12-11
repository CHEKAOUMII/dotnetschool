using Pencil2.Application.SettingsMin;
using Pencil2.Contracts;
using Pencil2.Domain.Common;

namespace Pencil2.App.Services.Pilot;

internal sealed class PilotSchoolIdentitySettingsService(
    PilotSessionState session, PilotIdempotentOperationRunner operations) : ISchoolIdentityService
{
    private string? revision;

    public async Task<SchoolIdentity> GetAsync(CancellationToken ct = default)
    {
        SchoolIdentityResponse response = await session.ExecuteAsync(
            static (client, token) => client.GetSchoolIdentityAsync(token), ct).ConfigureAwait(false);
        revision = response.Revision;
        return response.Identity;
    }

    public async Task<SchoolIdentity> SaveAsync(SchoolIdentitySaveCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        string expected = revision ?? throw new BusinessRuleException("حمّل إعدادات المؤسسة قبل الحفظ.", "SCHOOL_IDENTITY_NOT_LOADED");
        PilotSessionState.RequestScope scope = session.CaptureScope();
        SchoolIdentityUpdateRequest request = new(expected, command);
        SchoolIdentityResponse response = await operations.ExecuteAsync(
            "settings.school-identity", scope.CycleCode ?? string.Empty, scope.SchoolYear ?? string.Empty, request,
            (operationId, token) => session.ExecuteAsync(scope,
                (client, operationToken) => client.SaveSchoolIdentityAsync(request, operationId, operationToken), token), ct)
            .ConfigureAwait(false);
        revision = response.Revision;
        return response.Identity;
    }

    public async Task<DocumentBrandingSnapshot> CaptureBrandingAsync(
        string? documentSchoolYear = null, bool showSeal = false, string? documentRef = null, CancellationToken ct = default)
    {
        SchoolIdentity identity = await GetAsync(ct).ConfigureAwait(false);
        return DocumentBrandingSnapshot.FromIdentity(identity, documentSchoolYear, showSeal, documentRef);
    }
}
