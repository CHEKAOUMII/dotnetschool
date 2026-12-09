using System.Collections.ObjectModel;
using System.Globalization;
using Pencil2.Application.ImportCenter;
using Pencil2.Domain.Grading;

namespace Pencil2.App.Grades;

public sealed record ResultsFilterOption(string Value, string Label);

public enum ResultsMetricTone { Neutral, Success, Danger, Warning, Accent }

public sealed record ResultsMetric(string Label, string Value, ResultsMetricTone Tone = ResultsMetricTone.Neutral,
    string? Detail = null);

public sealed partial class GradesResultsViewModel
{
    private string searchText = string.Empty;
    private string levelFilter = string.Empty;
    private string sectionFilter = string.Empty;
    private string mentionFilter = string.Empty;
    private bool zeroOnly;
    private IReadOnlyDictionary<string, string> sectionLevels = ReadOnlyDictionary<string, string>.Empty;
    private StudentResultRow[] scopedRows = [];

    public IReadOnlyList<StudentResultRow> VisibleResults { get; private set; } = [];
    public IReadOnlyList<string> SubjectColumns { get; private set; } = [];
    public IReadOnlyList<ResultsFilterOption> LevelOptions { get; private set; } = [];
    public IReadOnlyList<ResultsFilterOption> SectionOptions { get; private set; } = [];
    public IReadOnlyList<ResultsFilterOption> MentionOptions { get; private set; } = [];
    public IReadOnlyList<ResultsMetric> Metrics { get; private set; } = [];
    public int ZeroStudentCount { get; private set; }
    public string VisibleCountText => $"{VisibleResults.Count} من {scopedRows.Length}";
    public bool HasNoVisibleResults => VisibleResults.Count == 0;
    public string EmptyResultsText => Results.Count > 0
        ? "غيّر معايير التصفية لعرض النتائج."
        : StatusMessage ?? "اضغط على «حساب المعدلات» لعرض معدلات المراقبة المستمرة.";

    public string SearchText
    {
        get => searchText;
        set
        {
            if (SetProperty(ref searchText, value ?? string.Empty))
            {
                RefreshVisibleResults();
            }
        }
    }

    public string LevelFilter
    {
        get => levelFilter;
        set
        {
            if (value is not null && SetProperty(ref levelFilter, value))
            {
                RefreshResultsPresentation();
            }
        }
    }

    public string SectionFilter
    {
        get => sectionFilter;
        set
        {
            if (value is not null && SetProperty(ref sectionFilter, value))
            {
                RefreshScope();
            }
        }
    }

    public string MentionFilter
    {
        get => mentionFilter;
        set
        {
            if (value is not null && SetProperty(ref mentionFilter, value))
            {
                RefreshVisibleResults();
            }
        }
    }

    public bool ZeroOnly
    {
        get => zeroOnly;
        set
        {
            if (SetProperty(ref zeroOnly, value))
            {
                RefreshVisibleResults();
            }
        }
    }

    private void RefreshResultsPresentation()
    {
        LevelOptions = Options(sectionLevels.Values.Concat(Results.Select(row => row.LevelCode)),
            "كل المستويات", LevelLabel);
        if (!LevelOptions.Any(option => Same(option.Value, levelFilter)))
        {
            levelFilter = string.Empty;
        }

        IEnumerable<string> knownSections = sectionLevels
            .Where(section => InLevel(section.Value))
            .Select(section => section.Key);
        SectionOptions = Options(knownSections.Concat(Results.Where(row => InLevel(row.LevelCode)).Select(row => row.Section)),
            "كل الأقسام");
        if (!SectionOptions.Any(option => Same(option.Value, sectionFilter)))
        {
            sectionFilter = string.Empty;
        }

        OnPropertyChanged(nameof(LevelOptions));
        OnPropertyChanged(nameof(SectionOptions));
        OnPropertyChanged(nameof(LevelFilter));
        OnPropertyChanged(nameof(SectionFilter));
        RefreshScope();
    }

    private void RefreshScope()
    {
        scopedRows = Results.Where(row => InLevel(row.LevelCode)
            && (sectionFilter.Length == 0 || Same(row.Section, sectionFilter))).ToArray();
        MentionOptions = Options(scopedRows.Select(row => row.Mention), "كل التقديرات");
        if (!MentionOptions.Any(option => Same(option.Value, mentionFilter)))
        {
            mentionFilter = string.Empty;
        }
        OnPropertyChanged(nameof(MentionOptions));
        OnPropertyChanged(nameof(MentionFilter));

        ZeroStudentCount = scopedRows.Count(row => row.HasZeroAssessments);
        int passed = scopedRows.Count(row => row.PassingText == "ناجح");
        int failed = scopedRows.Count(row => row.PassingText == "غير ناجح");
        double[] averages = scopedRows.Select(row => row.GeneralAverage).OfType<double>().ToArray();
        string Format(double? average) => GradeValues.FormatResultAverage(average, CycleCode);
        Metrics =
        [
            new("التلاميذ", Number(scopedRows.Length)),
            new("ناجحون", Number(passed), ResultsMetricTone.Success,
                passed + failed == 0 ? null : $"({Number((int)Math.Round(100d * passed / (passed + failed)))}%)"),
            new("غير ناجحين", Number(failed), ResultsMetricTone.Danger),
            new("صفر في فرض", Number(ZeroStudentCount), ResultsMetricTone.Warning, "تلميذ"),
            new(sectionFilter.Length == 0 ? "متوسط المعدلات" : "معدل القسم",
                Format(averages.Length == 0 ? null : averages.Average()), ResultsMetricTone.Accent),
            new("أعلى / أدنى معدل", Format(averages.Length == 0 ? null : averages.Max()),
                Detail: averages.Length == 0 ? null : Format(averages.Min()) + " /"),
        ];
        OnPropertyChanged(nameof(ZeroStudentCount));
        OnPropertyChanged(nameof(Metrics));
        RefreshVisibleResults();
    }

    private void RefreshVisibleResults()
    {
        string query = ImportNormalizer.FoldArabic(searchText);
        VisibleResults = scopedRows.Where(row =>
            (!ZeroOnly || row.HasZeroAssessments)
            && (MentionFilter.Length == 0 || Same(row.Mention, MentionFilter))
            && (query.Length == 0
                || ImportNormalizer.FoldArabic(row.StudentName).Contains(query, StringComparison.OrdinalIgnoreCase)
                || row.StudentCode.Contains(query, StringComparison.OrdinalIgnoreCase))).ToArray();
        OnPropertyChanged(nameof(VisibleResults));
        OnPropertyChanged(nameof(VisibleCountText));
        OnPropertyChanged(nameof(HasNoVisibleResults));
        OnPropertyChanged(nameof(EmptyResultsText));
    }

    private bool InLevel(string? levelCode) => levelFilter.Length == 0 || Same(levelCode, levelFilter);

    private static ResultsFilterOption[] Options(
        IEnumerable<string?> values, string all, Func<string, string>? label = null) =>
        [
            new(string.Empty, all),
            .. values.OfType<string>().Where(value => !string.IsNullOrWhiteSpace(value))
                .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCulture)
                .Select(value => new ResultsFilterOption(value, label?.Invoke(value) ?? value)),
        ];

    private static string LevelLabel(string code)
    {
        string label = MassarTemplateMatcher.NormalizeLevel(code);
        return label.Length == 0 ? code : label;
    }

    private static bool Same(string? left, string? right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
}
