// QuestPDF composition for the comprehensive teacher card and the two-page
// personal form. All values come from the captured snapshot; the paper stays white
// and black even when the application uses the dark theme.
using System.Globalization;
using Pencil2.App.Common.Documents;
using Pencil2.Application.Teachers;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Teachers;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Pencil2.App.Teachers.Documents;

public sealed class TeacherDocumentPdf : ISealToggleablePdfDocument
{
    private static readonly string[] Days =
        [TimetableDays.Monday, TimetableDays.Tuesday, TimetableDays.Wednesday,
         TimetableDays.Thursday, TimetableDays.Friday, TimetableDays.Saturday];
    private static readonly string[] SlotHeaders = ["ص1", "ص2", "ص3", "ص4", "م1", "م2", "م3", "م4"];
    private static readonly string[] SignatureLabels = ["الموظف(ة)", "رئيس(ة) المؤسسة", "المفتش(ة) أو الخاتم"];
    private readonly TeacherDocumentSnapshot _snapshot;

    public TeacherDocumentPdf(TeacherDocumentSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        _snapshot = snapshot;
    }

    public PdfDocumentMetadata Metadata => _snapshot.ToPdfMetadata();
    public PdfInputSize InputSize => _snapshot.InputSize;
    public bool CanToggleSeal => Metadata.Branding?.HasSeal == true;

    public ISealToggleablePdfDocument WithSeal(bool showSeal) => new TeacherDocumentPdf(
        _snapshot with
        {
            ShowSeal = showSeal,
            Branding = _snapshot.Branding?.WithSeal(showSeal),
        });

    public void Compose(IDocumentContainer container) => container.Page(page =>
    {
        PdfDocumentTheme.PortraitPage(page,
            _snapshot.IsPersonalForm ? Metadata with { Context = string.Empty } : Metadata);
        page.Content().Column(column =>
        {
            if (_snapshot.IsPersonalForm)
            {
                ComposePersonalForm(column);
            }
            else
            {
                ComposeCard(column);
            }
        });
    });
    private void ComposeCard(ColumnDescriptor column)
    {
        Teacher t = _snapshot.Teacher;
        TeacherProfileDetailsData d = _snapshot.Profile?.Data ?? new();
        bool full = _snapshot.Options.CardScope == TeacherCardScope.Comprehensive;
        column.Item().PaddingBottom(3).Text(full ? "بطاقة جامعة" : "بطاقة مختصرة")
            .FontSize(9).FontColor(Colors.Grey.Darken2);
        AddIdentity(column);
        AddSectionTitle(column, "المعلومات الشخصية");
        AddPairs(column, [
            ("رقم البطاقة الوطنية", V(t.Cin)),
            ("تاريخ الازدياد", V(t.BirthDate)),
            ("مكان الازدياد", V(t.BirthPlace)),
            ("الجنسية", V(d.Nationality)),
            ("الجنس", Gender(t.Gender)),
            ("الاسم بالفرنسية", V(t.FullNameFr)),
            ("الوضعية العائلية", V(t.MaritalStatus)),
            ("عدد الأطفال", Unknown(d.ChildrenCount)),
        ]);
        AddSectionTitle(column, "الوضعية المهنية والإدارية");
        AddPairs(column, [
            ("تاريخ التوظيف", V(t.HireDate)),
            ("تاريخ التعيين بالمؤسسة", V(d.InstitutionAppointmentDate)),
            ("الإطار", V(t.Cadre)),
            ("الدرجة", V(t.Grade)),
            ("السلم", V(d.SalaryScale)),
            ("الرتبة", V(t.Echelon)),
            ("المهمة", V(t.FunctionTitle)),
            ("رمز المهمة", V(t.FunctionCode)),
            ("التخصص", V(t.SpecialtySubject)),
            ("المادة", V(t.Subject)),
            ("الوضعية", V(t.Statut)),
            ("المنصب", V(t.Position)),
            ("المصدر", TeacherDocumentLabels.Source(t.Source)),
            ("النطاق", TeacherDocumentLabels.Scope(t)),
            ("فائض", t.IsSurplus ? "نعم" : "لا"),
            ("مكلّف", t.IsAssigned ? "نعم" : "لا"),
        ]);
        if (full)
        {
            AddOptionalSections(column, t, d);
        }
        else
        {
            AddSectionTitle(column, "معلومات الاتصال");
            AddPairs(column, [
                ("العنوان", V(t.Address)),
                ("الهاتف", V(t.Phone)),
                ("البريد الإلكتروني", V(t.Email)),
            ]);
        }
        if (!string.IsNullOrWhiteSpace(d.Notes))
        {
            AddSectionTitle(column, "ملاحظات");
            column.Item().Text(d.Notes.Trim()).FontSize(8);
        }
        PdfDocumentTheme.ComposeApprovalFooter(column, Metadata);
    }

