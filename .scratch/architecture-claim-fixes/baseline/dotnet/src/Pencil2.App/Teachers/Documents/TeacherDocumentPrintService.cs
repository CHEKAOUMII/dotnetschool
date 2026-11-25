// FlowDocument print path for the two teacher documents. The PDF preview is the
// canonical layout; printing uses the same captured snapshot, branding and A4
// page setup so the paper output never reads live window state.
using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Pencil2.App.Common.Documents;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Teachers;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Teachers;

namespace Pencil2.App.Teachers.Documents;

public interface ITeacherDocumentPrintService
{
    Task PrintCardAsync(TeacherDocumentSnapshot snapshot, CancellationToken ct = default);
    Task PrintPersonalFormAsync(TeacherDocumentSnapshot snapshot, CancellationToken ct = default);
}

public sealed class FlowDocumentTeacherDocumentPrintService : ITeacherDocumentPrintService
{
    private static readonly string[] Days =
        [TimetableDays.Monday, TimetableDays.Tuesday, TimetableDays.Wednesday,
         TimetableDays.Thursday, TimetableDays.Friday, TimetableDays.Saturday];
    private static readonly string[] SlotHeaders = ["ص1", "ص2", "ص3", "ص4", "م1", "م2", "م3", "م4"];

    public Task PrintCardAsync(TeacherDocumentSnapshot snapshot, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ct.ThrowIfCancellationRequested();
        FlowDocumentPrintHelper.PrintWithDialog(BuildCard(snapshot), snapshot.Title);
        return Task.CompletedTask;
    }

