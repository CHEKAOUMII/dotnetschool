using Pencil2.App.Common.Documents;
using Pencil2.App.Correspondence;
using Pencil2.App.Correspondence.Documents;
using Pencil2.Application.SettingsMin;

namespace Pencil2.App.Absences.Documents;

public sealed class AbsenceDocumentOutput(
    IDocumentOutputService previews,
    ISchoolIdentityStore identities) : IAbsenceDocumentOutput
{
    private readonly IDocumentOutputService _previews = previews
        ?? throw new ArgumentNullException(nameof(previews));
    private readonly ISchoolIdentityStore _identities = identities
        ?? throw new ArgumentNullException(nameof(identities));

    public async Task<PreviewAdmission> PreviewWeeklyAsync(
        WeeklyAbsenceSheetData sheet,
        CancellationToken ct = default)
    {
        WeeklyAbsenceSheetData active = await WithBrandingAsync(sheet, ct).ConfigureAwait(true);
        PdfDocumentMetadata metadata = WeeklyAbsenceSheetPdfDocument.CreateMetadata(
            active, active.Branding);
        var document = new WeeklyAbsenceSheetPdfDocument(metadata, active);
        return await _previews.TryOpenPreviewAsync(
            new PdfPreviewRequest(metadata, document, document.InputSize),
            ct).ConfigureAwait(true);
    }

    public async Task<PreviewAdmission> PreviewWeeklyBatchAsync(
        IReadOnlyList<WeeklyAbsenceSheetData> sheets,
        CancellationToken ct = default)
    {
        IReadOnlyList<WeeklyAbsenceSheetData> active = await WithBrandingBatchAsync(sheets, ct)
            .ConfigureAwait(true);
        PdfDocumentMetadata metadata = WeeklyAbsenceSheetPdfDocument.CreateBatchMetadata(
            active, active[0].Branding);
        var document = new WeeklyAbsenceSheetPdfDocument(metadata, active);
        return await _previews.TryOpenPreviewAsync(
            new PdfPreviewRequest(metadata, document, document.InputSize),
            ct).ConfigureAwait(true);
    }

    public async Task<bool> PrintWeeklyAsync(
        WeeklyAbsenceSheetData sheet,
        CancellationToken ct = default)
    {
        WeeklyAbsenceSheetData active = await WithBrandingAsync(sheet, ct).ConfigureAwait(true);
        return await FlowDocumentPrintHelper.PrintWithDialogAsync(
            WeeklyAbsenceSheetFlowDocumentBuilder.Build(
                active,
                active.Branding,
                active.ShowSeal),
            "ورقة الغياب الأسبوعية", WeeklyAbsenceSheetPdfDocument.CreateMetadata(active, active.Branding),
            ct: ct).ConfigureAwait(true);
    }

    public async Task<bool> PrintWeeklyBatchAsync(
        IReadOnlyList<WeeklyAbsenceSheetData> sheets,
        CancellationToken ct = default)
    {
        IReadOnlyList<WeeklyAbsenceSheetData> active = await WithBrandingBatchAsync(sheets, ct)
            .ConfigureAwait(true);
        return await FlowDocumentPrintHelper.PrintWithDialogAsync(
            WeeklyAbsenceSheetFlowDocumentBuilder.BuildBatch(
                active,
                active[0].Branding,
                active[0].ShowSeal),
            "ورقة الغياب الأسبوعية", WeeklyAbsenceSheetPdfDocument.CreateBatchMetadata(active, active[0].Branding),
            ct: ct).ConfigureAwait(true);
    }

    public async Task<PreviewAdmission> PreviewCorrespondenceAsync(
        AbsenceCorrespondenceDocumentData batch,
        CancellationToken ct = default)
    {
        AbsenceCorrespondenceDocumentData active = await WithBrandingAsync(batch, ct)
            .ConfigureAwait(true);
        PdfDocumentMetadata metadata = AbsenceCorrespondencePdfDocument.CreateMetadata(
            active, active.Branding);
        var document = new AbsenceCorrespondencePdfDocument(metadata, active);
        return await _previews.TryOpenPreviewAsync(
            new PdfPreviewRequest(metadata, document, document.InputSize),
            ct).ConfigureAwait(true);
    }

    public async Task<bool> PrintCorrespondenceAsync(
        AbsenceCorrespondenceDocumentData batch,
        CancellationToken ct = default)
    {
        AbsenceCorrespondenceDocumentData active = await WithBrandingAsync(batch, ct)
            .ConfigureAwait(true);
        return await FlowDocumentPrintHelper.PrintWithDialogAsync(
            AbsenceCorrespondenceFlowDocumentBuilder.Build(
                active,
                active.Branding,
                active.ShowSeal),
            "مراسلة المتغيبين", AbsenceCorrespondencePdfDocument.CreateMetadata(active, active.Branding),
            ct: ct).ConfigureAwait(true);
    }

    private async Task<IReadOnlyList<WeeklyAbsenceSheetData>> WithBrandingBatchAsync(
        IReadOnlyList<WeeklyAbsenceSheetData> sheets,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(sheets);
        if (sheets.Count == 0)
        {
            throw new ArgumentException("At least one weekly sheet is required.", nameof(sheets));
        }

        DocumentBrandingSnapshot? branding = await ResolveBrandingAsync(
            sheets[0].Branding, sheets[0].SchoolYear, sheets[0].ShowSeal, ct).ConfigureAwait(true);
        return sheets
            .Select(sheet => sheet.Branding is not null
                ? sheet
                : sheet with { Branding = branding })
            .ToArray();
    }

    private async Task<WeeklyAbsenceSheetData> WithBrandingAsync(
        WeeklyAbsenceSheetData sheet,
        CancellationToken ct)
    {
        DocumentBrandingSnapshot? branding = await ResolveBrandingAsync(
            sheet.Branding, sheet.SchoolYear, sheet.ShowSeal, ct).ConfigureAwait(true);
        return ReferenceEquals(branding, sheet.Branding)
            ? sheet
            : sheet with { Branding = branding };
    }

    private async Task<AbsenceCorrespondenceDocumentData> WithBrandingAsync(
        AbsenceCorrespondenceDocumentData batch,
        CancellationToken ct)
    {
        DocumentBrandingSnapshot? branding = await ResolveBrandingAsync(
            batch.Branding, batch.SchoolYear, batch.ShowSeal, ct).ConfigureAwait(true);
        return ReferenceEquals(branding, batch.Branding)
            ? batch
            : batch with { Branding = branding };
    }

    private async Task<DocumentBrandingSnapshot?> ResolveBrandingAsync(
        DocumentBrandingSnapshot? existing,
        string schoolYear,
        bool showSeal,
        CancellationToken ct)
    {
        if (existing is not null)
        {
            return existing;
        }

        SchoolIdentity identity = await _identities.GetAsync(ct).ConfigureAwait(true);
        ct.ThrowIfCancellationRequested();
        return DocumentBrandingSnapshot.FromIdentity(identity, schoolYear, showSeal: showSeal);
    }
}
