// Shared staff/students reconstruction (§4): list-page print preview over
// IReportRenderer (QuestPDF, Phase 1b). Builds the common list-print payload
// (A4, letterhead from SchoolIdentity, row count, school year, date, optional
// signature block) so every reconstructed page previews the same way. Print
// with zero rows is rejected, like the legacy pages.
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.Application.SettingsMin;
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

    public PrintPreviewService(IReportRenderer renderer, ISchoolIdentityStore identity, ICommandErrorSink errors)
    {
        _renderer = renderer;
        _identity = identity;
        _errors = errors;
    }

    /// <summary>
    /// Builds the renderer payload for a list request (pure: identity passed
    /// in, so pages and tests can inspect the fields without rendering).
    /// </summary>
    public static ReportData BuildReportData(PrintPreviewRequest request, SchoolIdentity identity)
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
                if (!string.Equals(key, "schoolYear", StringComparison.OrdinalIgnoreCase))
                {
                    fields[key] = value;
                }
            }
        }

        fields["schoolYear"] = request.SchoolYear;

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
            SchoolIdentity identity = await _identity.GetAsync(ct).ConfigureAwait(false);
            ReportData data = BuildReportData(request, identity);
            byte[] pdf = await _renderer.RenderPreviewAsync(data, 1, ct).ConfigureAwait(false);
            return new PrintPreviewOutcome(true, null, pdf);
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
            SchoolIdentity identity = await _identity.GetAsync(ct).ConfigureAwait(false);
            ReportData data = BuildReportData(request, identity);
            byte[] pdf = await _renderer.RenderPdfAsync(data, ct).ConfigureAwait(false);
            return new PrintPreviewOutcome(true, null, pdf);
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
}
