using System.Globalization;
using System.IO;
using System.Windows.Documents;
using Pencil2.App.Common.Documents;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Staff;
using Pencil2.Domain.Common;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;
using QuestPDF.Infrastructure;

namespace Pencil2.App.Staff;

internal interface IStaffDocument
{
    string Kind { get; }
    string Title { get; }
    string SchoolYear { get; }
    string Context { get; }
    bool Landscape { get; }
    bool ShowRowCount { get; }
    int RowCount { get; }
    PdfInputSize InputSize();
    string SuggestedFileName();
    IDocument CreatePdfDocument(PdfDocumentMetadata metadata);
    FlowDocument BuildPrintDocument(DocumentBrandingSnapshot branding);
    StaffOfficeDocument ToOfficeDocument(DocumentBrandingSnapshot branding);
}

internal abstract record StaffDocumentContent(
    string Kind,
    string Title,
    string SchoolYear,
    string Context,
    IReadOnlyList<string> Headers,
    IReadOnlyList<string[]> Rows,
    bool Landscape = false,
    bool ShowRowCount = false) : IStaffDocument
{
    public int RowCount => Rows.Count;

    public virtual string SuggestedFileName() => Kind;

    public abstract PdfInputSize InputSize();
    public abstract IDocument CreatePdfDocument(PdfDocumentMetadata metadata);
    public abstract FlowDocument BuildPrintDocument(DocumentBrandingSnapshot branding);
    public abstract StaffOfficeDocument ToOfficeDocument(DocumentBrandingSnapshot branding);

    protected static int TotalCharacters(IReadOnlyList<string> headers, IReadOnlyList<string[]> rows) =>
        headers.Sum(h => h.Length) + rows.Sum(row => row.Sum(cell => cell.Length));

    public static StaffDocumentContent Certificate(WorkCertificate entry) =>
        new WorkCertificateStaffDocument(entry);

    public static StaffDocumentContent Register(string year, IEnumerable<WorkCertificate> entries) =>
        new TabularStaffDocument(
            "work-certificate-register",
            "سجل شواهد العمل",
            year,
            string.Empty,
            null,
            ["رقم الشهادة", "تاريخ الإصدار", "اللغة", "الاسم الكامل", "رقم التأجير", "البطاقة الوطنية",
                "الإطار", "المهمة", "تاريخ التوظيف"],
            entries.Select(entry => new[]
            {
                entry.Reference, FormatDate(entry.IssueDate), entry.Language.Label(), entry.EmployeeName,
                Value(entry.Ppr), Value(entry.Cin), Value(entry.Cadre), Value(entry.Function), Value(entry.HireDate),
            }).ToArray(),
            [],
            Landscape: true,
            ShowRowCount: true);

    public static StaffMinutesStaffDocument Minutes(
        StaffMinutesType type, string year, DateOnly date, StaffMinutesLayout layout,
        IReadOnlyList<StaffMinutesRosterRow> employees, string? subject)
    {
        if (type.IsTeaching && (string.IsNullOrWhiteSpace(subject) || employees.Any(row => row.Group != subject)))
        {
            throw new BusinessRuleException("اختر مادة واحدة لإعداد محضر هيئة التدريس.");
        }

        return new StaffMinutesStaffDocument(
            $"staff-minutes-{type.Kind.ToString().ToLowerInvariant()}",
            type.RosterTitle(subject),
            year,
            ["رقم", .. layout.Columns.Select(ColumnLabel)],
            employees.Select(row => (string[])
            [
                row.Number.ToString(CultureInfo.InvariantCulture),
                .. layout.Columns.Select(column => type.IsTeaching && column == StaffMinutesColumn.Specialty
                    ? row.Group : EmployeeValue(row.Teacher, column, layout.BlankAddresses)),
            ]).ToArray(),
            ["توقيع وخاتم رئيس المؤسسة"],
            new StaffMinutesRosterDetails(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                layout.Columns.ToArray(), subject));
    }

    public static StaffDocumentContent Joining(string year, DateOnly date, Teacher employee) =>
        new TabularStaffDocument(
            "staff-minutes-joining",
            "محضر الالتحاق",
            year,
            $"تاريخ الالتحاق {FormatDate(date)}",
            $"تُثبت إدارة المؤسسة التحاق الموظف(ة) {employee.FullName} للعمل بالمؤسسة بتاريخ {FormatDate(date)}.",
            ["البيان", "القيمة"],
            [
                ["الاسم الكامل", employee.FullName],
                ["رقم التأجير", Value(employee.Ppr)],
                ["رقم البطاقة الوطنية", Value(employee.Cin)],
                ["الإطار", Value(employee.Cadre)],
                ["المهمة", Value(employee.FunctionTitle)],
                ["التخصص", Value(employee.SpecialtySubject ?? employee.Subject)],
                ["الدرجة", Value(employee.Grade)],
            ],
            ["توقيع الموظف(ة)", "توقيع إدارة المؤسسة وخاتمها"]);

    public static string ColumnLabel(StaffMinutesColumn column) => column switch
    {
        StaffMinutesColumn.Name => "الاسم والنسب",
        StaffMinutesColumn.Ppr => "رقم التأجير",
        StaffMinutesColumn.Cin => "رقم البطاقة الوطنية",
        StaffMinutesColumn.Specialty => "التخصص",
        StaffMinutesColumn.Function => "المهمة",
        StaffMinutesColumn.Address => "العنوان الشخصي",
        StaffMinutesColumn.Phone => "الهاتف",
        StaffMinutesColumn.Signature => "التوقيع",
        StaffMinutesColumn.Notes => "ملاحظات",
        _ => throw new ArgumentOutOfRangeException(nameof(column)),
    };

    internal static string EmployeeValue(Teacher teacher, StaffMinutesColumn column, bool blankAddresses = false) => column switch
    {
        StaffMinutesColumn.Name => teacher.FullName,
        StaffMinutesColumn.Ppr => Value(teacher.Ppr),
        StaffMinutesColumn.Cin => Value(teacher.Cin),
        StaffMinutesColumn.Specialty => Value(teacher.SpecialtySubject ?? teacher.Subject),
        StaffMinutesColumn.Function => Value(teacher.FunctionTitle),
        StaffMinutesColumn.Address => blankAddresses ? string.Empty : Value(teacher.Address),
        StaffMinutesColumn.Phone => Value(teacher.Phone),
        StaffMinutesColumn.Signature or StaffMinutesColumn.Notes => string.Empty,
        _ => throw new ArgumentOutOfRangeException(nameof(column)),
    };

    private static string FormatDate(DateOnly date) => date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
    private static string Value(string? text) => string.IsNullOrWhiteSpace(text) ? "—" : text;
}