    private void AddOptionalSections(ColumnDescriptor column, Teacher t, TeacherProfileDetailsData d)
    {
        if (_snapshot.Options.IncludeContact)
        {
            AddSectionTitle(column, "معلومات الاتصال");
            AddPairs(column, [
                ("العنوان", V(t.Address)),
                ("الهاتف", V(t.Phone)),
                ("البريد الإلكتروني", V(t.Email)),
            ]);
        }
        if (_snapshot.Options.IncludeQualifications)
        {
            AddSectionTitle(column, "الشهادات والتكوين");
            AddPairs(column, [
                ("آخر شهادة مدرسية أو جامعية", V(d.LastAcademicQualificationTitle)),
                ("تخصصها", V(d.LastAcademicQualificationSpecialty)),
                ("الجهة المانحة", V(d.LastAcademicQualificationInstitution)),
                ("سنتها", V(d.LastAcademicQualificationYear)),
                ("آخر شهادة مهنية", V(d.LastProfessionalQualificationTitle)),
                ("تخصصها", V(d.LastProfessionalQualificationSpecialty)),
                ("الجهة المانحة", V(d.LastProfessionalQualificationInstitution)),
                ("سنتها", V(d.LastProfessionalQualificationYear)),
            ]);
            AddQualificationsTable(column, _snapshot.Profile?.Qualifications ?? []);
        }
        if (_snapshot.Options.IncludeFamily)
        {
            AddSectionTitle(column, "الوضعية العائلية والتقييم");
            AddPairs(column, FamilyRows(d));
        }
        if (_snapshot.Options.IncludeService)
        {
            AddSectionTitle(column, "لائحة الخدمات");
            AddServiceTable(column, _snapshot.Profile?.ServiceHistory ?? []);
        }
        if (_snapshot.Options.IncludeTeaching)
        {
            AddSectionTitle(column, "التدريس والنصاب الأسبوعي");
            AddWorkloadPairs(column, _snapshot.Workload);
            AddTeachingTable(column, _snapshot.TeachingRows);
            if (_snapshot.StructureRows.Count > 0)
            {
                AddStructureTable(column, _snapshot.StructureRows);
            }
            if (!string.IsNullOrWhiteSpace(_snapshot.DataSourceNote))
            {
                column.Item().PaddingTop(3).Text(_snapshot.DataSourceNote).FontSize(7.5f)
                    .FontColor(Colors.Grey.Darken2);
            }
        }
        if (_snapshot.Affiliations.Count > 0)
        {
            AddSectionTitle(column, "الانتماءات إلى الأسلاك");
            column.Item().Text(string.Join("، ", _snapshot.Affiliations.Select(TeacherDocumentLabels.Cycle))).FontSize(8);
        }
    }
    private void ComposePersonalForm(ColumnDescriptor column)
    {
        Teacher t = _snapshot.Teacher;
        TeacherProfileDetailsData d = _snapshot.Profile?.Data ?? new();
        AddIdentity(column);
        AddSectionTitle(column, "البيانات الشخصية");
        AddPairs(column, [
            ("رقم البطاقة الوطنية", V(t.Cin)),
            ("تاريخ الازدياد", V(t.BirthDate)),
            ("مكان الازدياد", V(t.BirthPlace)),
            ("الجنسية", V(d.Nationality)),
            ("الجنس", Gender(t.Gender)),
            ("الاسم بالفرنسية", V(t.FullNameFr)),
            ("الوضعية العائلية", V(t.MaritalStatus)),
            ("عدد الأطفال", Unknown(d.ChildrenCount)),
        ], includeBlank: true);
        AddSectionTitle(column, "الوضعية المهنية والإدارية");
        AddPairs(column, [
            ("تاريخ التوظيف", V(t.HireDate)),
            ("تاريخ التعيين بالمؤسسة", V(d.InstitutionAppointmentDate)),
            ("الإطار", V(t.Cadre)),
            ("الدرجة", V(t.Grade)),
            ("السلم", V(d.SalaryScale)),
            ("الرتبة", V(t.Echelon)),
            ("المهمة", V(t.FunctionTitle)),
            ("رمز المهمة", V(t.FunctionCode)),
            ("التخصص", V(t.SpecialtySubject)),
            ("المادة", V(t.Subject)),
            ("الوضعية", V(t.Statut)),
            ("المنصب", V(t.Position)),
        ], includeBlank: true);
        AddSectionTitle(column, "الشهادات والتكوين");
        AddPairs(column, [
            ("نوع آخر شهادة مدرسية أو جامعية", V(d.LastAcademicQualificationType)),
            ("آخر شهادة مدرسية أو جامعية", V(d.LastAcademicQualificationTitle)),
            ("تخصصها", V(d.LastAcademicQualificationSpecialty)),
            ("الجهة المانحة", V(d.LastAcademicQualificationInstitution)),
            ("السنة", V(d.LastAcademicQualificationYear)),
            ("آخر شهادة مهنية", V(d.LastProfessionalQualificationTitle)),
            ("تخصصها", V(d.LastProfessionalQualificationSpecialty)),
            ("الجهة المانحة", V(d.LastProfessionalQualificationInstitution)),
            ("السنة", V(d.LastProfessionalQualificationYear)),
        ], includeBlank: true);
        AddQualificationsTable(column, _snapshot.Profile?.Qualifications ?? []);
        AddSectionTitle(column, "الوضعية العائلية والتقييم");
        AddPairs(column, FamilyRows(d), includeBlank: true);
        AddSectionTitle(column, "معلومات الاتصال");
        AddPairs(column, [
            ("العنوان", V(t.Address)),
            ("الهاتف", V(t.Phone)),
            ("البريد الإلكتروني", V(t.Email)),
        ], includeBlank: true);
        column.Item().PaddingTop(3).Text("— تعني أن المعلومة غير مسجلة. لا تُطبع بيانات افتراضية.")
            .FontSize(7).FontColor(Colors.Grey.Darken2);
        column.Item().PageBreak();
        ComposePersonalFormPageTwo(column);
    }
    private void ComposePersonalFormPageTwo(ColumnDescriptor column)
    {
        AddIdentity(column);
        AddSectionTitle(column, "لائحة الخدمات");
        AddServiceTable(column, _snapshot.Profile?.ServiceHistory ?? []);
        AddSectionTitle(column, "مجمل الحصص والأقسام");
        AddTeachingTable(column, _snapshot.TeachingRows);
        AddWorkloadPairs(column, _snapshot.Workload);
        column.Item().PaddingTop(2).Text(
            "الأرقام أسبوعية ومبرمجة، وليست ساعات منجزة. المجموع لا يشمل القيم غير المسجلة. التجاوز الحسابي لا يعني استحقاق تعويض.")
            .FontSize(6.8f).FontColor(Colors.Grey.Darken2);
        if (!string.IsNullOrWhiteSpace(_snapshot.DataSourceNote))
        {
            column.Item().PaddingTop(2).Text(_snapshot.DataSourceNote).FontSize(6.8f)
                .FontColor(Colors.Grey.Darken2);
        }
        AddSectionTitle(column, "البنية التربوية للمؤسسة حسب سنة الوثيقة");
        AddStructureTable(column, _snapshot.StructureRows);
        AddSectionTitle(column, "جدول الحصص");
        AddTimetable(column);
        AddSignatures(column);
    }
    private void AddIdentity(ColumnDescriptor column)
    {
        Teacher t = _snapshot.Teacher;
        string school = _snapshot.Branding?.SchoolName ?? "—";
        AddPairs(column, [
            ("المؤسسة", V(school)),
            ("السنة الدراسية", V(_snapshot.DocumentSchoolYear)),
            ("الاسم الكامل", V(t.FullName)),
            ("رقم التأجير", V(t.Ppr)),
        ], includeBlank: true);
    }

