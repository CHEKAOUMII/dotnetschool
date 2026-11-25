using System.Collections.Immutable;
using System.Globalization;
using Pencil2.App.Common.Documents;
using Pencil2.Application.Councils;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Pencil2.App.Councils.Documents;

public sealed record ClassCouncilPdfRow(
    string StudentCode,
    string StudentName,
    string SectionCode,
    string Term1Text,
    string Term2Text,
    string GeneralText,
    string ClassRankText,
    string LevelRankText,
    string MentionText,
    string DecisionText,
    string StatusText,
    string NotesText);

public sealed class ClassCouncilCollectivePdfDocument : ISealToggleablePdfDocument
{
    public ClassCouncilCollectivePdfDocument(
        PdfDocumentMetadata metadata,
        string termCode,
        ImmutableArray<ClassCouncilPdfRow> rows,
        ImmutableArray<ClassCouncilDecisionCategoryCount> summaryCounts)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        if (rows.IsDefaultOrEmpty)
        {
            throw new ArgumentException("Rows must not be empty.", nameof(rows));
        }

        Metadata = metadata;
        TermCode = termCode;
        Rows = rows;
        SummaryCounts = summaryCounts.IsDefault ? ImmutableArray<ClassCouncilDecisionCategoryCount>.Empty : summaryCounts;

        int charCount = metadata.Kind.Length + metadata.Title.Length + metadata.SchoolYear.Length
            + metadata.Context.Length + metadata.SuggestedFileName.Length + metadata.Cycle.Length
            + rows.Sum(r => r.StudentCode.Length + r.StudentName.Length + r.SectionCode.Length
                + r.Term1Text.Length + r.Term2Text.Length + r.GeneralText.Length
                + r.ClassRankText.Length + r.LevelRankText.Length + r.MentionText.Length
                + r.DecisionText.Length + r.StatusText.Length + r.NotesText.Length);
        InputSize = new(rows.Length, charCount);
    }

    public PdfDocumentMetadata Metadata { get; }
    public string TermCode { get; }
    public ImmutableArray<ClassCouncilPdfRow> Rows { get; }
    public ImmutableArray<ClassCouncilDecisionCategoryCount> SummaryCounts { get; }
    public PdfInputSize InputSize { get; }
    public bool CanToggleSeal => Metadata.Branding?.HasSeal == true;

    public ISealToggleablePdfDocument WithSeal(bool showSeal) =>
        new ClassCouncilCollectivePdfDocument(
            Metadata with
            {
                ShowSeal = showSeal,
                Branding = Metadata.Branding?.WithSeal(showSeal),
            },
            TermCode,
            Rows,
            SummaryCounts);

    public void Compose(IDocumentContainer container) => container.Page(page =>
    {
        PdfDocumentTheme.LandscapePage(page, Metadata);
        bool isTerm2 = TermCode == "2";
        string[] headers = isTerm2
            ? ["#", "رمز مسار", "الاسم الكامل", "الدورة 1", "الدورة 2", "المعدل العام", "رتبة القسم", "رتبة المستوى", "الميزة", "قرار المجلس", "الحالة"]
            : ["#", "رمز مسار", "الاسم الكامل", "معدل الدورة 1", "رتبة القسم", "رتبة المستوى", "الميزة", "قرار المجلس", "الحالة", "ملاحظات"];

        page.Content().Column(column =>
        {
            if (isTerm2 && SummaryCounts.Length > 0)
            {
                string summaryLine = string.Join("  |  ",
                    SummaryCounts.Select(c => $"{c.DecisionLabel}: {c.Count}"));
                column.Item().PaddingBottom(6).Background(Colors.Grey.Lighten4).Padding(5)
                    .Text($"ملخص قرارات المجلس: {summaryLine}")
                    .FontSize(8.5f);
            }

            column.Item().Table(table =>
            {
                table.ColumnsDefinition(columns =>
                {
                    if (isTerm2)
                    {
                        columns.RelativeColumn(0.45f);
                        columns.RelativeColumn(1.1f);
                        columns.RelativeColumn(2.1f);
                        columns.RelativeColumn(0.8f);
                        columns.RelativeColumn(0.8f);
                        columns.RelativeColumn(0.85f);
                        columns.RelativeColumn(0.75f);
                        columns.RelativeColumn(0.8f);
                        columns.RelativeColumn(0.95f);
                        columns.RelativeColumn(1.6f);
                        columns.RelativeColumn(0.95f);
                    }
                    else
                    {
                        columns.RelativeColumn(0.45f);
                        columns.RelativeColumn(1.15f);
                        columns.RelativeColumn(2.2f);
                        columns.RelativeColumn(0.95f);
                        columns.RelativeColumn(0.8f);
                        columns.RelativeColumn(0.85f);
                        columns.RelativeColumn(1.0f);
                        columns.RelativeColumn(1.6f);
                        columns.RelativeColumn(0.95f);
                        columns.RelativeColumn(1.4f);
                    }
                });

                table.Header(header =>
                {
                    foreach (string label in headers)
                    {
                        header.Cell().Element(PdfDocumentTheme.TableHeader).Text(label).FontSize(8.5f);
                    }
                });

                for (int i = 0; i < Rows.Length; i++)
                {
                    ClassCouncilPdfRow r = Rows[i];
                    string[] values = isTerm2
                        ? [
                            (i + 1).ToString(CultureInfo.InvariantCulture),
                            r.StudentCode,
                            r.StudentName,
                            r.Term1Text,
                            r.Term2Text,
                            r.GeneralText,
                            r.ClassRankText,
                            r.LevelRankText,
                            r.MentionText,
                            r.DecisionText,
                            r.StatusText,
                          ]
                        : [
                            (i + 1).ToString(CultureInfo.InvariantCulture),
                            r.StudentCode,
                            r.StudentName,
                            r.Term1Text,
                            r.ClassRankText,
                            r.LevelRankText,
                            r.MentionText,
                            r.DecisionText,
                            r.StatusText,
                            r.NotesText,
                          ];

                    foreach (string value in values)
                    {
                        table.Cell().Element(PdfDocumentTheme.TableCell)
                            .Text(string.IsNullOrWhiteSpace(value) ? "—" : value)
                            .FontSize(8.2f);
                    }
                }
            });

            PdfDocumentTheme.ComposeApprovalFooter(column, Metadata);
        });
    });
}