internal sealed record WorkCertificateStaffDocument : StaffDocumentContent
{
    public WorkCertificateStaffDocument(WorkCertificate certificate)
        : base(
            "work-certificate",
            certificate.Language == WorkCertificateLanguage.French ? "Attestation de travail" : "شهادة العمل",
            certificate.SchoolYear,
            certificate.Language == WorkCertificateLanguage.French
                ? $"N° {certificate.Reference}  |  Délivrée le {certificate.IssueDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}"
                : $"رقم الشهادة {certificate.Reference}  |  تاريخ الإصدار {certificate.IssueDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}",
            certificate.Language == WorkCertificateLanguage.French ? ["Rubrique", "Information"] : ["البيان", "القيمة"],
            [
                [certificate.Language == WorkCertificateLanguage.French ? "Nom et prénom" : "الاسم الكامل", certificate.EmployeeName],
                [certificate.Language == WorkCertificateLanguage.French ? "Matricule" : "رقم التأجير", string.IsNullOrWhiteSpace(certificate.Ppr) ? "—" : certificate.Ppr],
                [certificate.Language == WorkCertificateLanguage.French ? "N° de la CIN" : "رقم البطاقة الوطنية", string.IsNullOrWhiteSpace(certificate.Cin) ? "—" : certificate.Cin],
                [certificate.Language == WorkCertificateLanguage.French ? "Cadre" : "الإطار", string.IsNullOrWhiteSpace(certificate.Cadre) ? "—" : certificate.Cadre],
                [certificate.Language == WorkCertificateLanguage.French ? "Fonction" : "المهمة", string.IsNullOrWhiteSpace(certificate.Function) ? "—" : certificate.Function],
                [certificate.Language == WorkCertificateLanguage.French ? "Date de recrutement" : "تاريخ التوظيف", string.IsNullOrWhiteSpace(certificate.HireDate) ? "—" : certificate.HireDate],
            ])
    {
        CertificateData = certificate;
    }

    public WorkCertificate CertificateData { get; }

    public override PdfInputSize InputSize() =>
        new(RowCount, Title.Length + Context.Length + TotalCharacters(Headers, Rows));

