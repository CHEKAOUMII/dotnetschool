// Shared staff/students reconstruction (§4): list-page print preview over
// IReportRenderer (QuestPDF, Phase 1b). Builds the common list-print payload
// (A4, letterhead from SchoolIdentity, row count, school year, date, optional
// signature block) so every reconstructed page previews the same way. Print
// with zero rows is rejected, like the legacy pages.
using Pencil2.App.Common.Documents;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.Application.SettingsMin;
using Pencil2.Contracts;
using Pencil2.Infrastructure.Reporting;

namespace Pencil2.App.Common;

/// <summary>One printable list request (rows as field dictionaries).</summary>
public sealed record PrintPreviewRequest(
    string ReportId,
    string TitleKey,
    IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows,
    string SchoolYear,
    DateTime GeneratedAt,
    bool IncludeSignature = false,
    string? CycleCode = null,
    IReadOnlyDictionary<string, object?>? ExtraFields = null);

public sealed record PrintPreviewOutcome(bool Ok, string? Error, byte[]? Pdf = null, bool IsCancelled = false)
{
    public static PrintPreviewOutcome Cancelled { get; } = new(false, null, null, IsCancelled: true);
}

public sealed class PrintPreviewService
{
    public const string EmptyRowsError = "لا توجد بيانات للطباعة";

    private readonly IReportRenderer _renderer;
    private readonly ISchoolIdentityStore _identity;
    private readonly ICommandErrorSink _errors;
    private readonly Func<SchoolSessionIdentity?>? _currentSchool;
    private readonly DirectorLicenseDocumentGate? _directorLicenseGate;

    /// <param name="currentSchool">
    /// Optional active-session school identity source (wave-3 batch 08). When
    /// supplied, the pin captured before the identity fetch must still be the
    /// active school after it, otherwise the render is refused instead of
    /// mixing captured rows with another school's letterhead (T15/T16). Null
    /// preserves the single-school behavior.
    /// </param>
    /// <param name="directorLicenseGate">
    /// Optional opt-in connected-verification gate (director personal
    /// licence, V15/V30). When enabled, the rendered bytes are returned only
    /// after a fresh server check confirms the captured pin; a missing
    /// verifier, transport failure or server refusal discards the result.
    /// Null or disabled preserves the existing local-pin behavior exactly.
    /// </param>
    public PrintPreviewService(
        IReportRenderer renderer,
        ISchoolIdentityStore identity,
        ICommandErrorSink errors,
        Func<SchoolSessionIdentity?>? currentSchool = null,
        DirectorLicenseDocumentGate? directorLicenseGate = null)
    {
        _renderer = renderer;
        _identity = identity;
        _errors = errors;
        _currentSchool = currentSchool;
        _directorLicenseGate = directorLicenseGate?.WithCurrentSchoolProvider(currentSchool);
    }

    /// <summary>
    /// Builds the renderer payload for a list request (pure: identity passed
    /// in, so pages and tests can inspect the fields without rendering).
    /// </summary>
    public static ReportData BuildReportData(PrintPreviewRequest request, SchoolIdentity identity) =>
        BuildReportData(request, identity, school: null);

    internal static ReportData BuildReportData(PrintPreviewRequest request, SchoolIdentity identity, SchoolSessionIdentity? school)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(identity);
        Dictionary<string, object?> fields = new(StringComparer.Ordinal)
        {
            ["titleKey"] = request.TitleKey,
            ["rowCount"] = request.Rows.Count,
            ["rows"] = request.Rows,
            ["schoolYear"] = request.SchoolYear,
            ["generatedAt"] = request.GeneratedAt,
            ["includeSignature"] = request.IncludeSignature,
            ["country"] = identity.Country,
            ["ministry"] = identity.Ministry,
            ["academy"] = identity.Academy,
            ["directorate"] = identity.Directorate,
            ["schoolName"] = identity.SchoolName,
            ["schoolCode"] = identity.SchoolCode,
            ["directorName"] = identity.DirectorName,
            ["directorTitle"] = identity.DirectorTitle,
            ["city"] = identity.City,
            ["footerText"] = identity.FooterText,
        };
        if (request.ExtraFields is not null)
        {
            foreach ((string key, object? value) in request.ExtraFields)
            {
                if (school is null || !fields.ContainsKey(key))
                {
                    fields[key] = value;
                }
            }
        }