    private static List<(string Label, string? Value)> FamilyRows(TeacherProfileDetailsData d)
    {
        List<(string Label, string? Value)> rows =
        [
            ("عدد الأطفال", Unknown(d.ChildrenCount)),
            ("عمل الزوج(ة) بالوزارة", YesNo(d.SpouseWorksInMinistry)),
        ];
        if (d.SpouseWorksInMinistry == true)
        {
            rows.Add(("رقم تأجير الزوج(ة)", V(d.SpousePpr)));
        }
        rows.Add(("نقطة التفتيش", Unknown(d.InspectionScore)));
        rows.Add(("سنة نقطة التفتيش", V(d.InspectionYear)));
        rows.Add(("النقطة الإدارية", Unknown(d.AdministrativeScore)));
        return rows;
    }

    private static void AddSectionTitle(ColumnDescriptor column, string title)
    {
        column.Item().PaddingTop(5).Background(Colors.Grey.Lighten3)
            .PaddingVertical(2).PaddingHorizontal(4).Text(title).FontSize(9).Bold();
    }

    private static void AddPairs(
        ColumnDescriptor column,
        IEnumerable<(string Label, string? Value)> source,
        bool includeBlank = false)
    {
        List<(string Label, string? Value)> rows = source
            .Where(row => includeBlank || !string.IsNullOrWhiteSpace(row.Value))
            .ToList();
        if (rows.Count == 0)
        {
            column.Item().PaddingTop(2).Text("—").FontSize(8);
            return;
        }
        column.Item().PaddingTop(2).Table(table =>
        {
            table.ColumnsDefinition(c =>
            {
                c.RelativeColumn(1.0f);
                c.RelativeColumn(1.5f);
                c.RelativeColumn(1.0f);
                c.RelativeColumn(1.5f);
            });
            for (int i = 0; i < rows.Count; i += 2)
            {
                AddPairCells(table, rows[i]);
                if (i + 1 < rows.Count)
                {
                    AddPairCells(table, rows[i + 1]);
                }
                else
                {
                    table.Cell().Element(LabelCell).Text(string.Empty);
                    table.Cell().Element(ValueCell).Text(string.Empty);
                }
            }
        });
    }