    public Task PrintPersonalFormAsync(TeacherDocumentSnapshot snapshot, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ct.ThrowIfCancellationRequested();
        FlowDocumentPrintHelper.PrintWithDialog(BuildPersonalForm(snapshot), snapshot.Title);
        return Task.CompletedTask;
    }
    internal static FlowDocument BuildCard(TeacherDocumentSnapshot snapshot)
    {
        Teacher t = snapshot.Teacher;
        TeacherProfileDetailsData d = snapshot.Profile?.Data ?? new();
        FlowDocument doc = CreateDocument(snapshot);
        AddTitle(doc, snapshot.Title, snapshot.DocumentSchoolYear);
        AddSection(doc, "هوية الأستاذ", [
            ("الاسم الكامل", t.FullName), ("رقم التأجير", t.Ppr),
            ("السنة الدراسية", snapshot.DocumentSchoolYear), ("السلك", TeacherDocumentLabels.Cycle(snapshot.Cycle)),
        ]);
        AddSection(doc, "المعلومات الشخصية", [
            ("رقم البطاقة الوطنية", t.Cin), ("تاريخ الازدياد", t.BirthDate),
            ("مكان الازدياد", t.BirthPlace), ("الجنسية", d.Nationality),
            ("الجنس", TeacherDocumentLabels.Gender(t.Gender)), ("الاسم بالفرنسية", t.FullNameFr),
            ("الوضعية العائلية", t.MaritalStatus), ("عدد الأطفال", Text(d.ChildrenCount)),
        ]);
        AddSection(doc, "الوضعية المهنية والإدارية", [
            ("تاريخ التوظيف", t.HireDate), ("تاريخ التعيين بالمؤسسة", d.InstitutionAppointmentDate),
            ("الإطار", t.Cadre), ("الدرجة", t.Grade), ("السلم", d.SalaryScale),
            ("الرتبة", Text(t.Echelon)), ("المهمة", t.FunctionTitle), ("رمز المهمة", t.FunctionCode),
            ("التخصص", t.SpecialtySubject), ("المادة", t.Subject), ("الوضعية", t.Statut),
            ("المنصب", t.Position), ("المصدر", TeacherDocumentLabels.Source(t.Source)),
            ("النطاق", TeacherDocumentLabels.Scope(t)),
        ]);
        if (snapshot.Options.CardScope == TeacherCardScope.Comprehensive)
        {
            AddCardOptionalSections(doc, snapshot, d);
        }
        else
        {
            AddSection(doc, "معلومات الاتصال", [
                ("العنوان", t.Address), ("الهاتف", t.Phone), ("البريد الإلكتروني", t.Email),
            ]);
        }
        if (snapshot.Branding is { } branding)
        {
            FlowDocumentBrandingBuilder.AddApprovalFooter(doc, branding, snapshot.CapturedAt,
                snapshot.ShowSeal, doc.Foreground);
        }
        return doc;
    }
    private static void AddCardOptionalSections(
        FlowDocument doc, TeacherDocumentSnapshot snapshot, TeacherProfileDetailsData d)
    {
        Teacher t = snapshot.Teacher;
        if (snapshot.Options.IncludeContact)
        {
            AddSection(doc, "معلومات الاتصال", [
                ("العنوان", t.Address), ("الهاتف", t.Phone), ("البريد الإلكتروني", t.Email),
            ]);
        }
        if (snapshot.Options.IncludeQualifications)
        {
            AddSection(doc, "الشهادات والتكوين", [
                ("آخر شهادة مدرسية أو جامعية", d.LastAcademicQualificationTitle),
                ("تخصصها", d.LastAcademicQualificationSpecialty),
                ("الجهة المانحة", d.LastAcademicQualificationInstitution),
                ("سنتها", d.LastAcademicQualificationYear),
                ("آخر شهادة مهنية", d.LastProfessionalQualificationTitle),
                ("تخصصها", d.LastProfessionalQualificationSpecialty),
                ("الجهة المانحة", d.LastProfessionalQualificationInstitution),
                ("سنتها", d.LastProfessionalQualificationYear),
            ]);
            AddQualificationsTable(doc, snapshot.Profile?.Qualifications ?? []);
        }
        if (snapshot.Options.IncludeFamily)
        {
            AddSection(doc, "الوضعية العائلية والتقييم", FamilyRows(d));
        }
        if (snapshot.Options.IncludeService)
        {
            AddServiceTable(doc, snapshot.Profile?.ServiceHistory ?? []);
        }
        if (snapshot.Options.IncludeTeaching)
        {
            AddWorkloadSection(doc, snapshot.Workload);
            AddTeachingTable(doc, snapshot.TeachingRows);
            if (snapshot.StructureRows.Count > 0)
            {
                AddStructureTable(doc, snapshot.StructureRows);
            }
        }
    }
    internal static FlowDocument BuildPersonalForm(TeacherDocumentSnapshot snapshot)
    {
        Teacher t = snapshot.Teacher;
        TeacherProfileDetailsData d = snapshot.Profile?.Data ?? new();
        FlowDocument doc = CreateDocument(snapshot);
        AddTitle(doc, snapshot.Title, snapshot.DocumentSchoolYear);
        AddIdentitySection(doc, snapshot);
        AddSection(doc, "البيانات الشخصية", [
            ("رقم البطاقة الوطنية", t.Cin), ("تاريخ الازدياد", t.BirthDate),
            ("مكان الازدياد", t.BirthPlace), ("الجنسية", d.Nationality),
            ("الجنس", TeacherDocumentLabels.Gender(t.Gender)), ("الاسم بالفرنسية", t.FullNameFr),
            ("الوضعية العائلية", t.MaritalStatus), ("عدد الأطفال", Text(d.ChildrenCount)),
        ]);
        AddSection(doc, "الوضعية المهنية والإدارية", [
            ("تاريخ التوظيف", t.HireDate), ("تاريخ التعيين بالمؤسسة", d.InstitutionAppointmentDate),
            ("الإطار", t.Cadre), ("الدرجة", t.Grade), ("السلم", d.SalaryScale),
            ("الرتبة", Text(t.Echelon)), ("المهمة", t.FunctionTitle), ("رمز المهمة", t.FunctionCode),
            ("التخصص", t.SpecialtySubject), ("المادة", t.Subject), ("الوضعية", t.Statut),
            ("المنصب", t.Position),
        ]);
        AddSection(doc, "الشهادات والتكوين", [
            ("نوع آخر شهادة مدرسية أو جامعية", d.LastAcademicQualificationType),
            ("آخر شهادة مدرسية أو جامعية", d.LastAcademicQualificationTitle),
            ("تخصصها", d.LastAcademicQualificationSpecialty),
            ("الجهة المانحة", d.LastAcademicQualificationInstitution),
            ("سنتها", d.LastAcademicQualificationYear),
            ("آخر شهادة مهنية", d.LastProfessionalQualificationTitle),
            ("تخصصها", d.LastProfessionalQualificationSpecialty),
            ("الجهة المانحة", d.LastProfessionalQualificationInstitution),
            ("سنتها", d.LastProfessionalQualificationYear),
        ]);
        AddQualificationsTable(doc, snapshot.Profile?.Qualifications ?? []);
        AddSection(doc, "الوضعية العائلية والتقييم", FamilyRows(d));
        AddSection(doc, "معلومات الاتصال", [
            ("العنوان", t.Address), ("الهاتف", t.Phone), ("البريد الإلكتروني", t.Email),
        ]);
        doc.Blocks.Add(new Paragraph(new Run(" ")) { BreakPageBefore = true, FontSize = 1, Margin = new Thickness(0) });
        AddIdentitySection(doc, snapshot);
        AddServiceTable(doc, snapshot.Profile?.ServiceHistory ?? []);
        AddWorkloadSection(doc, snapshot.Workload);
        AddTeachingTable(doc, snapshot.TeachingRows);
        AddStructureTable(doc, snapshot.StructureRows);
        AddTimetable(doc, snapshot);
        AddSignatures(doc);
        return doc;
    }
    private static FlowDocument CreateDocument(TeacherDocumentSnapshot snapshot)
    {
        FlowDocument doc = new()
        {
            FlowDirection = FlowDirection.RightToLeft,
            FontFamily = FlowDocumentPrintHelper.ResolveDocumentFont(),
            FontSize = 12,
            ColumnWidth = double.PositiveInfinity,
            PageWidth = 793.7,
            PageHeight = 1122.5,
            PagePadding = new Thickness(40),
            Foreground = Brushes.Black,
            Background = Brushes.White,
        };
        if (snapshot.Branding is { } branding)
        {
            FlowDocumentBrandingBuilder.AddLetterhead(doc, branding, doc.Foreground, snapshot.DocumentSchoolYear);
        }
        return doc;
    }