    public override IDocument CreatePdfDocument(PdfDocumentMetadata metadata) =>
        new WorkCertificateDocument(CertificateData, metadata.Branding ?? DocumentBrandingSnapshot.Empty, Title);

    public override FlowDocument BuildPrintDocument(DocumentBrandingSnapshot branding) =>
        new WorkCertificateDocument(CertificateData, branding, Title).BuildPrintDocument();

    public override StaffOfficeDocument ToOfficeDocument(DocumentBrandingSnapshot branding) =>
        new WorkCertificateDocument(CertificateData, branding, Title).ToOfficeDocument();
}

internal sealed record StaffMinutesStaffDocument(
    string Kind,
    string Title,
    string SchoolYear,
    IReadOnlyList<string> Headers,
    IReadOnlyList<string[]> Rows,
    IReadOnlyList<string> Signatures,
    StaffMinutesRosterDetails Roster)
    : StaffDocumentContent(Kind, Title, SchoolYear, $"{DateLabel} {Roster.DateText}", Headers, Rows,
        Landscape: true, ShowRowCount: true)
{
    public const string DateLabel = "في:";

    public string Heading => $"{Title} للموسم الدراسي:";

    public override string SuggestedFileName()
    {
        if (Roster.Subject is not { } subject)
        {
            return Kind;
        }

        string suffix = string.Join("-", subject.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries))
            .Trim();
        return suffix.Length == 0 ? Kind : $"{Kind}-{suffix[..Math.Min(80, suffix.Length)]}";
    }

    public override PdfInputSize InputSize() =>
        new(RowCount, Title.Length + Context.Length + TotalCharacters(Headers, Rows));

    public override IDocument CreatePdfDocument(PdfDocumentMetadata metadata) =>
        new StaffMinutesDocument(this, metadata.Branding ?? DocumentBrandingSnapshot.Empty);

    public override FlowDocument BuildPrintDocument(DocumentBrandingSnapshot branding) =>
        new StaffMinutesDocument(this, branding).BuildPrintDocument();

    public override StaffOfficeDocument ToOfficeDocument(DocumentBrandingSnapshot branding) =>
        new(Heading, SchoolYear, Context, null, Headers, Rows, Signatures, IsFrench: false, Landscape: true, branding.SchoolName);
}

internal sealed record TabularStaffDocument(
    string Kind,
    string Title,
    string SchoolYear,
    string Context,
    string? Statement,
    IReadOnlyList<string> Headers,
    IReadOnlyList<string[]> Rows,
    IReadOnlyList<string> Signatures,
    bool Landscape = false,
    bool ShowRowCount = false)
    : StaffDocumentContent(Kind, Title, SchoolYear, Context, Headers, Rows, Landscape, ShowRowCount)
{
    public override PdfInputSize InputSize() =>
        new(RowCount, Title.Length + Context.Length + (Statement?.Length ?? 0) + TotalCharacters(Headers, Rows));

    public override IDocument CreatePdfDocument(PdfDocumentMetadata metadata) =>
        new StaffTabularPdfDocument(this, metadata);

    public override FlowDocument BuildPrintDocument(DocumentBrandingSnapshot branding) =>
        StaffTabularPrintBuilder.Build(this, branding);

    public override StaffOfficeDocument ToOfficeDocument(DocumentBrandingSnapshot branding) =>
        new(Title, SchoolYear, Context, Statement, Headers, Rows, Signatures, IsFrench: false, Landscape, branding.SchoolName);
}

public sealed record StaffMinutesType(StaffMinutesKind Kind, string Label)
{
    public bool IsTeaching => Kind is StaffMinutesKind.TeachingEntry or StaffMinutesKind.TeachingExit;

    public string RosterTitle(string? subject)
    {
        string action = Kind is StaffMinutesKind.TeachingEntry or StaffMinutesKind.AdministrationEntry
            ? "الدخول" : "الخروج";
        return IsTeaching ? subject switch
        {
            null => Label,
            StaffMinutesRoster.UnspecifiedSubject => $"محضر {action} لهيئة التدريس دون مادة محددة",
            _ => $"محضر {action} الخاص بمادة {subject}",
        } : $"محضر {action} الخاص بهيئة الإدارة والخدمات";
    }
}

internal sealed record StaffMinutesRosterDetails(string DateText, IReadOnlyList<StaffMinutesColumn> Columns, string? Subject);