    private static void AddPairCells(TableDescriptor table, (string Label, string? Value) row)
    {
        table.Cell().Element(LabelCell).Text(row.Label).FontSize(7.2f).Bold();
        table.Cell().Element(ValueCell).Text(Value(row.Value)).FontSize(7.8f);
    }
    private static void AddQualificationsTable(
        ColumnDescriptor column, IReadOnlyList<TeacherQualificationEntry> rows)
    {
        AddTable(column,
            ["النوع", "الشهادة", "التخصص", "الجهة المانحة", "السنة"],
            rows.Select(q => new[]
            {
                string.Equals(q.Kind, TeacherQualification.ProfessionalKind, StringComparison.Ordinal) ? "مهنية" : "مدرسية أو جامعية",
                Value(q.Title), Value(q.Specialty), Value(q.AwardingInstitution), Value(q.Year),
            }).ToList(),
            [0.9f, 1.5f, 1.2f, 1.5f, 0.6f]);
    }

    private static void AddServiceTable(ColumnDescriptor column, IReadOnlyList<TeacherServiceEntry> rows)
    {
        AddTable(column,
            ["المهمة", "المؤسسة", "البلدة", "المديرية", "من", "إلى"],
            rows.Select(s => new[]
            {
                Value(s.Task), Value(s.Institution), Value(s.Locality),
                Value(s.Directorate), Value(s.FromDate), Value(s.ToDate),
            }).ToList(),
            [1.2f, 1.7f, 1.0f, 1.2f, 0.8f, 0.8f]);
    }

