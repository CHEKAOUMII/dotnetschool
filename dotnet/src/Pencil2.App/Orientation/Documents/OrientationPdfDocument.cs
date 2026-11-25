using System.Collections.Immutable;
using System.Globalization;
using Pencil2.App.Common.Documents;
using Pencil2.Application.Profile;
using Pencil2.Application.SettingsMin;
using Pencil2.Domain.Profile;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace Pencil2.App.Orientation.Documents;

public sealed record OrientationPdfRow(
    string StudentCode,
    string FullName,
    string Section,
    string OriginStream,
    string Choice1Display,
    string Choice2Display,
    string AssignedStreamDisplay,
    string ReceivingInstitution,
    string StatusLabel,
    string DeviationReason,
    bool IsTransferred);

public sealed record OrientationDocumentSnapshot(
    ImmutableArray<OrientationPdfRow> Rows,
    ImmutableArray<OrientationCaseDto> SourceCases,
    OrientationKpiSummary Summary,
    IReadOnlyDictionary<string, string> StreamLabels,
    OrientationExportGroupMode GroupMode,
    string DocumentSchoolYear,
    string CycleCode,
    string CycleLabel,
    string CurrentSchoolName,
    string FilterContext,
    DateTimeOffset CapturedAt,
    bool ShowSeal,
    PdfInputSize InputSize,
    DocumentBrandingSnapshot? Branding = null) : IDocumentOutputSnapshot
{
    public const string DocumentKind = "students-orientation";
    public const string DocumentTitle = "قرارات التوجيه";
    public const string DefaultSuggestedFileName = "orientation-decisions.pdf";

    public int RowCount => Rows.Length;

    public PdfDocumentMetadata ToPdfMetadata() => new()
    {
        Kind = DocumentKind,
        Title = DocumentTitle,
        SchoolYear = DocumentSchoolYear,
        Context = FilterContext,
        CapturedAt = CapturedAt,
        SuggestedFileName = DefaultSuggestedFileName,
        Cycle = CycleLabel,
        IsDraft = false,
        RowCount = Rows.Length,
        Branding = Branding,
        ShowSeal = ShowSeal,
    };

    public static OrientationDocumentSnapshot Capture(
        string schoolYear,
        string cycleCode,
        string cycleLabel,
        string currentSchoolName,
        OrientationExportGroupMode groupMode,
        string filterContext,
        IReadOnlyList<OrientationCaseDto> cases,
        OrientationKpiSummary summary,
        IReadOnlyDictionary<string, string> streamLabels,
        DateTimeOffset capturedAt,
        bool showSeal,
        DocumentBrandingSnapshot? branding = null)
    {
        ArgumentNullException.ThrowIfNull(cases);
        ArgumentNullException.ThrowIfNull(summary);
        ArgumentNullException.ThrowIfNull(streamLabels);

        ImmutableArray<OrientationPdfRow>.Builder rowsBuilder =
            ImmutableArray.CreateBuilder<OrientationPdfRow>(cases.Count);
        int textChars = 0;

        foreach (OrientationCaseDto item in cases)
        {
            string c1 = FormatChoice(item.Choice1, item.Choice1Institution, streamLabels);
            string c2 = FormatChoice(item.Choice2, item.Choice2Institution, streamLabels);
            string assigned = FormatStream(item.AssignedStream, streamLabels);
            string inst = string.IsNullOrWhiteSpace(item.ReceivingInstitution) ? "—" : item.ReceivingInstitution!;
            string status = OrientationDecisionStatusCodes.ToArabicLabel(item.DecisionStatus);
            string deviation = string.IsNullOrWhiteSpace(item.DeviationReason) ? "—" : item.DeviationReason!;

            var row = new OrientationPdfRow(
                item.StudentCode,
                item.FullName,
                string.IsNullOrWhiteSpace(item.Section) ? "—" : item.Section!,
                FormatStream(item.OriginStream, streamLabels),
                c1,
                c2,
                assigned,
                inst,
                status,
                deviation,
                item.IsTransferred);

            rowsBuilder.Add(row);
            textChars += row.StudentCode.Length + row.FullName.Length + row.Section.Length
                + row.OriginStream.Length + row.Choice1Display.Length + row.Choice2Display.Length
                + row.AssignedStreamDisplay.Length + row.ReceivingInstitution.Length
                + row.StatusLabel.Length + row.DeviationReason.Length;
        }

        string safeContext = string.IsNullOrWhiteSpace(filterContext) ? "كل التلاميذ" : filterContext.Trim();
        var inputSize = new PdfInputSize(
            cases.Count,
            DocumentKind.Length + DocumentTitle.Length + schoolYear.Length + safeContext.Length
            + DefaultSuggestedFileName.Length + cycleLabel.Length + textChars);

        return new OrientationDocumentSnapshot(
            rowsBuilder.MoveToImmutable(),
            [.. cases],
            summary,
            streamLabels,
            groupMode,
            schoolYear,
            cycleCode,
            cycleLabel,
            currentSchoolName,
            safeContext,
            capturedAt,
            showSeal,
            inputSize,
            branding);
    }

    public static string FormatStream(string? code, IReadOnlyDictionary<string, string> streamLabels)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return "—";
        }

        string trimmed = code.Trim();
        return streamLabels.TryGetValue(trimmed, out string? label) ? $"{label} ({trimmed})" : trimmed;
    }

    public static string FormatChoice(
        string? stream,
        string? institution,
        IReadOnlyDictionary<string, string> streamLabels)
    {
        if (string.IsNullOrWhiteSpace(stream) && string.IsNullOrWhiteSpace(institution))
        {
            return "—";
        }

        string s = FormatStream(stream, streamLabels);
        return string.IsNullOrWhiteSpace(institution) ? s : $"{s} — {institution.Trim()}";
    }
}

