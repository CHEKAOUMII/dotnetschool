using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Pencil2.App.StudentProfile.Tabs;
using Pencil2.App.StudentProfile.Views;
using Pencil2.Application.Auth;
using Pencil2.Application.Issuance;
using Pencil2.Application.Profile;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Pencil2.Domain.Profile;
using Pencil2.UI.Theming;

namespace Pencil2.App.StudentProfile;

public sealed record StudentProfilePrintRequest(
    StudentProfileDto? Profile, string SchoolYear, IReadOnlyDictionary<string, string> Tabs,
    RiskTabViewModel? Risk, GuidanceResult? Guidance, bool Blank,
    IReadOnlySet<string>? HiddenTabs = null, string? CycleLabel = null,
    string? IssuanceKey = null);

public interface IStudentProfilePrintService
{
    Task PreviewAsync(StudentProfilePrintRequest request, CancellationToken ct = default);
}

/// <summary>Builds an A4 FlowDocument and opens a preview before the print dialog.</summary>
public sealed class StudentProfilePrintService(
    ISchoolIdentityStore identity,
    IStudentProfilePrintCoordinator? coordinator = null,
    IActorProvider? actor = null,
    ISchoolYearProvider? schoolYears = null,
    ICalculationIssuanceStore? issuanceStore = null) : IStudentProfilePrintService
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
        var prepared = await PreparePreviewAsync(request, ct).ConfigureAwait(true);
        RequireCurrentPreview(prepared.Frame);
        await ShowPreviewAsync(prepared.Document, request, prepared.Frame, ct).ConfigureAwait(true);
    }

    internal async Task<(FlowDocument Document, ProfilePrintPreviewFrame Frame)> PreparePreviewAsync(
        StudentProfilePrintRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        // 1. Freeze ONE trusted minimal academic record and the full
        //    session/actor/role/student/data+document-year frame BEFORE the
        //    first await. Everything rendered below reads only this frame, so
        //    mutations after preview cannot change evidence or printed values.
        ProfilePrintPreviewFrame previewFrame = ProfilePrintPreviewFrame.Capture(
            request,
            actor,
            schoolYears);

        SchoolIdentity school = await identity.GetAsync(ct).ConfigureAwait(true);
        ct.ThrowIfCancellationRequested();
        RequireCurrentPreview(previewFrame);
        if (previewFrame.Frozen is { } frozen)
        {
            FlowDocument document = BuildDocumentFromFrozen(frozen, school);
            return (document, previewFrame);
        }

        FlowDocument legacyDocument = BuildDocument(request, school);
        return (legacyDocument, previewFrame);
    }

    private void RequireCurrentPreview(ProfilePrintPreviewFrame frame)
    {
        if (!frame.MatchesCurrent(actor))
        {
            throw new InvalidOperationException("تغير سياق المعاينة؛ يرجى فتح معاينة جديدة.");
        }
    }

    private async Task ShowPreviewAsync(
        FlowDocument document,
        StudentProfilePrintRequest request,
        ProfilePrintPreviewFrame previewFrame,
        CancellationToken ct)
    {
        FlowDocumentPageViewer viewer = new() { Document = document };
        Button print = new() { Content = "طباعة", Margin = new Thickness(8), Padding = new Thickness(18, 6, 18, 6) };
        ProfilePreviewSubmissionGate submissionGate = new();

        print.Click += async (_, _) =>
        {
            await submissionGate.TryExecuteAsync(async () =>
            {
                print.IsEnabled = false;
                if (coordinator is not null)
                {
                    var result = await coordinator.ExecutePrintSubmissionAsync(document, request, previewFrame, ct).ConfigureAwait(true);
                    if (result.SubmittedToPrinter)
                    {
                        print.Content = result.Issuance is { } iss ? $"تم الإرسال للطابعة ({iss.IssuanceKey})" : "تم الإرسال للطابعة";
                        if (result.PostSubmitDbFailure)
                        {
                            MessageBox.Show(
                                "وصل المستند إلى قائمة انتظار الطباعة، لكن تعذر تأكيد ذلك في قاعدة البيانات. بقي سجل التجهيز محفوظاً، وحالة الطباعة الفعلية غير مؤكدة.",
                                "تنبيه تأكيد التسجيل",
                                MessageBoxButton.OK,
                                MessageBoxImage.Warning);
                        }
                    }
                    else
                    {
                        print.IsEnabled = true;
                        if (!string.IsNullOrWhiteSpace(result.ErrorMessage))
                        {
                            MessageBox.Show(result.ErrorMessage, "تنبيه الطباعة", MessageBoxButton.OK, MessageBoxImage.Warning);
                        }
                    }
                }
                else
                {
                    MessageBox.Show("تعذر إجراء الطباعة لعدم توفر خدمة تسجيل الإصدارات.", "تنبيه الطباعة", MessageBoxButton.OK, MessageBoxImage.Warning);
                    print.IsEnabled = true;
                }
            }).ConfigureAwait(true);
        };

        WrapPanel actionsPanel = new();
        actionsPanel.Children.Add(print);

        Window window = new() { Title = "معاينة الطباعة", Width = 950, Height = 750, FlowDirection = FlowDirection.RightToLeft, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        if (issuanceStore is not null && previewFrame.StudentCode is { } studentCode && !string.IsNullOrWhiteSpace(studentCode))
        {
            Button historyBtn = new() { Content = "سجل الإصدارات", Margin = new Thickness(8), Padding = new Thickness(14, 6, 14, 6) };
            historyBtn.Click += (_, _) =>
            {
                var vm = new StudentProfileIssuanceHistoryViewModel(
                    issuanceStore,
                    studentCode,
                    previewFrame.DocumentSchoolYear,
                    previewFrame.StudentName,
                    previewFrame.ActorCycleCode,
                    actor);
                var dlg = new Views.StudentProfileIssuanceHistoryDialog { DataContext = vm, Owner = window };
                dlg.ShowDialog();
            };
            actionsPanel.Children.Add(historyBtn);
        }

        DockPanel.SetDock(actionsPanel, Dock.Top);
        DockPanel content = new();
        content.Children.Add(actionsPanel);
        content.Children.Add(viewer);
        window.Content = content;
        if (System.Windows.Application.Current?.MainWindow is { IsVisible: true } owner)
        {
            window.Owner = owner;
        }
        window.ShowDialog();
    }

    internal static FlowDocument BuildDocument(StudentProfilePrintRequest request, SchoolIdentity school)
    {
        FrozenPrintContent frozen = IssuanceFreeze.Capture(request);
        return BuildDocumentFromFrozen(frozen, school);
    }

    internal static FlowDocument BuildDocumentFromFrozen(FrozenPrintContent frozen, SchoolIdentity school)
    {
        FontFamily font = (FontFamily?)System.Windows.Application.Current?.TryFindResource("Pencil.FontMain")
            ?? new FontFamily(new Uri("pack://application:,,,/Pencil2.UI;component/Fonts/"), "./#IBM Plex Sans Arabic");
        FlowDocument document = new()
        {
            FlowDirection = FlowDirection.RightToLeft, FontFamily = font, FontSize = 11,
            PageWidth = 793.7, PageHeight = 1122.5, PagePadding = new Thickness(48),
            Foreground = ThemeBrushes.Get("Pencil.Print.Text", SystemColors.WindowTextColor),
        };
        document.Tag = frozen;
        document.Blocks.Add(new Paragraph(new Run(string.Join("\n", new[] { school.Country, school.Ministry, school.Academy, school.Directorate, school.SchoolName }.Where(x => !string.IsNullOrWhiteSpace(x))))) { TextAlignment = TextAlignment.Center, FontSize = 10 });
        document.Blocks.Add(new Paragraph(new Run(frozen.IsBlank ? "بطاقة تتبع فارغة" : "الملف التربوي للتلميذ")) { TextAlignment = TextAlignment.Center, FontWeight = FontWeights.Bold, FontSize = 19 });
        AddSection(document, "هوية التلميذ", [
            ("الاسم الكامل", frozen.FullName), ("رمز مسار", frozen.StudentCode), ("القسم", frozen.Section),
            ("المستوى", frozen.Level), ("السلك", frozen.CycleLabel), ("السنة الدراسية", frozen.DocumentSchoolYear), ("تاريخ الازدياد", frozen.BirthDate), ("مكان الازدياد", frozen.BirthPlace), ("الجنس", frozen.Gender is null ? null : StudentGender.Label(frozen.Gender)),
            ("الوضعية", frozen.Status is null ? null : (string)new ProfileStatusLabelConverter().Convert(frozen.Status, typeof(string), null, CultureInfo.CurrentCulture)),
            ("نوع التسجيل", frozen.RegistrationType is null ? null : (string)new ProfileRegistrationLabelConverter().Convert(frozen.RegistrationType, typeof(string), null, CultureInfo.CurrentCulture))], frozen.IsBlank);
        var p = frozen.IsBlank ? null : frozen;
        AddSection(document, "إحصائيات سريعة", [("الدورة الأولى", Format(p?.Term1)), ("الدورة الثانية", Format(p?.Term2)), ("المعدل العام", Format(p?.General)), ("عدد المواد", p?.SubjectCount.ToString(CultureInfo.InvariantCulture)), ("ساعات الغياب", Format((p?.JustifiedHours ?? 0) + (p?.UnjustifiedHours ?? 0)))], frozen.IsBlank);
        List<(string, string?)> grades = p?.SubjectAverages.Select(x => (x.Key, (string?)Format(x.Value))).ToList() ?? [];
        if (p?.PassingText is { } passing)
        {
            grades.Add(("النجاح", passing));
        }
        if (p?.Mention is { } mention)
        {
            grades.Add(("الميزة", mention));
        }
        if (p?.IsLegacy == true)
        {
            grades.Add(("القواعد", "القيم الافتراضية القديمة — غير مثبتة رسمياً"));
        }
        if (p?.ReferenceDateLabel is { } refDate)
        {
            grades.Add(("تاريخ الحساب المرجعي", refDate));
        }
        if (frozen.IsBlank)
        {
            grades.Add(("المادة", null));
            grades.Add(("الدورة الأولى", null));
            grades.Add(("الدورة الثانية", null));
        }
        if (p?.Incomplete == true)
        {
            grades.Add(("المعدلات", "غير مكتملة"));
        }
        if (!string.IsNullOrWhiteSpace(frozen.IssuanceKey))
        {
            grades.Add(("مرجع الإصدار", frozen.IssuanceKey));
        }
        else if (!frozen.IsBlank)
        {
            grades.Add(("مرجع الإصدار", "(قيد التجهيز)"));
        }
        AddSection(document, "النتائج الدراسية", grades, frozen.IsBlank);
        List<(string, string?)> absences = [("غياب مبرر", Format(p?.JustifiedHours)), ("غياب غير مبرر", Format(p?.UnjustifiedHours))];
        if (p is not null)
        {
            absences.AddRange(p.AbsenceMonths.Select(x => (x.Key, (string?)$"{x.Justified:0.##} / {x.Unjustified:0.##}")));
        }
        AddSection(document, "الغياب والمواظبة", absences, frozen.IsBlank);
        AddTab(document, frozen, "guidance", "التوجيه المدرسي");
        AddTab(document, frozen, "economic", "الجانب الاقتصادي");
        AddTab(document, frozen, "social", "الجانب الاجتماعي");
        AddTab(document, frozen, "health", "الجانب الصحي", Fields["health"].Take(9));
        AddTab(document, frozen, "health", "الجانب النفسي", Fields["health"].Skip(9));
        AddTab(document, frozen, "followup", "المتابعة والتدخل");
        if (!frozen.HiddenTabs.Contains("risk"))
        {
            FrozenRisk? currentRisk = frozen.IsBlank ? null : frozen.Risk;
            List<(string, string?)> risk = [("النتيجة", Format(currentRisk?.Score)), ("المستوى", currentRisk?.LevelLabel), ("التوصية", currentRisk?.Recommendation)];
            if (frozen.IsBlank)
            {
                risk.AddRange(RiskAxisLabels.Select(label => (label, (string?)null)));
            }
            if (currentRisk is not null)
            {
                risk.Add(("المحور المحفز", currentRisk.TriggeringAxisLabel));
                if (currentRisk.Preliminary)
                {
                    risk.Add(("النتيجة", "أولية"));
                }
                risk.AddRange(currentRisk.Axes.Select(x => (x.Label, (string?)$"{x.Score:0.##} ({x.Weight:P0}) — {x.Detail}")));
                risk.AddRange(currentRisk.Flags.Select(x => ("علامة خطر", (string?)x)));
            }
            AddSection(document, "مؤشر الخطر", risk, frozen.IsBlank);
        }
        return document;
    }

    private static void AddTab(FlowDocument document, FrozenPrintContent frozen, string key, string title, IEnumerable<Field>? fields = null)
    {
        if (frozen.HiddenTabs.Contains(key))
        {
            return;
        }
        using JsonDocument data = JsonDocument.Parse(frozen.TabsJson.GetValueOrDefault(key, "{}"));
        List<(string, string?)> rows = [];
        foreach (Field field in fields ?? Fields[key])
        {
            string? value = null;
            if (!frozen.IsBlank && data.RootElement.TryGetProperty(field.Key, out JsonElement element))
            {
                value = Display(field.Key, element);
            }
            if (frozen.IsBlank && ProfileFieldOptions.Groups.TryGetValue(field.Key, out var options))
            {
                value = string.Join("   ", options.Select(o => "○ " + o.LabelAr));
            }
            if (frozen.IsBlank && field.Key is "mood" or "motivation" or "confidence")
            {
                string hint = field.Key switch { "motivation" => "1 = معدومة، 5 = عالية", "confidence" => "1 = منخفض جداً، 5 = عالٍ", _ => "1 = سيء جداً، 5 = ممتاز" };
                value = "○ 1   ○ 2   ○ 3   ○ 4   ○ 5  (" + hint + ")";
            }
            rows.Add((field.Label, value));
        }
        if (key == "guidance" && !frozen.IsBlank && frozen.Guidance is not null)
        {
            rows.Add(("معدل المواد الأدبية", Format(frozen.Guidance.LiteraryAverage)));
            rows.Add(("معدل المواد العلمية", Format(frozen.Guidance.ScienceAverage)));
            rows.Add(("نسبة الانسجام", Format(frozen.Guidance.AlignmentScore)));
            rows.Add(("التحليل", frozen.Guidance.Title));
            rows.Add(("التفاصيل", frozen.Guidance.Body));
        }
        AddSection(document, title, rows, frozen.IsBlank);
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
            Paragraph p = new(new Run(label + ":  " + (string.IsNullOrWhiteSpace(value) ? "□ ............................................................" : value)))
            {
                KeepTogether = (value?.Length ?? 0) < 1500,
                KeepWithNext = keepPanel && index < rows.Count - 1,
                Margin = new Thickness(0, 1, 0, 1),
            };
            if (string.Equals(label, "مرجع الإصدار", StringComparison.Ordinal))
            {
                p.Tag = "IssuanceKeyBlock";
            }
            section.Blocks.Add(p);
        }
        document.Blocks.Add(section);
    }

    public static void ApplyIssuanceKeyToDocument(FlowDocument document, string issuanceKey)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(issuanceKey);
        string text = $"مرجع الإصدار:  {issuanceKey}";

        Paragraph? para = FindTaggedParagraph(document, "IssuanceKeyBlock");
        if (para is not null)
        {
            para.Inlines.Clear();
            para.Inlines.Add(new Run(text));
        }
        else
        {
            Paragraph newPara = new(new Run(text))
            {
                Tag = "IssuanceKeyBlock",
                Margin = new Thickness(0, 1, 0, 1),
            };
            Section? section = FindSection(document, "النتائج الدراسية");
            if (section is not null)
            {
                section.Blocks.Add(newPara);
            }
            else
            {
                document.Blocks.Add(newPara);
            }
        }
    }

    private static Paragraph? FindTaggedParagraph(FlowDocument doc, string tag)
    {
        foreach (Block block in doc.Blocks)
        {
            if (block is Paragraph p && Equals(p.Tag, tag))
            {
                return p;
            }
            if (block is Section sec)
            {
                foreach (Block sub in sec.Blocks)
                {
                    if (sub is Paragraph sp && Equals(sp.Tag, tag))
                    {
                        return sp;
                    }
                }
            }
        }
        return null;
    }

    private static Section? FindSection(FlowDocument doc, string heading)
    {
        foreach (Block block in doc.Blocks)
        {
            if (block is Section sec && sec.Blocks.FirstOrDefault() is Paragraph p && p.Inlines.FirstInline is Run r && r.Text == heading)
            {
                return sec;
            }
        }
        return null;
    }
}

internal sealed class ProfilePreviewSubmissionGate
{
    private readonly SemaphoreSlim _submissionLock = new(1, 1);

    internal async Task<bool> TryExecuteAsync(Func<Task> submit)
    {
        if (!await _submissionLock.WaitAsync(0).ConfigureAwait(true))
        {
            return false;
        }

        try
        {
            await submit().ConfigureAwait(true);
            return true;
        }
        finally
        {
            _submissionLock.Release();
        }
    }
}
