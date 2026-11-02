using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Pencil2.App.StudentProfile.Tabs;
using Pencil2.App.StudentProfile.Views;
using Pencil2.Application.Profile;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Pencil2.Domain.Profile;
using Pencil2.UI.Theming;

namespace Pencil2.App.StudentProfile;

public sealed record StudentProfilePrintRequest(
    StudentProfileDto? Profile, string SchoolYear, IReadOnlyDictionary<string, string> Tabs,
    RiskTabViewModel? Risk, GuidanceResult? Guidance, bool Blank,
    IReadOnlySet<string>? HiddenTabs = null, string? CycleLabel = null);

public interface IStudentProfilePrintService
{
    Task PreviewAsync(StudentProfilePrintRequest request, CancellationToken ct = default);
}

/// <summary>Builds an A4 FlowDocument and opens a preview before the print dialog.</summary>
public sealed class StudentProfilePrintService(ISchoolIdentityStore identity) : IStudentProfilePrintService
{
    private sealed record Field(string Key, string Label);
    private static readonly string[] RiskAxisLabels = ["النتائج الدراسية", "الغياب والمواظبة", "الجانب الاجتماعي", "الجانب الاقتصادي", "الصحي والنفسي", "التوجيه"];
    private static readonly Dictionary<string, Field[]> Fields = new()
    {
        ["guidance"] = [new("current_stream", "الشعبة الحالية"), new("lit_arabic", "اللغة العربية"), new("lit_french", "اللغة الفرنسية"), new("lit_english", "اللغة الإنجليزية"), new("lit_philosophy", "الفلسفة"), new("lit_history", "التاريخ والجغرافيا"), new("sci_math", "الرياضيات"), new("sci_physics", "الفيزياء والكيمياء"), new("sci_svt", "علوم الحياة والأرض"), new("notes", "ملاحظات وتوصيات التوجيه")],
        ["economic"] = [new("eco_status", "الوضع الاقتصادي العام"), new("income_source", "مصدر الدخل الأساسي"), new("family_size", "عدد أفراد الأسرة"), new("schooling_children", "عدد الأبناء في التمدرس"), new("distance_km", "مسافة المنزل (كم)"), new("transport", "وسيلة التنقل"), new("support_programs", "برامج الدعم"), new("unmet_needs", "الاحتياجات غير المغطاة"), new("notes", "ملاحظات اقتصادية")],
        ["social"] = [new("family_status", "الوضع الأسري"), new("parents_edu", "المستوى التعليمي للوالدين"), new("housing", "مساحة السكن"), new("study_place", "مكان للمراجعة بالمنزل"), new("teachers_rel", "العلاقة مع الأساتذة"), new("peers_rel", "العلاقة مع الزملاء"), new("social_risks", "المخاطر الاجتماعية"), new("notes", "ملاحظات اجتماعية")],
        ["health"] = [new("health_gen", "الحالة الصحية العامة"), new("disability", "إعاقة أو احتياج خاص"), new("learning_disorders", "صعوبات التعلم والإعاقات"), new("sleep", "النوم"), new("nutrition", "التغذية"), new("substances", "السلوكيات المؤثرة على الصحة"), new("chronic", "أمراض مزمنة"), new("treatment", "يتلقى علاجاً"), new("health_notes", "ملاحظات صحية"), new("mood", "الحالة المزاجية"), new("motivation", "الدافعية"), new("confidence", "الثقة بالنفس"), new("psych_symptoms", "الأعراض النفسية"), new("psych_support", "دعم نفسي حالي"), new("psych_referral", "الحاجة إلى إحالة"), new("psych_notes", "ملاحظات نفسية")],
        ["followup"] = [new("guardian_name", "اسم ولي الأمر"), new("guardian_phone", "هاتف ولي الأمر"), new("calls_count", "عدد الاتصالات"), new("meetings_count", "عدد اللقاءات"), new("last_contact", "آخر اتصال"), new("actions_taken", "الإجراءات المتخذة"), new("interview_notes", "ملاحظات المقابلة"), new("plan_notes", "خطة التدخل"), new("next_date", "تاريخ المتابعة القادمة")],
    };