public sealed class OrientationPdfDocument : ISealToggleablePdfDocument
{
    private static readonly string[] Headers =
    [
        "#",
        "رمز مسار",
        "الاسم الكامل",
        "القسم",
        "الرغبة 1",
        "الرغبة 2",
        "المسلك النهائي",
        "مؤسسة الاستقبال",
        "الحالة",
        "سبب الاختلاف",
    ];

    public OrientationPdfDocument(OrientationDocumentSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.Rows.IsDefaultOrEmpty)
        {
            throw new ArgumentException("Orientation PDF rows must not be empty.", nameof(snapshot));
        }

        Snapshot = snapshot;
        Metadata = snapshot.ToPdfMetadata();
        InputSize = snapshot.InputSize;
    }

    public OrientationDocumentSnapshot Snapshot { get; }
    public PdfDocumentMetadata Metadata { get; }
    public PdfInputSize InputSize { get; }
    public bool CanToggleSeal => Metadata.Branding?.HasSeal == true;

    public ISealToggleablePdfDocument WithSeal(bool showSeal) =>
        new OrientationPdfDocument(Snapshot with
        {
            ShowSeal = showSeal,
            Branding = Metadata.Branding?.WithSeal(showSeal),
        });

    public void Compose(IDocumentContainer container) => container.Page(page =>
    {
        PdfDocumentTheme.LandscapePage(page, Metadata);
        page.Content().Column(column =>
        {
            column.Spacing(8);

            // KPI summary strip
            column.Item().Row(row =>
            {
                AddStatCell(row, "المجموع", Snapshot.Summary.TotalStudents);
                AddStatCell(row, "بدون طلب", Snapshot.Summary.NoRequestCount);
                AddStatCell(row, "قيد المراجعة", Snapshot.Summary.UnderReviewCount);
                AddStatCell(row, "معتمد", Snapshot.Summary.ApprovedCount);
                AddStatCell(row, "منتقلون", Snapshot.Summary.TransferredCount);
            });

            int globalIndex = 1;
            foreach (IGrouping<string, (OrientationCaseDto Case, OrientationPdfRow Row)> group in GroupRows())
            {
                if (Snapshot.GroupMode != OrientationExportGroupMode.FilteredList)
                {
                    column.Item().PaddingTop(4).Text($"{group.Key} ({group.Count()})").Bold();
                }

                column.Item().Table(table =>
                {
                    table.ColumnsDefinition(columns =>
                    {
                        columns.RelativeColumn(0.4f); // #
                        columns.RelativeColumn(1.1f); // code
                        columns.RelativeColumn(1.7f); // name
                        columns.RelativeColumn(0.9f); // section
                        columns.RelativeColumn(1.6f); // c1
                        columns.RelativeColumn(1.5f); // c2
                        columns.RelativeColumn(1.5f); // assigned
                        columns.RelativeColumn(1.4f); // inst
                        columns.RelativeColumn(0.9f); // status
                        columns.RelativeColumn(1.3f); // deviation
                    });

                    table.Header(header =>
                    {
                        foreach (string label in Headers)
                        {
                            header.Cell().Element(PdfDocumentTheme.TableHeader).Text(label);
                        }
                    });

                    foreach ((_, OrientationPdfRow r) in group)
                    {
                        string[] values =
                        [
                            (globalIndex++).ToString(CultureInfo.InvariantCulture),
                            r.StudentCode,
                            r.FullName,
                            r.Section,
                            r.Choice1Display,
                            r.Choice2Display,
                            r.AssignedStreamDisplay,
                            r.ReceivingInstitution,
                            r.StatusLabel,
                            r.DeviationReason,
                        ];

                        foreach (string value in values)
                        {
                            table.Cell().Element(PdfDocumentTheme.TableCell).Text(value);
                        }
                    }
                });
            }

            if (Snapshot.Summary.StreamStats.Count > 0)
            {
                column.Item().PaddingTop(8).Text("توزيع المسالك النهائية").Bold();
                column.Item().Table(statsTable =>
                {
                    statsTable.ColumnsDefinition(c =>
                    {
                        c.RelativeColumn(3);
                        c.RelativeColumn(1);
                    });

                    statsTable.Header(h =>
                    {
                        h.Cell().Element(PdfDocumentTheme.TableHeader).Text("المسلك النهائي");
                        h.Cell().Element(PdfDocumentTheme.TableHeader).Text("العدد");
                    });

                    foreach (OrientationStreamStat stat in Snapshot.Summary.StreamStats)
                    {
                        statsTable.Cell().Element(PdfDocumentTheme.TableCell).Text($"{stat.StreamLabel} ({stat.StreamCode})");
                        statsTable.Cell().Element(PdfDocumentTheme.TableCell).Text(stat.Count.ToString(CultureInfo.InvariantCulture));
                    }
                });
            }

            PdfDocumentTheme.ComposeApprovalFooter(column, Metadata);
        });
    });

    private IEnumerable<IGrouping<string, (OrientationCaseDto Case, OrientationPdfRow Row)>> GroupRows()
    {
        IEnumerable<(OrientationCaseDto Case, OrientationPdfRow Row)> paired =
            Snapshot.SourceCases.Zip(Snapshot.Rows, (c, r) => (c, r));

        return Snapshot.GroupMode switch
        {
            OrientationExportGroupMode.ByClass => paired.GroupBy(p => string.IsNullOrWhiteSpace(p.Case.Section) ? "بدون قسم" : p.Case.Section!),
            OrientationExportGroupMode.ByStream => paired.GroupBy(p => OrientationDocumentSnapshot.FormatStream(p.Case.AssignedStream, Snapshot.StreamLabels)),
            OrientationExportGroupMode.ByReceivingInstitution => paired.GroupBy(p => string.IsNullOrWhiteSpace(p.Case.ReceivingInstitution) ? "غير محددة" : p.Case.ReceivingInstitution!),
            _ => paired.GroupBy(_ => "الكل"),
        };
    }

    private static void AddStatCell(RowDescriptor row, string label, int value)
    {
        row.RelativeItem().Border(0.5f).Padding(4).Column(col =>
        {
            col.Item().Text(label).FontSize(8);
            col.Item().Text(value.ToString(CultureInfo.InvariantCulture)).Bold().FontSize(11);
        });
    }
}