        fields["schoolYear"] = request.SchoolYear;
        if (school is not null)
        {
            string mark = Services.Pilot.PilotSchoolIdentityStore.TenantMark(school);
            fields["tenantMark"] = mark;
            fields["schoolName"] = mark.Length == 0 ? identity.SchoolName : $"[{mark}] {identity.SchoolName}";
            fields["tenantId"] = school.TenantId;
            fields["loginCode"] = school.LoginCode;
            fields["accessGeneration"] = school.AccessGeneration;
        }

        return new ReportData(request.ReportId, fields, request.SchoolYear, request.CycleCode);
    }

    public async Task<PrintPreviewOutcome> PreviewAsync(PrintPreviewRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Rows.Count == 0)
        {
            return new PrintPreviewOutcome(false, EmptyRowsError);
        }

        try
        {
            ct.ThrowIfCancellationRequested();
            SchoolSessionIdentity? capturedSchool = _currentSchool?.Invoke();
            SchoolIdentity identity = await _identity.GetAsync(ct).ConfigureAwait(false);
            if (!SameSchoolStillActive(capturedSchool))
            {
                return new PrintPreviewOutcome(false, DocumentTenantGuard.TenantChangedMessage);
            }
            ReportData data = BuildReportData(request, identity, capturedSchool);
            byte[] pdf = await _renderer.RenderPreviewAsync(data, 1, ct).ConfigureAwait(false);
            if (!SameSchoolStillActive(capturedSchool))
            {
                return new PrintPreviewOutcome(false, DocumentTenantGuard.TenantChangedMessage);
            }

            return await DirectorLicenseDeniedAsync(capturedSchool, ct).ConfigureAwait(false)
                ?? new PrintPreviewOutcome(true, null, pdf);
        }
        catch (OperationCanceledException)
        {
            return PrintPreviewOutcome.Cancelled;
        }
        catch (Exception ex)
        {
            UserError err = _errors.Describe(ex);
            if (err.Kind == ErrorKind.Cancelled)
            {
                return PrintPreviewOutcome.Cancelled;
            }

            return new PrintPreviewOutcome(false, err.Message);
        }
    }

    public async Task<PrintPreviewOutcome> ExportPdfAsync(PrintPreviewRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Rows.Count == 0)
        {
            return new PrintPreviewOutcome(false, EmptyRowsError);
        }

        try
        {
            ct.ThrowIfCancellationRequested();
            SchoolSessionIdentity? capturedSchool = _currentSchool?.Invoke();
            SchoolIdentity identity = await _identity.GetAsync(ct).ConfigureAwait(false);
            if (!SameSchoolStillActive(capturedSchool))
            {
                return new PrintPreviewOutcome(false, DocumentTenantGuard.TenantChangedMessage);
            }
            ReportData data = BuildReportData(request, identity, capturedSchool);
            byte[] pdf = await _renderer.RenderPdfAsync(data, ct).ConfigureAwait(false);
            if (!SameSchoolStillActive(capturedSchool))
            {
                return new PrintPreviewOutcome(false, DocumentTenantGuard.TenantChangedMessage);
            }

            return await DirectorLicenseDeniedAsync(capturedSchool, ct).ConfigureAwait(false)
                ?? new PrintPreviewOutcome(true, null, pdf);
        }
        catch (OperationCanceledException)
        {
            return PrintPreviewOutcome.Cancelled;
        }
        catch (Exception ex)
        {
            UserError err = _errors.Describe(ex);
            if (err.Kind == ErrorKind.Cancelled)
            {
                return PrintPreviewOutcome.Cancelled;
            }

            return new PrintPreviewOutcome(false, err.Message);
        }
    }

    private bool SameSchoolStillActive(SchoolSessionIdentity? capturedSchool) =>
        _currentSchool is null || DocumentTenantGuard.SameSchool(capturedSchool, _currentSchool());

    /// <summary>
    /// Fresh connected check at final delivery (V15/V30). Returns a refusal
    /// outcome when the enabled gate denies the captured pin; cancellation
    /// propagates to the callers' existing cancelled handling.
    /// </summary>
    private async Task<PrintPreviewOutcome?> DirectorLicenseDeniedAsync(
        SchoolSessionIdentity? capturedSchool,
        CancellationToken ct)
    {
        if (_directorLicenseGate is not { IsEnabled: true })
        {
            return null;
        }

        try
        {
            await _directorLicenseGate.RequireFreshAsync(capturedSchool, ct).ConfigureAwait(false);
            return null;
        }
        catch (Pencil2.Domain.Common.BusinessRuleException denied)
        {
            return new PrintPreviewOutcome(false, denied.Message);
        }
    }
}
