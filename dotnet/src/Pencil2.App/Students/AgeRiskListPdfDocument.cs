using System.Collections.Immutable;
using Pencil2.App.Common.Documents;
using Pencil2.Application.Students;
using Pencil2.Domain.Profile;
using Pencil2.Domain.Students;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace Pencil2.App.Students;

public sealed record AgeRiskPdfRow(
    string Code,
    string FullName,
    string Section,
    string Level,
    int? Age,
    int? AgeGap,
    int CurrentLevelRepetitions,
    int TotalObservedRepetitions,
    string RiskLevel,
    string CompulsoryStatus)
{
    public bool HistoryAvailable { get; init; } = true;
    public string RepetitionText => HistoryAvailable
        ? $"{CurrentLevelRepetitions}/{TotalObservedRepetitions}"
        : AgeRiskReportText.RepetitionUnavailable;

    public static AgeRiskPdfRow From(
        StudentDto student,
        StudentAgeEvaluation? evaluation,
        LevelAgePolicy? policy)
    {
        int cutoff = policy?.CompulsorySchoolingMaxAge
            ?? LevelAgePolicy.DefaultCompulsorySchoolingMaxAge;
        bool configured = cutoff != LevelAgePolicy.DefaultCompulsorySchoolingMaxAge;
        evaluation ??= new(
            EducationLevelStageResolver.Canonicalize(student.Level, student.CycleCode),
            null, false, null, null, CompulsorySchoolingStatus.Unknown,
            false, 0, 0, null, null, null, "خارج نطاق الخطر النشط");
        return new(
            student.Code,
            student.FullName,
            student.Section ?? "—",
            evaluation.CanonicalLevelKey ?? "—",
            evaluation.Age,
            evaluation.AgeGap,
            evaluation.CurrentLevelRepetitions,
            evaluation.TotalObservedRepetitions,
            evaluation.FinalRiskLevel.HasValue
                ? RiskLevelLabels.Label(evaluation.FinalRiskLevel.Value)
                : "غير متاح",
            evaluation.CompulsoryStatus switch
            {
                CompulsorySchoolingStatus.WithinCompulsoryAge =>
                    configured
                        ? $"ضمن الحد المبلّغ المضبوط (≤ {cutoff})"
                        : $"ضمن السن الإلزامي للتمدرس (≤ {cutoff})",
                CompulsorySchoolingStatus.PastCompulsoryAge =>
                    configured
                        ? $"فوق الحد المبلّغ المضبوط (> {cutoff})"
                        : $"فوق سن التمدرس الإلزامي (> {cutoff})",
                _ => "غير معروف",
            })
        {
            HistoryAvailable = evaluation.HistoryAvailable,
        };
    }
}

public sealed class AgeRiskListPdfDocument : ISealToggleablePdfDocument
{
    private static readonly string[] Headers =
        ["#", "رمز مسار", "الاسم", "المستوى", "القسم", "السن (الفارق)", "التكرار", "الخطر", "وضع الحد المبلّغ"];

    public AgeRiskListPdfDocument(
        PdfDocumentMetadata metadata,
        ImmutableArray<AgeRiskPdfRow> rows)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        if (rows.IsDefaultOrEmpty)
        {
            throw new ArgumentException("Rows must not be empty.", nameof(rows));
        }

        Metadata = metadata;
        Rows = rows;
        InputSize = new(rows.Length, metadata.Context.Length
            + rows.Sum(row => row.Code.Length + row.FullName.Length + row.CompulsoryStatus.Length));
    }

    public PdfDocumentMetadata Metadata { get; }
    public ImmutableArray<AgeRiskPdfRow> Rows { get; }
    public PdfInputSize InputSize { get; }
    public bool CanToggleSeal => Metadata.Branding?.HasSeal == true;

    public ISealToggleablePdfDocument WithSeal(bool showSeal) =>
        new AgeRiskListPdfDocument(
            Metadata with
            {
                ShowSeal = showSeal,
                Branding = Metadata.Branding?.WithSeal(showSeal),
            },
            Rows);

    public void Compose(IDocumentContainer container) => container.Page(page =>
    {
        PdfDocumentTheme.PortraitPage(page, Metadata);
        page.Content().Column(column =>
        {
            column.Item().Table(table =>
            {
                table.ColumnsDefinition(columns =>
                {
                    columns.RelativeColumn(0.45f);
                    columns.RelativeColumn(1.1f);
                    columns.RelativeColumn(2.1f);
                    columns.RelativeColumn(0.9f);
                    columns.RelativeColumn(0.9f);
                    columns.RelativeColumn(1f);
                    columns.RelativeColumn(1f);
                    columns.RelativeColumn(0.8f);
                    columns.RelativeColumn(1.8f);
                });
                table.Header(header =>
                {
                    foreach (string headerText in Headers)
                    {
                        header.Cell().Element(PdfDocumentTheme.TableHeader).Text(headerText);
                    }
                });

                for (int index = 0; index < Rows.Length; index++)
                {
                    AgeRiskPdfRow row = Rows[index];
                    string age = row.Age.HasValue
                        ? row.Age.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)
                        : "—";
                    if (row.AgeGap.HasValue)
                    {
                        age += $" ({row.AgeGap.Value:+0;-0;0})";
                    }

                    string[] values =
                    [
                        (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
                        row.Code,
                        row.FullName,
                        row.Level,
                        row.Section,
                        age,
                        row.RepetitionText,
                        row.RiskLevel,
                        row.CompulsoryStatus,
                    ];
                    foreach (string value in values)
                    {
                        table.Cell().Element(PdfDocumentTheme.TableCell).Text(value);
                    }
                }
            });
            PdfDocumentTheme.ComposeApprovalFooter(column, Metadata);
        });
    });
}