public sealed class ClassCouncilIndividualPdfDocument : ISealToggleablePdfDocument
{
    private static readonly string[] HistoryHeaders =
        ["السنة الدراسية", "القسم", "المستوى", "المعدل العام", "القرار"];
    public ClassCouncilIndividualPdfDocument(
        PdfDocumentMetadata metadata,
        string termCode,
        ClassCouncilStudentRowDto student)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(student);

        Metadata = metadata;
        TermCode = termCode;
        Student = student;

        int charCount = metadata.Title.Length + metadata.SchoolYear.Length + metadata.Context.Length
            + student.StudentCode.Length + student.StudentName.Length + (student.DecisionLabel?.Length ?? 0)
            + (student.CouncilNote?.Length ?? 0) + (student.OverrideReason?.Length ?? 0);
        InputSize = new(1 + student.History.Count, charCount);
    }

    public PdfDocumentMetadata Metadata { get; }
    public string TermCode { get; }
    public ClassCouncilStudentRowDto Student { get; }
    public PdfInputSize InputSize { get; }
    public bool CanToggleSeal => Metadata.Branding?.HasSeal == true;

    public ISealToggleablePdfDocument WithSeal(bool showSeal) =>
        new ClassCouncilIndividualPdfDocument(
            Metadata with
            {
                ShowSeal = showSeal,
                Branding = Metadata.Branding?.WithSeal(showSeal),
            },
            TermCode,
            Student);

    public void Compose(IDocumentContainer container) => container.Page(page =>
    {
        PdfDocumentTheme.PortraitPage(page, Metadata);
        page.Content().Column(column =>
        {
            column.Item().Border(0.75f).BorderColor(Colors.Grey.Medium).Padding(10).Column(card =>
            {
                card.Item().Text($"التلميذ(ة): {Student.StudentName}  ({Student.StudentCode})").FontSize(12).Bold();
                card.Item().PaddingTop(4).Text($"القسم: {Student.SectionCode}   |   المستوى: {Student.LevelCode ?? "—"}").FontSize(10);
                card.Item().PaddingTop(4).Text(
                    TermCode == "2"
                        ? $"معدل الدورة 1: {Student.Term1Text}   |   معدل الدورة 2: {Student.Term2Text}   |   المعدل العام: {Student.GeneralText}"
                        : $"معدل الدورة 1: {Student.Term1Text}")
                    .FontSize(10);
                card.Item().PaddingTop(4).Text(
                    $"رتبة القسم: {FormatRank(Student.ClassRank, Student.ClassCohortSize, Student.IsClassTie)}   |   رتبة المستوى: {FormatRank(Student.LevelRank, Student.LevelCohortSize, Student.IsLevelTie)}")
                    .FontSize(10);
                card.Item().PaddingTop(4).Text(
                    $"الميزة: {Student.Mention ?? "—"}   |   المؤشر الحسابي: {Student.PassingText ?? "—"}")
                    .FontSize(10);
            });

            column.Item().PaddingTop(12).Border(0.75f).BorderColor(Colors.Grey.Medium).Padding(10).Column(dec =>
            {
                dec.Item().Text("قرار مجلس القسم").FontSize(12).Bold();
                dec.Item().PaddingTop(4).Text($"القرار: {Student.DecisionLabel ?? "غير مسجل"}").FontSize(11).Bold();
                dec.Item().PaddingTop(3).Text(
                    $"الوضعية: {StatusLabel(Student.DecisionState)} (الإصدار #{Student.Revision})")
                    .FontSize(9.5f);

                if (Student.ApprovedByName is not null && Student.ApprovedAt is { } approvedAt)
                {
                    dec.Item().PaddingTop(3).Text(
                        $"معتمد من طرف: {Student.ApprovedByName} بتاريخ {approvedAt.ToLocalTime():dd/MM/yyyy HH:mm}")
                        .FontSize(9f);
                }

                if (Student.IsOverride && !string.IsNullOrWhiteSpace(Student.OverrideReason))
                {
                    dec.Item().PaddingTop(3).Text($"سبب التجاوز: {Student.OverrideReason}").FontSize(9f);
                }

                if (!string.IsNullOrWhiteSpace(Student.RevisionReason))
                {
                    dec.Item().PaddingTop(3).Text($"سبب المراجعة: {Student.RevisionReason}").FontSize(9f);
                }

                if (!string.IsNullOrWhiteSpace(Student.CouncilNote))
                {
                    dec.Item().PaddingTop(3).Text($"ملاحظة المجلس: {Student.CouncilNote}").FontSize(9f);
                }
            });

            if (TermCode == "2" && Student.History.Count > 0)
            {
                column.Item().PaddingTop(12).Text("سجل التمدرس المتاح للسنوات السابقة").FontSize(11).Bold();
                column.Item().PaddingTop(4).Table(table =>
                {
                    table.ColumnsDefinition(cols =>
                    {
                        cols.RelativeColumn(1f);
                        cols.RelativeColumn(1.2f);
                        cols.RelativeColumn(1.4f);
                        cols.RelativeColumn(1f);
                        cols.RelativeColumn(1.5f);
                    });

                    table.Header(h =>
                    {
                        foreach (string title in HistoryHeaders)
                        {
                            h.Cell().Element(PdfDocumentTheme.TableHeader).Text(title).FontSize(8.5f);
                        }
                    });

                    foreach (ClassCouncilHistoryEntry item in Student.History)
                    {
                        table.Cell().Element(PdfDocumentTheme.TableCell).Text(item.SchoolYear).FontSize(8.5f);
                        table.Cell().Element(PdfDocumentTheme.TableCell).Text(item.Section ?? "—").FontSize(8.5f);
                        table.Cell().Element(PdfDocumentTheme.TableCell).Text(string.IsNullOrWhiteSpace(item.Level) ? "—" : item.Level).FontSize(8.5f);
                        table.Cell().Element(PdfDocumentTheme.TableCell).Text(item.GeneralAverage?.ToString("F2", CultureInfo.InvariantCulture) ?? "—").FontSize(8.5f);
                        table.Cell().Element(PdfDocumentTheme.TableCell).Text(item.DecisionLabel ?? "—").FontSize(8.5f);
                    }
                });
            }

            PdfDocumentTheme.ComposeApprovalFooter(column, Metadata);
        });
    });

    internal static string FormatRank(int? rank, int cohortSize, bool isTie) =>
        rank is { } r
            ? isTie ? $"{r} / {cohortSize} (تعادل)" : $"{r} / {cohortSize}"
            : "—";

    internal static string StatusLabel(string state) => state switch
    {
        "approved" => "معتمد",
        "draft" => "مسودة مراجعة",
        "superseded" => "مُراجَع",
        _ => "في الانتظار",
    };
}