    public async Task PreviewAsync(StudentProfilePrintRequest request, CancellationToken ct = default)
    {
        SchoolIdentity school = await identity.GetAsync(ct).ConfigureAwait(true);
        ct.ThrowIfCancellationRequested();
        FlowDocument document = BuildDocument(request, school);
        FlowDocumentPageViewer viewer = new() { Document = document };
        Button print = new() { Content = "طباعة", Margin = new Thickness(8), Padding = new Thickness(18, 6, 18, 6) };
        print.Click += (_, _) =>
        {
            PrintDialog dialog = new();
            if (dialog.ShowDialog() == true)
            {
                double width = document.PageWidth;
                double height = document.PageHeight;
                try
                {
                    document.PageWidth = dialog.PrintableAreaWidth;
                    document.PageHeight = dialog.PrintableAreaHeight;
                    dialog.PrintDocument(((IDocumentPaginatorSource)document).DocumentPaginator, "الملف التربوي للتلميذ");
                }
                finally
                {
                    document.PageWidth = width;
                    document.PageHeight = height;
                }
            }
        };
        DockPanel.SetDock(print, Dock.Top);
        DockPanel content = new();
        content.Children.Add(print);
        content.Children.Add(viewer);
        Window window = new() { Title = "معاينة الطباعة", Content = content, Width = 950, Height = 750, FlowDirection = FlowDirection.RightToLeft, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        if (System.Windows.Application.Current?.MainWindow is { IsVisible: true } owner)
        {
            window.Owner = owner;
        }
        window.ShowDialog();
    }

    internal static FlowDocument BuildDocument(StudentProfilePrintRequest request, SchoolIdentity school)
    {
        FontFamily font = (FontFamily?)System.Windows.Application.Current?.TryFindResource("Pencil.FontMain")
            ?? new FontFamily(new Uri("pack://application:,,,/Pencil2.UI;component/Fonts/"), "./#IBM Plex Sans Arabic");
        FlowDocument document = new()
        {
            FlowDirection = FlowDirection.RightToLeft, FontFamily = font, FontSize = 11,
            PageWidth = 793.7, PageHeight = 1122.5, PagePadding = new Thickness(48),
            Foreground = ThemeBrushes.Get("Pencil.Print.Text", SystemColors.WindowTextColor),
        };
        document.Blocks.Add(new Paragraph(new Run(string.Join("\n", new[] { school.Country, school.Ministry, school.Academy, school.Directorate, school.SchoolName }.Where(x => !string.IsNullOrWhiteSpace(x))))) { TextAlignment = TextAlignment.Center, FontSize = 10 });
        document.Blocks.Add(new Paragraph(new Run(request.Blank ? "بطاقة تتبع فارغة" : "الملف التربوي للتلميذ")) { TextAlignment = TextAlignment.Center, FontWeight = FontWeights.Bold, FontSize = 19 });
        var student = request.Profile?.Student;
        AddSection(document, "هوية التلميذ", [
            ("الاسم الكامل", student?.FullName), ("رمز مسار", student?.Code), ("القسم", student?.Section),
            ("المستوى", student?.Level), ("السلك", request.CycleLabel), ("السنة الدراسية", request.SchoolYear), ("تاريخ الازدياد", student?.BirthDate), ("مكان الازدياد", student?.BirthPlace), ("الجنس", student is null ? null : StudentGender.Label(student.Gender)),
            ("الوضعية", student is null ? null : (string)new ProfileStatusLabelConverter().Convert(student.Status, typeof(string), null, CultureInfo.CurrentCulture)),
            ("نوع التسجيل", student is null ? null : (string)new ProfileRegistrationLabelConverter().Convert(student.RegistrationType, typeof(string), null, CultureInfo.CurrentCulture))], request.Blank);
        var p = request.Blank ? null : request.Profile;
        AddSection(document, "إحصائيات سريعة", [("الدورة الأولى", Format(p?.Averages?.Term1)), ("الدورة الثانية", Format(p?.Averages?.Term2)), ("المعدل العام", Format(p?.Averages?.General)), ("عدد المواد", p?.SubjectCount.ToString(CultureInfo.InvariantCulture)), ("ساعات الغياب", Format(p?.TotalAbsenceHours))], request.Blank);
        List<(string, string?)> grades = p?.SubjectAverages.Select(x => (x.Key, (string?)Format(x.Value))).ToList() ?? [];
        if (request.Blank)
        {
            grades.Add(("المادة", null));
            grades.Add(("الدورة الأولى", null));
            grades.Add(("الدورة الثانية", null));
        }
        if (p?.Averages?.Incomplete == true)
        {
            grades.Add(("المعدلات", "غير مكتملة"));
        }
        AddSection(document, "النتائج الدراسية", grades, request.Blank);
        List<(string, string?)> absences = [("غياب مبرر", Format(p?.JustifiedHours)), ("غياب غير مبرر", Format(p?.UnjustifiedHours))];
        if (p is not null)
        {
            absences.AddRange(p.AbsenceMonths.Select(x => (x.Key, (string?)$"{x.JustifiedHours:0.##} / {x.UnjustifiedHours:0.##}")));
        }
        AddSection(document, "الغياب والمواظبة", absences, request.Blank);
        AddTab(document, request, "guidance", "التوجيه المدرسي");
        AddTab(document, request, "economic", "الجانب الاقتصادي");
        AddTab(document, request, "social", "الجانب الاجتماعي");
        AddTab(document, request, "health", "الجانب الصحي", Fields["health"].Take(9));
        AddTab(document, request, "health", "الجانب النفسي", Fields["health"].Skip(9));
        AddTab(document, request, "followup", "المتابعة والتدخل");
        if (request.HiddenTabs?.Contains("risk") != true)
        {
            RiskTabViewModel? currentRisk = request.Blank ? null : request.Risk;
            List<(string, string?)> risk = [("النتيجة", Format(currentRisk?.Score)), ("المستوى", currentRisk?.LevelLabel), ("التوصية", currentRisk?.Recommendation)];
            if (request.Blank)
            {
                risk.AddRange(RiskAxisLabels.Select(label => (label, (string?)null)));
            }
            if (currentRisk is not null)
            {
                risk.Add(("المحور المحفز", currentRisk.TriggeringAxis?.Label));
                if (currentRisk.Preliminary)
                {
                    risk.Add(("النتيجة", "أولية"));
                }
                risk.AddRange(currentRisk.Axes.Select(x => (x.Label, (string?)(x.Level is null ? "غير منطبق" : $"{x.Score:0.##} ({x.Weight:P0}) — {x.Detail}"))));
                risk.AddRange(currentRisk.Flags.Select(x => ("علامة خطر", (string?)x.Label)));
            }
            AddSection(document, "مؤشر الخطر", risk, request.Blank);
        }
        return document;
    }

    private static void AddTab(FlowDocument document, StudentProfilePrintRequest request, string key, string title, IEnumerable<Field>? fields = null)
    {
        if (request.HiddenTabs?.Contains(key) == true)
        {
            return;
        }
        using JsonDocument data = JsonDocument.Parse(request.Tabs.GetValueOrDefault(key, "{}"));
        List<(string, string?)> rows = [];
        foreach (Field field in fields ?? Fields[key])
        {
            string? value = null;
            if (!request.Blank && data.RootElement.TryGetProperty(field.Key, out JsonElement element))
            {
                value = Display(field.Key, element);
            }
            if (request.Blank && ProfileFieldOptions.Groups.TryGetValue(field.Key, out var options))
            {
                value = string.Join("   ", options.Select(o => "○ " + o.LabelAr));
            }
            if (request.Blank && field.Key is "mood" or "motivation" or "confidence")
            {
                string hint = field.Key switch { "motivation" => "1 = معدومة، 5 = عالية", "confidence" => "1 = منخفض جداً، 5 = عالٍ", _ => "1 = سيء جداً، 5 = ممتاز" };
                value = "○ 1   ○ 2   ○ 3   ○ 4   ○ 5  (" + hint + ")";
            }
            rows.Add((field.Label, value));
        }
        if (key == "guidance" && !request.Blank && request.Guidance is not null)
        {
            rows.Add(("معدل المواد الأدبية", Format(request.Guidance.LiteraryAverage)));
            rows.Add(("معدل المواد العلمية", Format(request.Guidance.ScienceAverage)));
            rows.Add(("نسبة الانسجام", Format(request.Guidance.AlignmentScore)));
            rows.Add(("التحليل", request.Guidance.Title));
            rows.Add(("التفاصيل", request.Guidance.Body));
        }
        AddSection(document, title, rows, request.Blank);
    }

    private static string? Display(string key, JsonElement element)
    {
        if (element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }
        if (key is "mood" or "motivation" or "confidence" && int.TryParse(element.ToString(), out int scale)
            && scale >= 1 && scale <= ProfileFieldOptions.ScaleLabels.Count)
        {
            return $"{scale} — {ProfileFieldOptions.ScaleLabels[scale - 1]}";
        }
        IEnumerable<string> values = element.ValueKind == JsonValueKind.Array
            ? element.EnumerateArray().Select(x => x.ToString()) : [element.ToString()];
        string[] result = values.Where(x => !string.IsNullOrWhiteSpace(x)).Select(value =>
            ProfileFieldOptions.Groups.TryGetValue(key, out var options) ? options.FirstOrDefault(x => x.Value == value)?.LabelAr ?? value : value).ToArray();
        return result.Length == 0 ? null : string.Join("، ", result);
    }

    private static string? Format(double? value) => value?.ToString("0.##", CultureInfo.InvariantCulture);

    private static void AddSection(FlowDocument document, string title, IEnumerable<(string Label, string? Value)> source, bool blank)
    {
        List<(string Label, string? Value)> rows = source.Where(row => blank || !string.IsNullOrWhiteSpace(row.Value)).ToList();
        if (rows.Count == 0 && !blank)
        {
            return;
        }
        int length = rows.Sum(row => row.Label.Length + (row.Value?.Length ?? 24));
        bool keepPanel = rows.Count < 16 && length < 1500;
        Section section = new() { Margin = new Thickness(0, 0, 0, 10) };
        section.Blocks.Add(new Paragraph(new Run(title)) { KeepWithNext = rows.Count > 0, FontWeight = FontWeights.Bold, FontSize = 14, Background = ThemeBrushes.Get("Pencil.Print.Heading", SystemColors.ControlColor), Margin = new Thickness(0, 0, 0, 4) });
        for (int index = 0; index < rows.Count; index++)
        {
            (string label, string? value) = rows[index];
            section.Blocks.Add(new Paragraph(new Run(label + ":  " + (string.IsNullOrWhiteSpace(value) ? "□ ............................................................" : value)))
            {
                KeepTogether = (value?.Length ?? 0) < 1500,
                KeepWithNext = keepPanel && index < rows.Count - 1,
                Margin = new Thickness(0, 1, 0, 1),
            });
        }
        document.Blocks.Add(section);
    }
}
