using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using Pencil2.App.Common.Documents;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Staff;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Staff;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using Colors = QuestPDF.Helpers.Colors;

namespace Pencil2.App.Staff;

internal sealed class WorkCertificateDocument(
    WorkCertificate certificate, DocumentBrandingSnapshot branding, string title) : IDocument
{
    private const int MaxMinistryLogoHeightPx = DocumentBrandingSnapshot.DefaultLogoBasePx * SchoolIdentity.MaxScale / 100;
    private readonly record struct Field(string Label, string Value, bool IsCode = false);

    private static readonly string[] HireDateFormats = ["yyyy-MM-dd", "d/M/yyyy", "d-M-yyyy", "yyyy/M/d"];

    private bool IsFrench => certificate.Language == WorkCertificateLanguage.French;
    private float BodySpacing => branding.HasLetterheadLogos ? 0.65f : 1f;
    private TeacherGenderKind Gender => TeacherListPredicates.ClassifyGender(certificate.Gender);
    private (float Label, float Separator, float Value) FieldWidths => IsFrench
        ? (2.45f, 0.55f, 4.1f) : (1.55f, 0.75f, 4.4f);
    private string SchoolName => Value(branding.SchoolName);
    private string ReferenceLabel => IsFrench ? "N°" : "الرقم:";
    private string IssueDate => certificate.IssueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private string DirectorateLabel => IsFrench ? "Direction provinciale" : "مديرية";
    private string Delegation => IsFrench ? "Pour le directeur de l’académie et par délégation"
        : "عن مدير الأكاديمية وبتفويض منه";
    private string Signature => IsFrench ? "Signature et cachet du directeur de l’établissement"
        : "توقيع وخاتم مدير المؤسسة";

    private string Introduction => (IsFrench, Gender) switch
    {
        (true, TeacherGenderKind.Female) => "Le directeur de l’établissement atteste que Madame :",
        (true, TeacherGenderKind.Male) => "Le directeur de l’établissement atteste que Monsieur :",
        (true, _) => "La direction de l’établissement atteste les renseignements suivants :",
        (false, TeacherGenderKind.Female) => "يشهد مدير المؤسسة أن السيدة:",
        (false, TeacherGenderKind.Male) => "يشهد مدير المؤسسة أن السيد:",
        _ => "يشهد مدير المؤسسة بصحة البيانات الآتية:",
    };

    private string Workplace => (IsFrench, Gender) switch
    {
        (true, TeacherGenderKind.Male or TeacherGenderKind.Female) => $"Exerce ses fonctions à l’établissement : {SchoolName}",
        (true, _) => $"Établissement d’affectation : {SchoolName}",
        (false, TeacherGenderKind.Female) => $"تعمل بمؤسسة: {SchoolName}",
        (false, TeacherGenderKind.Male) => $"يعمل بمؤسسة: {SchoolName}",
        _ => $"مؤسسة العمل: {SchoolName}",
    };

    private string Purpose => (IsFrench, Gender) switch
    {
        (true, _) => "Cette attestation est délivrée à la demande de la personne intéressée pour servir et valoir ce que de droit.",
        (false, TeacherGenderKind.Female) => "وقد سُلّمت هذه الشهادة للمعنية بالأمر بطلب منها للإدلاء بها عند الاقتضاء.",
        (false, TeacherGenderKind.Male) => "وقد سُلّمت هذه الشهادة للمعني بالأمر بطلب منه للإدلاء بها عند الاقتضاء.",
        _ => "وقد سُلّمت هذه الشهادة بناءً على طلب المعني(ة) بالأمر للإدلاء بها عند الاقتضاء.",
    };

    private string IssuePlace => (IsFrench, string.IsNullOrWhiteSpace(branding.City)) switch
    {
        (true, true) => "Fait le",
        (true, false) => $"Fait à {branding.City.Trim()}, le",
        (false, true) => "حُرر في:",
        _ => $"حُرر بـ{branding.City.Trim()} في:",
    };

    private Field[] IdentityFields() =>
    [
        new(IsFrench ? "Nom et prénom" : "الاسم والنسب", certificate.EmployeeName),
        new(IsFrench ? "N° de la CIN" : "ر. ب. و.", Value(certificate.Cin), IsCode: true),
        new(IsFrench ? "Matricule" : "رقم التأجير", Value(certificate.Ppr), IsCode: true),
        new(IsFrench ? "Date de recrutement" : "تاريخ التوظيف", FormatHireDate(certificate.HireDate), IsCode: true),
    ];

    private Field[] AssignmentFields() =>
    [
        new(DirectorateLabel, Value(branding.Directorate)),
        new(IsFrench ? "Cadre" : "الإطار", Value(certificate.Cadre)),
        new(IsFrench ? "Fonction" : "المهمة", Value(certificate.Function)),
    ];

    public void Compose(IDocumentContainer container) => container.Page(page =>
    {
        page.Size(PageSizes.A4);
        page.Margin(12, Unit.Millimetre);
        page.PageColor(Colors.White);
        if (!IsFrench)
        {
            page.ContentFromRightToLeft();
        }

        page.DefaultTextStyle(style => style.FontFamily(PdfDocumentTheme.ArabicFontFamily)
            .FontSize(15).FontColor(Colors.Black));
        page.Content().Column(column =>
        {
            if (branding.HasLetterheadLogos)
            {
                column.Item().Element(header => PdfDocumentTheme.ComposeLetterhead(
                    header, branding, certificate.SchoolYear, MaxMinistryLogoHeightPx));
            }
            else
            {
                column.Item().AlignCenter().Text(SchoolName).FontSize(13).Bold();
                column.Item().PaddingTop(7).LineHorizontal(2).LineColor(Colors.Grey.Medium);
            }
            float spacing = BodySpacing;
            column.Item().PaddingHorizontal(24).Column(body =>
            {
                body.Item().PaddingTop(10 * spacing).Row(row =>
                {
                    row.Spacing(8);
                    row.AutoItem().Text(ReferenceLabel).Bold().Underline();
                    row.AutoItem().ContentFromLeftToRight().Text(certificate.Reference);
                });
                body.Item().PaddingTop(19 * spacing).AlignCenter().Text(title).FontSize(33).Bold().Underline();
                body.Item().PaddingTop(23 * spacing).Text(Introduction).Bold();
                body.Item().PaddingTop(12 * spacing).Element(item => ComposeFields(item, IdentityFields()));
                body.Item().PaddingTop(16 * spacing).Text(Workplace).Bold();
                body.Item().PaddingTop(12 * spacing).Element(item => ComposeFields(item, AssignmentFields()));
                body.Item().PaddingTop(26 * spacing).Text(Purpose).Bold();
                body.Item().PaddingTop(25 * spacing).ShowEntire().Row(row =>
                {
                    row.RelativeItem(1.1f).Row(date =>
                    {
                        date.Spacing(7);
                        date.AutoItem().MaxWidth(110).Text(IssuePlace).FontSize(12);
                        date.AutoItem().ContentFromLeftToRight().Text(IssueDate).FontSize(13);
                    });
                    row.RelativeItem(0.6f);
                    row.RelativeItem(1.3f).Column(signature =>
                    {
                        signature.Spacing(3);
                        signature.Item().AlignCenter().Text(Delegation).FontSize(12);
                        signature.Item().AlignCenter().Text(Signature).FontSize(12).Bold();
                    });
                });
            });
        });
    });

    private void ComposeFields(IContainer container, IEnumerable<Field> fields)
    {
        container.Table(table =>
        {
            table.ColumnsDefinition(columns =>
            {
                var widths = FieldWidths;
                columns.RelativeColumn(widths.Label);
                columns.RelativeColumn(widths.Separator);
                columns.RelativeColumn(widths.Value);
            });
            foreach (Field field in fields)
            {
                table.Cell().MinHeight(30).Text(field.Label);
                table.Cell().AlignCenter().Text(":");
                IContainer value = table.Cell();
                if (field.IsCode)
                {
                    value = value.ContentFromLeftToRight();
                    if (!IsFrench)
                    {
                        value = value.AlignRight();
                    }
                }
                value.Text(field.Value);
            }
        });
    }

    public FlowDocument BuildPrintDocument()
    {
        FlowDirection direction = IsFrench ? FlowDirection.LeftToRight : FlowDirection.RightToLeft;
        FlowDocument document = StaffFlowDocumentHelper.CreateDocument(
            direction, branding.HasLetterheadLogos ? 17 : 19, pagePadding: 38);
        if (branding.HasLetterheadLogos)
        {
            FlowDocumentBrandingBuilder.AddLetterhead(document, branding, documentSchoolYear: certificate.SchoolYear,
                maxMinistryLogoHeightPx: MaxMinistryLogoHeightPx);
        }
        else
        {
            document.Blocks.Add(new Paragraph(new Run(SchoolName))
            {
                TextAlignment = TextAlignment.Center, FontSize = 17, FontWeight = FontWeights.Bold,
                BorderBrush = System.Windows.Media.Brushes.Gray, BorderThickness = new Thickness(0, 0, 0, 2),
                Padding = new Thickness(0, 0, 0, 8), Margin = new Thickness(0, 0, 0, 13),
            });
        }
        double spacing = BodySpacing;
        double horizontalPadding = branding.HasLetterheadLogos ? 24 : 32;
        Section body = new() { Padding = new Thickness(horizontalPadding, 0, horizontalPadding, 0) };
        document.Blocks.Add(body);
        body.Blocks.Add(new Paragraph(new Bold(new Run(ReferenceLabel) { TextDecorations = TextDecorations.Underline }))
        {
            Inlines = { new Run("  "), StaffFlowDocumentHelper.LeftToRight(certificate.Reference) },
        });
        body.Blocks.Add(new Paragraph(new Run(title) { TextDecorations = TextDecorations.Underline })
        {
            TextAlignment = TextAlignment.Center, FontSize = 42, FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 20 * spacing, 0, 25 * spacing),
        });
        body.Blocks.Add(PrintParagraph(Introduction, 0));
        body.Blocks.Add(PrintFields(IdentityFields()));
        body.Blocks.Add(PrintParagraph(Workplace, 18 * spacing));
        body.Blocks.Add(PrintFields(AssignmentFields()));
        body.Blocks.Add(PrintParagraph(Purpose, 30 * spacing));

        Table footer = StaffFlowDocumentHelper.CreateStarTable([1.1, 0.6, 1.3]);
        footer.Margin = new Thickness(0, 25 * spacing, 0, 0);
        footer.FontSize = 16;
        TableRow row = new();
        footer.RowGroups[0].Rows.Add(row);
        row.Cells.Add(new TableCell(new Paragraph(new Run(IssuePlace))
        {
            Inlines = { new Run("  "), StaffFlowDocumentHelper.LeftToRight(IssueDate) },
        }));
        row.Cells.Add(new TableCell());
        row.Cells.Add(new TableCell(new Paragraph(new Run(Delegation))
        {
            TextAlignment = TextAlignment.Center, KeepTogether = true,
            Inlines = { new LineBreak(), new Bold(new Run(Signature)) },
        }));
        body.Blocks.Add(footer);
        return document;
    }

    private Table PrintFields(IEnumerable<Field> fields)
    {
        var widths = FieldWidths;
        Table table = StaffFlowDocumentHelper.CreateStarTable([widths.Label, widths.Separator, widths.Value]);
        foreach (Field field in fields)
        {
            TableRow row = new();
            row.Cells.Add(new TableCell(new Paragraph(new Run(field.Label))));
            row.Cells.Add(new TableCell(new Paragraph(new Run(":")) { TextAlignment = TextAlignment.Center }));
            Inline value = field.IsCode ? StaffFlowDocumentHelper.LeftToRight(field.Value) : new Run(field.Value);
            row.Cells.Add(new TableCell(new Paragraph(value)));
            table.RowGroups[0].Rows.Add(row);
        }
        return table;
    }

    private static Paragraph PrintParagraph(string value, double top) => new(new Run(value))
    {
        FontWeight = FontWeights.Bold, Margin = new Thickness(0, top, 0, 8), KeepWithNext = true,
    };

    private static string FormatHireDate(string? value) =>
        DateOnly.TryParseExact(value?.Trim(), HireDateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date)
            ? date.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture)
            : Value(value);

    private static string Value(string? text) => StaffFlowDocumentHelper.PlaceholderOrTrim(text);

    internal StaffOfficeDocument ToOfficeDocument() =>
        new(
            title,
            certificate.SchoolYear,
            $"{ReferenceLabel} {certificate.Reference}",
            $"{Introduction} — {Workplace} — {Purpose}",
            IsFrench ? ["Rubrique", "Information"] : ["البيان", "المعلومة"],
            IdentityFields().Concat(AssignmentFields()).Select(field => new[] { field.Label, field.Value }).ToArray(),
            [$"{IssuePlace} {IssueDate}", Delegation, Signature],
            IsFrench: IsFrench,
            Landscape: false,
            branding.SchoolName);
}
