using System.Collections.Immutable;
using Pencil2.App.Common.Documents;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Teachers;

namespace Pencil2.App.Teachers;

public sealed record TeacherListDocumentSelection
{
    public IReadOnlyList<TeacherListItem> Rows { get; init; } = [];
    public string DocumentSchoolYear { get; init; } = string.Empty;
    public string Cycle { get; init; } = string.Empty;
    public string SearchText { get; init; } = string.Empty;
    public string GenderFilter { get; init; } = string.Empty;
    public string SubjectFilter { get; init; } = string.Empty;
    public string CadreFilter { get; init; } = string.Empty;
    public string SourceFilter { get; init; } = string.Empty;
    public string FunctionFilter { get; init; } = string.Empty;
    public bool SurplusOnly { get; init; }
    public bool ReviewOnly { get; init; }
}

public sealed record TeacherListDocumentSnapshot(
    ImmutableArray<TeacherPrintRow> PrintRows,
    ImmutableArray<TeacherPdfRow> PdfRows,
    string DocumentSchoolYear,
    string FilterLabel,
    string FilterContext,
    string Cycle,
    DateTimeOffset CapturedAt,
    bool ShowSeal,
    PdfInputSize InputSize,
    DocumentBrandingSnapshot? Branding = null) : IDocumentOutputSnapshot
{
    public const string DocumentKind = "teachers";
    public const string DocumentTitle = "قائمة الأساتذة";
    public const string DefaultSuggestedFileName = "teachers.pdf";

    public int RowCount => PdfRows.Length;

    public static TeacherListDocumentSnapshot Capture(
        TeacherListDocumentSelection selection,
        DateTimeOffset capturedAt,
        bool showSeal,
        DocumentBrandingSnapshot? branding = null)
    {
        ArgumentNullException.ThrowIfNull(selection.Rows);

        string safeYear = selection.DocumentSchoolYear;
        string safeCycle = selection.Cycle;
        string safeSearch = selection.SearchText;
        string safeGender = selection.GenderFilter;
        string safeSubject = selection.SubjectFilter;
        string safeCadre = selection.CadreFilter;
        string safeSource = selection.SourceFilter;
        string safeFunction = selection.FunctionFilter;

        bool hasAnyFilter = safeSearch.Trim().Length > 0
            || safeGender.Length > 0
            || safeSubject.Length > 0
            || safeCadre.Length > 0
            || safeSource.Length > 0
            || safeFunction.Length > 0
            || selection.SurplusOnly;
        string filterLabel = hasAnyFilter ? "نتائج التصفية الحالية" : "كل الأساتذة";

        ImmutableArray<TeacherPrintRow>.Builder printRowsBuilder = ImmutableArray.CreateBuilder<TeacherPrintRow>(selection.Rows.Count);
        ImmutableArray<TeacherPdfRow>.Builder pdfRowsBuilder = ImmutableArray.CreateBuilder<TeacherPdfRow>(selection.Rows.Count);
        List<string> scopes = [];
        HashSet<string> seenScopes = new(StringComparer.Ordinal);
        int rowTextCharacters = 0;

        foreach (TeacherListItem teacher in selection.Rows)
        {
            printRowsBuilder.Add(new TeacherPrintRow(
                teacher.FullName,
                teacher.Ppr,
                teacher.Subject,
                teacher.Cadre,
                teacher.Grade,
                teacher.Phone,
                teacher.SurplusFlag));

            var pdfRow = new TeacherPdfRow(
                teacher.FullName,
                teacher.Ppr ?? "—",
                teacher.SubjectLabel ?? "غير محدد",
                teacher.Cadre ?? "—",
                teacher.Grade ?? "—",
                teacher.Phone ?? "—",
                teacher.IsSurplus);
            pdfRowsBuilder.Add(pdfRow);

            rowTextCharacters += pdfRow.FullName.Length
                + pdfRow.Ppr.Length
                + pdfRow.Subject.Length
                + pdfRow.Cadre.Length
                + pdfRow.Grade.Length
                + pdfRow.Phone.Length;

            string scopeText = teacher.Scope.ToString();
            if (seenScopes.Add(scopeText))
            {
                scopes.Add(scopeText);
            }
        }

        string filterContext = $"البحث: {safeSearch} — المادة: {safeSubject} — الجنس: {safeGender} — الإطار: {safeCadre} — المصدر: {safeSource} — الوظيفة: {safeFunction} — الفائض فقط: {(selection.SurplusOnly ? "نعم" : "لا")} — للمراجعة فقط: {(selection.ReviewOnly ? "نعم" : "لا")} — النطاق: {string.Join(" + ", scopes)}";
        int totalCharacters = DocumentKind.Length
            + DocumentTitle.Length
            + safeYear.Length
            + filterContext.Length
            + DefaultSuggestedFileName.Length
            + safeCycle.Length
            + rowTextCharacters;

        return new TeacherListDocumentSnapshot(
            printRowsBuilder.ToImmutable(),
            pdfRowsBuilder.ToImmutable(),
            safeYear,
            filterLabel,
            filterContext,
            safeCycle,
            capturedAt,
            showSeal,
            new PdfInputSize(pdfRowsBuilder.Count, totalCharacters),
            branding);
    }

    public static TeacherListDocumentSnapshot FromPrintRequest(
        TeacherPrintRequest request,
        DocumentBrandingSnapshot? brandingOverride = null)
    {
        ArgumentNullException.ThrowIfNull(request);

        DocumentBrandingSnapshot? effectiveBranding = brandingOverride ?? request.Branding;
        bool effectiveShowSeal = request.ShowSeal || (effectiveBranding?.ShowSeal ?? false);

        if (request.Snapshot is { } existing)
        {
            return existing with
            {
                Branding = effectiveBranding ?? existing.Branding,
                ShowSeal = effectiveShowSeal || existing.ShowSeal,
            };
        }

        ImmutableArray<TeacherPrintRow> printRows = [.. request.Rows];
        ImmutableArray<TeacherPdfRow> pdfRows = [.. request.Rows.Select(row => new TeacherPdfRow(
            row.FullName,
            row.Ppr ?? "—",
            string.IsNullOrWhiteSpace(row.Subject) ? "غير محدد" : row.Subject,
            row.Cadre ?? "—",
            row.Grade ?? "—",
            row.Phone ?? "—",
            row.IsSurplus))];
        string safeYear = request.SchoolYear ?? string.Empty;
        string safeLabel = request.FilterLabel ?? string.Empty;
        int rowTextCharacters = pdfRows.Sum(r =>
            r.FullName.Length + r.Ppr.Length + r.Subject.Length + r.Cadre.Length + r.Grade.Length + r.Phone.Length);
        int totalCharacters = DocumentKind.Length
            + DocumentTitle.Length
            + safeYear.Length
            + safeLabel.Length
            + DefaultSuggestedFileName.Length
            + rowTextCharacters;

        return new TeacherListDocumentSnapshot(
            printRows,
            pdfRows,
            safeYear,
            safeLabel,
            safeLabel,
            string.Empty,
            new DateTimeOffset(request.PrintedAt),
            effectiveShowSeal,
            new PdfInputSize(pdfRows.Length, totalCharacters),
            effectiveBranding);
    }

    public PdfDocumentMetadata ToPdfMetadata() => new()
    {
        Kind = DocumentKind,
        Title = DocumentTitle,
        SchoolYear = DocumentSchoolYear,
        Context = FilterContext,
        Cycle = Cycle,
        CapturedAt = CapturedAt,
        RowCount = RowCount,
        SuggestedFileName = DefaultSuggestedFileName,
        Branding = Branding,
        ShowSeal = ShowSeal,
    };

    public TeacherListPdfDocument ToPdfDocument() =>
        new(ToPdfMetadata(), PdfRows);

    public TeacherPrintRequest ToPrintRequest() =>
        new(PrintRows, DocumentSchoolYear, FilterLabel, CapturedAt.DateTime)
        {
            Branding = Branding,
            ShowSeal = ShowSeal,
            Snapshot = this,
        };
}