    private static void AddTeachingTable(ColumnDescriptor column, IReadOnlyList<TeacherSectionSummary> rows)
    {
        AddTable(column,
            ["المستوى", "القسم", "المادة", "الساعات الأسبوعية", "عدد التلاميذ"],
            rows.Select(r => new[]
            {
                Value(r.LevelLabel), Value(r.Section), Value(r.Subject),
                r.WeeklyHours is { } hours ? hours.ToString("0.##", CultureInfo.InvariantCulture) : "غير مسجل",
                r.PupilCount is { } pupils ? pupils.ToString(CultureInfo.InvariantCulture) : "—",
            }).ToList(),
            [1.0f, 1.0f, 1.6f, 1.0f, 0.9f]);
    }
    private static void AddStructureTable(
        ColumnDescriptor column, IReadOnlyList<TeacherInstitutionStructureRow> rows)
    {
        AddTable(column,
            ["السلك", "المستوى", "عدد الأقسام", "الأقسام"],
            rows.Select(r => new[]
            {
                TeacherDocumentLabels.Cycle(r.CycleCode), Value(r.LevelLabel),
                r.SectionCount.ToString(CultureInfo.InvariantCulture), Value(r.Sections),
            }).ToList(),
            [1.0f, 1.2f, 0.8f, 2.5f]);
    }

