using System.Globalization;
using Pencil2.App.Common.Documents;
using Pencil2.Application.Grades;
using Pencil2.Application.SettingsMin;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Pencil2.App.Grades.Documents;

public sealed class PeriodicGradeSheetPdfDocument : ISealToggleablePdfDocument
{
    public PeriodicGradeSheetPdfDocument(
        PdfDocumentMetadata metadata,
        PeriodicGradeSheetDocumentData data)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(data);
        if (data.Students.Count == 0)
        {
            throw new ArgumentException("Students must not be empty.", nameof(data));
        }

        Metadata = metadata;
        Data = data;

        int textChars = metadata.Kind.Length
            + metadata.Title.Length
            + metadata.SchoolYear.Length
            + metadata.Context.Length
            + metadata.SuggestedFileName.Length
            + metadata.Cycle.Length
            + data.Section.Length
            + (data.SubjectLabel?.Length ?? 0)
            + (data.TeacherName?.Length ?? 0)
            + data.Columns.Sum(c => c.Header.Length)
            + data.Students.Sum(s => s.StudentCode.Length + s.FullName.Length);

        InputSize = new PdfInputSize(data.Students.Count, textChars);
    }

    public PdfDocumentMetadata Metadata { get; }
    public PeriodicGradeSheetDocumentData Data { get; }
    public PdfInputSize InputSize { get; }
    public bool CanToggleSeal => Metadata.Branding?.HasSeal == true;

    public static PdfDocumentMetadata CreateMetadata(
        PeriodicGradeSheetDocumentData data,
        DocumentBrandingSnapshot? branding = null,
        bool showSeal = false)
    {
        ArgumentNullException.ThrowIfNull(data);

        string subjectPart = string.IsNullOrWhiteSpace(data.SubjectLabel)
            ? "ورقة عامة"
            : data.SubjectLabel.Trim();
        string safeSection = SanitizeFileSegment(data.Section);
        string safeYear = SanitizeFileSegment(data.SchoolYear);
        string context = $"{data.Section} — {data.SemesterLabel} — {subjectPart}";

        return new PdfDocumentMetadata
        {
            Kind = "periodic-grade-sheet",
            Title = "ورقة التنقيط الدورية",
            SchoolYear = data.SchoolYear,
            Context = context,
            CapturedAt = data.GeneratedAt,
            SuggestedFileName = $"ورقة_التنقيط_{safeSection}_د{data.SemesterCode}_{safeYear}.pdf",
            Cycle = data.CycleLabel,
            IsDraft = false,
            RowCount = data.Students.Count,
            Branding = branding,
            ShowSeal = showSeal,
        };
    }

    public ISealToggleablePdfDocument WithSeal(bool showSeal) =>
        new PeriodicGradeSheetPdfDocument(
            Metadata with
            {
                ShowSeal = showSeal,
                Branding = Metadata.Branding?.WithSeal(showSeal),
            },
            Data);

    public void Compose(IDocumentContainer container) => container.Page(page =>
    {
        bool landscape = Data.Columns.Count > 5;
        if (landscape)
        {
            PdfDocumentTheme.LandscapePage(page, Metadata);
        }
        else
        {
            PdfDocumentTheme.PortraitPage(page, Metadata);
        }

        bool includeNotesColumn = Data.Columns.Count <= 6;

        page.Content().Column(column =>
        {
            column.Item().PaddingBottom(8).Border(0.5f).BorderColor(Colors.Grey.Medium)
                .Background(Colors.Grey.Lighten4).Padding(6).Column(info =>
                {
                    info.Item().Row(row =>
                    {
                        row.RelativeItem().Text($"القسم: {Data.Section}").FontSize(9).Bold();
                        row.RelativeItem().Text($"المستوى: {Data.LevelLabel ?? "غير محدد"}").FontSize(9);
                        row.RelativeItem().Text($"الدورة: {Data.SemesterLabel}").FontSize(9).Bold();
                    });
                    info.Item().PaddingTop(4).Row(row =>
                    {
                        string subjectDisplay = string.IsNullOrWhiteSpace(Data.SubjectLabel)
                            ? "............................"
                            : Data.SubjectLabel.Trim();
                        string teacherDisplay = string.IsNullOrWhiteSpace(Data.TeacherName)
                            ? "............................"
                            : Data.TeacherName.Trim();
                        row.RelativeItem().Text($"المادة: {subjectDisplay}").FontSize(9);
                        row.RelativeItem().Text($"الأستاذ(ة): {teacherDisplay}").FontSize(9);
                        row.RelativeItem().Text($"عدد الفروض: {Data.ExamCount}").FontSize(9);
                    });
                });

            column.Item().Table(table =>
            {
                table.ColumnsDefinition(columns =>
                {
                    columns.RelativeColumn(0.45f); // #
                    columns.RelativeColumn(1.25f); // Massar
                    columns.RelativeColumn(2.4f);  // Full name
                    foreach (PeriodicGradeSheetColumn _ in Data.Columns)
                    {
                        columns.RelativeColumn(0.95f);
                    }

                    if (includeNotesColumn)
                    {
                        columns.RelativeColumn(1.1f);
                    }
                });

                table.Header(header =>
                {
                    header.Cell().Element(PdfDocumentTheme.TableHeader).AlignCenter().Text("#");
                    header.Cell().Element(PdfDocumentTheme.TableHeader).AlignCenter().Text("رمز مسار");
                    header.Cell().Element(PdfDocumentTheme.TableHeader).AlignCenter().Text("الاسم الكامل");
                    foreach (PeriodicGradeSheetColumn col in Data.Columns)
                    {
                        header.Cell().Element(PdfDocumentTheme.TableHeader).AlignCenter().Text(col.Header);
                    }

                    if (includeNotesColumn)
                    {
                        header.Cell().Element(PdfDocumentTheme.TableHeader).AlignCenter().Text("ملاحظات");
                    }
                });

                foreach (PeriodicGradeSheetStudentRow student in Data.Students)
                {
                    table.Cell().Element(RowCell).AlignCenter()
                        .Text(student.OrderNumber.ToString(CultureInfo.InvariantCulture));
                    table.Cell().Element(RowCell).AlignCenter()
                        .Text(string.IsNullOrEmpty(student.StudentCode) ? "-" : student.StudentCode);
                    table.Cell().Element(RowCell).AlignRight()
                        .Text(string.IsNullOrEmpty(student.FullName) ? "-" : student.FullName);

                    foreach (PeriodicGradeSheetColumn _ in Data.Columns)
                    {
                        table.Cell().Element(RowCell).Text(string.Empty);
                    }

                    if (includeNotesColumn)
                    {
                        table.Cell().Element(RowCell).Text(string.Empty);
                    }
                }
            });

            if (Data.IncludeGuardianSignature)
            {
                column.Item().PaddingTop(14).ShowEntire().Row(row =>
                {
                    row.RelativeItem().AlignCenter().Column(sig =>
                    {
                        sig.Item().AlignCenter().Text("توقيع الأستاذ(ة)").FontSize(9.5f).Bold();
                        sig.Item().PaddingTop(18).AlignCenter().Text("............................").FontSize(9);
                    });
                    row.RelativeItem().AlignCenter().Column(sig =>
                    {
                        sig.Item().AlignCenter().Text("توقيع الحارس العام").FontSize(9.5f).Bold();
                        sig.Item().PaddingTop(18).AlignCenter().Text("............................").FontSize(9);
                    });
                });
            }

            PdfDocumentTheme.ComposeApprovalFooter(column, Metadata);
        });
    });

    private static IContainer RowCell(IContainer container) =>
        PdfDocumentTheme.TableCell(container).MinHeight(18f);

    private static string SanitizeFileSegment(string value)
    {
        string trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return "sheet";
        }

        char[] invalid = Path.GetInvalidFileNameChars();
        char[] chars = trimmed.Select(ch => invalid.Contains(ch) || ch == '/' || ch == '\\' ? '_' : ch).ToArray();
        return new string(chars);
    }
}