    private static void AddTitle(FlowDocument doc, string title, string schoolYear)
    {
        doc.Blocks.Add(new Paragraph(new Run(title))
        {
            TextAlignment = TextAlignment.Center,
            FontSize = 18,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 4, 0, 2),
        });
        doc.Blocks.Add(new Paragraph(new Run($"السنة الدراسية: {schoolYear}"))
        {
            TextAlignment = TextAlignment.Center,
            FontSize = 10,
            Margin = new Thickness(0, 0, 0, 8),
        });
    }

    private static void AddIdentitySection(FlowDocument doc, TeacherDocumentSnapshot snapshot) =>
        AddSection(doc, "هوية الأستاذ", [
            ("المؤسسة", snapshot.Branding?.SchoolName),
            ("السنة الدراسية", snapshot.DocumentSchoolYear),
            ("الاسم الكامل", snapshot.Teacher.FullName),
            ("رقم التأجير", snapshot.Teacher.Ppr),
        ]);

    private static void AddSection(FlowDocument doc, string title, IEnumerable<(string Label, string? Value)> rows)
    {
        Section section = new() { Margin = new Thickness(0, 0, 0, 7) };
        section.Blocks.Add(new Paragraph(new Run(title))
        {
            FontWeight = FontWeights.Bold,
            FontSize = 14,
            Background = Brushes.LightGray,
            Padding = new Thickness(4, 2, 4, 2),
            Margin = new Thickness(0, 0, 0, 3),
            KeepWithNext = true,
        });
        List<(string Label, string? Value)> fields = rows.ToList();
        Table table = new() { CellSpacing = 0, Margin = new Thickness(0) };
        for (int column = 0; column < 4; column++)
        {
            table.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
        }
        TableRowGroup group = new();
        for (int index = 0; index < fields.Count; index += 2)
        {
            TableRow row = new();
            for (int offset = 0; offset < 2 && index + offset < fields.Count; offset++)
            {
                var field = fields[index + offset];
                TableCell label = Cell(field.Label, true);
                TableCell content = Cell(Value(field.Value), false);
                if (offset == 0 && index + 1 == fields.Count)
                {
                    content.ColumnSpan = 3;
                }
                row.Cells.Add(label);
                row.Cells.Add(content);
            }
            group.Rows.Add(row);
        }
        table.RowGroups.Add(group);
        section.Blocks.Add(table);
        doc.Blocks.Add(section);
    }
    private static void AddTable(FlowDocument doc, string[] headers, IEnumerable<string[]> rows)
    {
        List<string[]> body = rows.ToList();
        Table table = new() { CellSpacing = 0, Margin = new Thickness(0, 2, 0, 4) };
        for (int i = 0; i < headers.Length; i++)
        {
            table.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
        }
        TableRowGroup headerGroup = new();
        TableRow headerRow = new() { Background = Brushes.LightGray };
        foreach (string label in headers)
        {
            headerRow.Cells.Add(Cell(label, true));
        }
        headerGroup.Rows.Add(headerRow);
        table.RowGroups.Add(headerGroup);
        TableRowGroup bodyGroup = new();
        foreach (string[] row in body)
        {
            TableRow tableRow = new();
            for (int i = 0; i < headers.Length; i++)
            {
                tableRow.Cells.Add(Cell(i < row.Length ? row[i] : string.Empty, false));
            }
            bodyGroup.Rows.Add(tableRow);
        }
        table.RowGroups.Add(bodyGroup);
        doc.Blocks.Add(table);
    }

    private static TableCell Cell(string? text, bool header)
    {
        TableCell cell = new(new Paragraph(new Run(text ?? string.Empty))
        {
            FontSize = header ? 11 : 11.5,
            FontWeight = header ? FontWeights.Bold : FontWeights.Normal,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(1),
        })
        {
            BorderBrush = Brushes.Gray,
            BorderThickness = new Thickness(0, 0, 1, 1),
            Padding = new Thickness(2, 1, 2, 1),
        };
        return cell;
    }
    private static void AddQualificationsTable(FlowDocument doc, IReadOnlyList<TeacherQualificationEntry> rows)
    {
        if (rows.Count == 0) { AddEmptyNote(doc); return; }
        AddTable(doc, ["النوع", "الشهادة", "التخصص", "الجهة المانحة", "السنة"], rows.Select(q => new[]
        {
            string.Equals(q.Kind, TeacherQualification.ProfessionalKind, StringComparison.Ordinal) ? "مهنية" : "مدرسية أو جامعية",
            Value(q.Title), Value(q.Specialty), Value(q.AwardingInstitution), Value(q.Year),
        }));
    }

    private static void AddServiceTable(FlowDocument doc, IReadOnlyList<TeacherServiceEntry> rows)
    {
        if (rows.Count == 0) { AddEmptyNote(doc); return; }
        AddTable(doc, ["المهمة", "المؤسسة", "البلدة", "المديرية", "من", "إلى"], rows.Select(s => new[]
        {
            Value(s.Task), Value(s.Institution), Value(s.Locality),
            Value(s.Directorate), Value(s.FromDate), Value(s.ToDate),
        }));
    }

    private static void AddTeachingTable(FlowDocument doc, IReadOnlyList<TeacherSectionSummary> rows)
    {
        if (rows.Count == 0) { AddEmptyNote(doc); return; }
        AddTable(doc, ["المستوى", "القسم", "المادة", "الساعات الأسبوعية", "عدد التلاميذ"], rows.Select(r => new[]
        {
            Value(r.LevelLabel), Value(r.Section), Value(r.Subject),
            r.WeeklyHours is { } h ? h.ToString("0.##", CultureInfo.InvariantCulture) : "غير مسجل",
            r.PupilCount is { } p ? p.ToString(CultureInfo.InvariantCulture) : "—",
        }));
    }

    private static void AddStructureTable(FlowDocument doc, IReadOnlyList<TeacherInstitutionStructureRow> rows)
    {
        if (rows.Count == 0) { AddEmptyNote(doc); return; }
        AddTable(doc, ["السلك", "المستوى", "عدد الأقسام", "الأقسام"], rows.Select(r => new[]
        {
            TeacherDocumentLabels.Cycle(r.CycleCode), Value(r.LevelLabel),
            r.SectionCount.ToString(CultureInfo.InvariantCulture), Value(r.Sections),
        }));
    }

    private static void AddEmptyNote(FlowDocument doc) =>
        doc.Blocks.Add(new Paragraph(new Run("لا توجد سجلات مسجلة.")) { FontSize = 8, Foreground = Brushes.DimGray });
    private static List<(string Label, string? Value)> FamilyRows(TeacherProfileDetailsData d)
    {
        List<(string Label, string? Value)> rows =
        [
            ("عدد الأطفال", Text(d.ChildrenCount)),
            ("عمل الزوج(ة) بالوزارة", YesNo(d.SpouseWorksInMinistry)),
        ];
        if (d.SpouseWorksInMinistry == true)
        {
            rows.Add(("رقم تأجير الزوج(ة)", d.SpousePpr));
        }
        rows.Add(("نقطة التفتيش", Text(d.InspectionScore)));
        rows.Add(("سنة نقطة التفتيش", d.InspectionYear));
        rows.Add(("النقطة الإدارية", Text(d.AdministrativeScore)));
        return rows;
    }

    private static void AddWorkloadSection(FlowDocument doc, TeacherWorkloadSummary workload)
    {
        AddSection(doc, "النصاب الأسبوعي والدعم والأنشطة", [
            ("النصاب المرجعي", workload.ReferenceHours is { } r ? $"{r} ساعة" : "غير محدد"),
            ("التدريس المسند من الجدول", $"{workload.TeachingHours} ساعة"),
            ("ساعات الدعم المدخلة يدويًا", workload.SupportHours is { } s ? $"{s:0.##} ساعة" : "غير مسجل"),
            ("ساعات الأنشطة المدخلة يدويًا", workload.ActivityHours is { } a ? $"{a:0.##} ساعة" : "غير مسجل"),
            ("المجموع المبرمج", $"{workload.PlannedTotal:0.##} ساعة"),
            ("المتبقي لاستكمال النصاب", workload.Remaining is { } rem ? $"{rem:0.##} ساعة" : "غير محدد"),
            ("تجاوز النصاب", workload.Excess is { } ex ? $"{ex:0.##} ساعة" : "غير محدد"),
        ]);
        doc.Blocks.Add(new Paragraph(new Run(
            "أرقام أسبوعية مبرمجة، وليست ساعات منجزة. التجاوز الحسابي لا يعني استحقاق تعويض."))
        { FontSize = 7.5, Foreground = Brushes.DimGray, Margin = new Thickness(0, 0, 0, 4) });
    }
    private static void AddTimetable(FlowDocument doc, TeacherDocumentSnapshot snapshot)
    {
        List<string> days = [.. Days];
        if (snapshot.Lessons.Any(l => l.DayOfWeek == DayOfWeek.Sunday))
        {
            days.Add(TimetableDays.Sunday);
        }
        AddTable(doc, ["اليوم", .. SlotHeaders], days.Select(day => new[]
        {
            day,
            SlotText(snapshot, day, DayPeriod.Morning, 1),
            SlotText(snapshot, day, DayPeriod.Morning, 2),
            SlotText(snapshot, day, DayPeriod.Morning, 3),
            SlotText(snapshot, day, DayPeriod.Morning, 4),
            SlotText(snapshot, day, DayPeriod.Afternoon, 1),
            SlotText(snapshot, day, DayPeriod.Afternoon, 2),
            SlotText(snapshot, day, DayPeriod.Afternoon, 3),
            SlotText(snapshot, day, DayPeriod.Afternoon, 4),
        }));
    }
    private static string SlotText(TeacherDocumentSnapshot snapshot, string day, DayPeriod period, int order)
    {
        if (!TimetableDays.TryNormalizeDay(day, out _, out DayOfWeek dow))
        {
            return "—";
        }
        var groups = snapshot.Lessons
            .Where(l => l.DayOfWeek == dow && l.Period == period && l.SlotOrder == order)
            .GroupBy(l => l.ActivityId ?? string.Concat(l.Subject, "|", l.Section))
            .Select(g => g.ToList())
            .ToList();
        if (groups.Count == 0)
        {
            return "—";
        }
        return string.Join(" / ", groups.Select(group =>
        {
            string subject = string.Join(" / ", group.Select(x => x.Subject)
                .Where(x => x.Length > 0).Distinct(StringComparer.Ordinal));
            string sections = string.Join(" + ", group.Select(x => x.Section)
                .Where(x => x.Length > 0).Distinct(StringComparer.Ordinal));
            string text = subject;
            if (sections.Length > 0)
            {
                text += "\n" + sections;
            }
            return text;
        }));
    }
    private static void AddSignatures(FlowDocument doc)
    {
        Table table = new() { CellSpacing = 0, Margin = new Thickness(0, 8, 0, 0) };
        for (int i = 0; i < 3; i++)
        {
            table.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
        }
        TableRowGroup group = new();
        TableRow header = new() { Background = Brushes.LightGray };
        foreach (string label in new[] { "الموظف(ة)", "رئيس(ة) المؤسسة", "المفتش(ة) أو الخاتم" })
        {
            header.Cells.Add(Cell(label, true));
        }
        group.Rows.Add(header);
        TableRow body = new();
        for (int i = 0; i < 3; i++)
        {
            body.Cells.Add(Cell("الإمضاء: ....................\nالتاريخ: ....................", false));
        }
        group.Rows.Add(body);
        table.RowGroups.Add(group);
        doc.Blocks.Add(table);
    }
    private static string Value(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "—" : value.Trim();

    private static string Text(int? value) =>
        value?.ToString(CultureInfo.InvariantCulture) ?? "—";

    private static string Text(double? value) =>
        value?.ToString("0.##", CultureInfo.InvariantCulture) ?? "—";

    private static string YesNo(bool? value) => value switch
    {
        true => "نعم",
        false => "لا",
        _ => "—",
    };
}
