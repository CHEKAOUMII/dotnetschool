using System.Collections.Immutable;
using Pencil2.App.Common.Documents;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Pencil2.Domain.Students;

namespace Pencil2.App.Students;

public sealed record StudentListDocumentSelection
{
    public IReadOnlyList<StudentDto> Rows { get; init; } = [];
    public string DocumentSchoolYear { get; init; } = string.Empty;
    public string SelectedClass { get; init; } = string.Empty;
    public string SelectedLevel { get; init; } = string.Empty;
    public string SelectedGender { get; init; } = string.Empty;
    public string SearchText { get; init; } = string.Empty;
    public string? SortColumn { get; init; }
    public bool SortDescending { get; init; }
    public string AgeRiskFilter { get; init; } = string.Empty;
    public IReadOnlyDictionary<string, StudentAgeEvaluation> AgeEvaluations { get; init; }
        = new Dictionary<string, StudentAgeEvaluation>(StringComparer.Ordinal);
    public LevelAgePolicy? Policy { get; init; }
}

public sealed record StudentListDocumentSnapshot(
    ImmutableArray<StudentDto> Students,
    ImmutableArray<StudentPdfRow> PdfRows,
    string DocumentSchoolYear,
    string ClassLabel,
    string FilterContext,
    string Cycle,
    DateTimeOffset CapturedAt,
    bool ShowSeal,
    PdfInputSize InputSize,
    DocumentBrandingSnapshot? Branding = null) : IDocumentOutputSnapshot
{
    public const string DocumentKind = "students";
    public const string DocumentTitle = "لائحة التلاميذ";
    public const string DefaultSuggestedFileName = "students.pdf";

    public ImmutableArray<AgeRiskPdfRow> AgeRiskRows { get; init; } =
        ImmutableArray<AgeRiskPdfRow>.Empty;
    public LevelAgePolicy? AgeRiskPolicy { get; init; }
    public int RowCount => PdfRows.Length;

    public static StudentListDocumentSnapshot Capture(
        StudentListDocumentSelection selection,
        DateTimeOffset capturedAt,
        bool showSeal,
        DocumentBrandingSnapshot? branding = null)
    {
        ArgumentNullException.ThrowIfNull(selection.Rows);

        string safeYear = selection.DocumentSchoolYear;
        string safeClass = selection.SelectedClass;
        string safeLevel = selection.SelectedLevel;
        string safeGender = selection.SelectedGender;
        string safeSearch = selection.SearchText;
        string classLabel = safeClass.Length > 0 ? safeClass : "كل الأقسام";
        string filterContext = $"القسم: {safeClass} — المستوى: {safeLevel} — الجنس: {safeGender} — البحث: {safeSearch} — خطر السن/التكرار: {selection.AgeRiskFilter} — الترتيب: {selection.SortColumn} {(selection.SortDescending ? "تنازلي" : "تصاعدي")}";

        ImmutableArray<StudentDto>.Builder studentsBuilder = ImmutableArray.CreateBuilder<StudentDto>(selection.Rows.Count);
        ImmutableArray<StudentPdfRow>.Builder pdfRowsBuilder = ImmutableArray.CreateBuilder<StudentPdfRow>(selection.Rows.Count);
        List<string> cycles = [];
        HashSet<string> seenCycles = new(StringComparer.Ordinal);
        int rowTextCharacters = 0;

        foreach (StudentDto row in selection.Rows)
        {
            StudentDto cloned = row with { };
            studentsBuilder.Add(cloned);

            var pdfRow = new StudentPdfRow(
                cloned.Code ?? "-",
                cloned.FullName ?? "-",
                cloned.Section ?? "-",
                StudentGender.Label(cloned.Gender),
                cloned.BirthDate ?? "-");
            pdfRowsBuilder.Add(pdfRow);

            rowTextCharacters += pdfRow.Code.Length
                + pdfRow.FullName.Length
                + pdfRow.Section.Length
                + pdfRow.Gender.Length
                + pdfRow.BirthDate.Length;

            if (!string.IsNullOrWhiteSpace(cloned.CycleCode) && seenCycles.Add(cloned.CycleCode))
            {
                cycles.Add(cloned.CycleCode);
            }
        }

        string cycle = string.Join(" + ", cycles);
        int totalCharacters = DocumentKind.Length
            + DocumentTitle.Length
            + safeYear.Length
            + filterContext.Length
            + DefaultSuggestedFileName.Length
            + cycle.Length
            + rowTextCharacters;

        ImmutableArray<AgeRiskPdfRow>.Builder ageRiskRows =
            ImmutableArray.CreateBuilder<AgeRiskPdfRow>();
        if (selection.Policy is not null)
        {
            foreach (StudentDto row in selection.Rows)
            {
                selection.AgeEvaluations.TryGetValue(row.Code, out StudentAgeEvaluation? evaluation);
                ageRiskRows.Add(AgeRiskPdfRow.From(row, evaluation, selection.Policy));
            }
        }

        return new StudentListDocumentSnapshot(
            studentsBuilder.ToImmutable(),
            pdfRowsBuilder.ToImmutable(),
            safeYear,
            classLabel,
            filterContext,
            cycle,
            capturedAt,
            showSeal,
            new PdfInputSize(pdfRowsBuilder.Count, totalCharacters),
            branding)
        {
            AgeRiskRows = ageRiskRows.ToImmutable(),
            AgeRiskPolicy = selection.Policy,
        };
    }

    public static StudentListDocumentSnapshot FromPrintRequest(
        StudentListPrintRequest request,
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

        return Capture(new StudentListDocumentSelection
        {
            Rows = request.Rows,
            DocumentSchoolYear = request.SchoolYear,
            SelectedClass = request.ClassLabel,
            SelectedLevel = string.Empty,
            SelectedGender = string.Empty,
            SearchText = string.Empty,
            SortColumn = null,
            SortDescending = false
        },
            new DateTimeOffset(request.PrintedAt), effectiveShowSeal, effectiveBranding);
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

    public StudentListPdfDocument ToPdfDocument() =>
        new(ToPdfMetadata(), PdfRows);

    public AgeRiskListPdfDocument ToAgeRiskPdfDocument() =>
        new(ToPdfMetadata() with
        {
            Title = "لائحة خطر تجاوز السن / التكرار",
            SuggestedFileName = "age-risk-students.pdf",
            Context = AgeRiskPolicy is { } policy
                ? $"{FilterContext} — {AgeRiskReportText.DescribeThresholds(policy)}"
                : FilterContext,
        }, AgeRiskRows);

    public StudentListPrintRequest ToPrintRequest() =>
        new(Students, ClassLabel, DocumentSchoolYear, CapturedAt.DateTime)
        {
            Branding = Branding,
            ShowSeal = ShowSeal,
            Snapshot = this,
        };
}