    private static void AddWorkloadPairs(ColumnDescriptor column, TeacherWorkloadSummary workload)
    {
        AddPairs(column, [
            ("النصاب المرجعي الأسبوعي", workload.ReferenceHours is { } reference ? $"{reference} ساعة" : "غير محدد"),
            ("التدريس المسند من الجدول", $"{workload.TeachingHours} ساعة"),
            ("ساعات الدعم المدخلة يدويًا", workload.SupportHours is { } support ? $"{support:0.##} ساعة" : "غير مسجل"),
            ("ساعات الأنشطة المدخلة يدويًا", workload.ActivityHours is { } activity ? $"{activity:0.##} ساعة" : "غير مسجل"),
            ("المجموع المبرمج أسبوعيًا", $"{workload.PlannedTotal:0.##} ساعة"),
            ("المتبقي لاستكمال النصاب", workload.Remaining is { } remaining ? $"{remaining:0.##} ساعة" : "غير محدد"),
            ("تجاوز النصاب", workload.Excess is { } excess ? $"{excess:0.##} ساعة" : "غير محدد"),
            ("اكتمال الإدخال اليدوي", workload.HasUnrecordedManual ? "غير مكتمل" : "مكتمل"),
        ], includeBlank: true);
    }
    private static void AddTable(
        ColumnDescriptor column,
        string[] headers,
        List<string[]> rows,
        float[]? widths = null)
    {
        if (rows.Count == 0)
        {
            column.Item().PaddingTop(2).Text("لا توجد سجلات مسجلة.").FontSize(7.5f)
                .FontColor(Colors.Grey.Darken2);
            return;
        }
        column.Item().PaddingTop(2).Table(table =>
        {
            table.ColumnsDefinition(c =>
            {
                for (int i = 0; i < headers.Length; i++)
                {
                    c.RelativeColumn(widths is not null && i < widths.Length ? widths[i] : 1f);
                }
            });
            table.Header(header =>
            {
                foreach (string label in headers)
                {
                    header.Cell().Element(PdfDocumentTheme.TableHeader).Text(label).FontSize(7).Bold();
                }
            });
            foreach (string[] row in rows)
            {
                for (int i = 0; i < headers.Length; i++)
                {
                    table.Cell().Element(PdfDocumentTheme.TableCell)
                        .Text(i < row.Length ? row[i] : string.Empty).FontSize(7.2f);
                }
            }
        });
    }
    private void AddTimetable(ColumnDescriptor column)
    {
        List<string> days = [.. Days];
        if (_snapshot.Lessons.Any(l => l.DayOfWeek == DayOfWeek.Sunday))
        {
            days.Add(TimetableDays.Sunday);
        }
        column.Item().PaddingTop(2).Table(table =>
        {
            table.ColumnsDefinition(c =>
            {
                c.RelativeColumn(1.15f);
                for (int i = 0; i < SlotHeaders.Length; i++)
                {
                    c.RelativeColumn(1f);
                }
            });
            table.Header(header =>
            {
                header.Cell().Element(TimetableHeader).Text("اليوم").FontSize(8).Bold();
                foreach (string slot in SlotHeaders)
                {
                    header.Cell().Element(TimetableHeader).Text(slot).FontSize(8).Bold();
                }
            });
            foreach (string day in days)
            {
                table.Cell().Element(TimetableHeader).Text(day).FontSize(8).Bold();
                for (int order = 1; order <= 4; order++)
                {
                    table.Cell().Element(TimetableCell)
                        .Text(SlotText(day, DayPeriod.Morning, order)).FontSize(8);
                }
                for (int order = 1; order <= 4; order++)
                {
                    table.Cell().Element(TimetableCell)
                        .Text(SlotText(day, DayPeriod.Afternoon, order)).FontSize(8);
                }
            }
        });
        column.Item().PaddingTop(2).Text("ص: الفترة الصباحية — م: الفترة المسائية. الخلايا مأخوذة من جدول الحصص المحفوظ، ولا تُضاف إليها ساعات الدعم اليدوية.")
            .FontSize(6.4f).FontColor(Colors.Grey.Darken2);
    }
    private string SlotText(string day, DayPeriod period, int order)
    {
        if (!TimetableDays.TryNormalizeDay(day, out _, out DayOfWeek dow))
        {
            return "—";
        }
        var groups = _snapshot.Lessons
            .Where(l => l.DayOfWeek == dow && l.Period == period && l.SlotOrder == order)
            .GroupBy(l => l.ActivityId ?? string.Concat(l.Subject, "|", l.Section))
            .Select(g => g.ToList())
            .ToList();
        if (groups.Count == 0)
        {
            return "—";
        }
        return string.Join("\n", groups.Select(group =>
        {
            string subject = string.Join(" / ", group.Select(x => x.Subject)
                .Where(x => x.Length > 0).Distinct(StringComparer.Ordinal));
            string sections = string.Join(" + ", group.Select(x => x.Section)
                .Where(x => x.Length > 0).Distinct(StringComparer.Ordinal));
            string rooms = string.Join("، ", group.Select(x => x.Room)
                .Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.Ordinal));
            string text = subject;
            if (sections.Length > 0)
            {
                text += "\n" + sections;
            }
            if (rooms.Length > 0)
            {
                text += "\n" + rooms;
            }
            return text.Length == 0 ? "—" : text;
        }));
    }

    private static IContainer TimetableCell(IContainer cell) => cell
        .Border(0.5f).BorderColor(Colors.Grey.Medium)
        .PaddingHorizontal(2).PaddingVertical(1);

    private static IContainer TimetableHeader(IContainer cell) =>
        TimetableCell(cell.Background(Colors.Grey.Lighten3));
    private static void AddSignatures(ColumnDescriptor column)
    {
        column.Item().PaddingTop(8).Table(table =>
        {
            table.ColumnsDefinition(c => { c.RelativeColumn(); c.RelativeColumn(); c.RelativeColumn(); });
            foreach (string label in SignatureLabels)
            {
                table.Cell().Element(PdfDocumentTheme.TableHeader).AlignCenter().Text(label).FontSize(7.5f).Bold();
            }
            foreach (string _ in SignatureLabels)
            {
                table.Cell().Element(PdfDocumentTheme.TableCell).AlignCenter()
                    .Text("الإمضاء: ....................\nالتاريخ: ....................").FontSize(7.5f);
            }
        });
    }

    private static IContainer LabelCell(IContainer cell) => cell
        .Border(0.4f).BorderColor(Colors.Grey.Lighten1)
        .Background(Colors.Grey.Lighten4).Padding(1.8f).AlignMiddle();

    private static IContainer ValueCell(IContainer cell) => cell
        .Border(0.4f).BorderColor(Colors.Grey.Lighten1).Padding(1.8f).AlignMiddle();

    private static string Value(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "—" : value.Trim();

    private static string V(string? value) => Value(value);

    private static string V(int? value) =>
        value?.ToString(CultureInfo.InvariantCulture) ?? "—";

    private static string V(double? value) =>
        value?.ToString("0.##", CultureInfo.InvariantCulture) ?? "—";

    private static string Unknown(int? value) =>
        value?.ToString(CultureInfo.InvariantCulture) ?? "—";

    private static string Unknown(double? value) =>
        value?.ToString("0.##", CultureInfo.InvariantCulture) ?? "—";

    private static string YesNo(bool? value) => value switch
    {
        true => "نعم",
        false => "لا",
        _ => "—",
    };

    private static string Gender(string? gender) => TeacherListPredicates.ClassifyGender(gender) switch
    {
        TeacherGenderKind.Male => "ذكر",
        TeacherGenderKind.Female => "أنثى",
        _ => Value(gender),
    };
}
