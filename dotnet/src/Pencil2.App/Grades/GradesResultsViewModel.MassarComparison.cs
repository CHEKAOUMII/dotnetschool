using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Pencil2.App.Common.Errors;
using Pencil2.Application.Grades;
using Pencil2.Application.ImportCenter;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;

namespace Pencil2.App.Grades;

public sealed partial class GradesResultsViewModel
{
    private readonly IMassarAverageComparisonService? massarComparisonService;
    private CancellationTokenSource? massarComparisonCancellation;
    private int massarComparisonGeneration;
    private MassarComparisonRowViewModel[] massarComparisonRows = [];
    private MassarComparisonRowViewModel[] massarComparisonSectionRows = [];
    private MassarComparisonRowViewModel? selectedMassarComparisonRow;
    private string massarComparisonSearchText = string.Empty;
    private string massarComparisonSectionFilter = string.Empty;
    private bool massarComparisonDifferencesOnly;
    private bool showMassarComparisonDetails;
    private bool isMassarComparisonBusy;
    private bool hasMassarComparisonReport;
    private bool isMassarComparisonReportVisible;
    private bool massarComparisonHasError;
    private string? massarComparisonStatusMessage;
    private string? massarComparisonFileName;
    private string? massarComparisonSchoolYear;
    private string? massarComparisonCycleCode;
    private int? massarComparisonSemester;
    private string? massarComparisonReferenceDateLabel;

    public IAsyncRelayCommand CompareMassarCommand { get; private set; } = null!;
    public IRelayCommand CancelMassarComparisonCommand { get; private set; } = null!;
    public IRelayCommand ShowMassarComparisonCommand { get; private set; } = null!;
    public IRelayCommand CloseMassarComparisonCommand { get; private set; } = null!;

    public IReadOnlyList<MassarComparisonRowViewModel> MassarComparisonRows => massarComparisonRows;
    public IReadOnlyList<MassarComparisonRowViewModel> VisibleMassarComparisonRows { get; private set; } = [];
    internal IReadOnlyList<string> MassarComparisonSubjectColumns { get; private set; } = [];
    public IReadOnlyList<ResultsFilterOption> MassarComparisonSectionOptions { get; private set; } = [];
    public IReadOnlyList<ResultsMetric> MassarComparisonMetrics { get; private set; } = [];
    public bool HasMassarComparisonReport => hasMassarComparisonReport;
    public bool IsMassarComparisonBusy => isMassarComparisonBusy;
    public bool IsMassarComparisonReportVisible => isMassarComparisonReportVisible;
    public bool CanShowMassarComparisonReport => hasMassarComparisonReport && !isMassarComparisonReportVisible;
    public bool HasNoVisibleMassarComparisonRows =>
        hasMassarComparisonReport && VisibleMassarComparisonRows.Count == 0;
    public bool HasMassarComparisonInformationMessage =>
        !massarComparisonHasError && !string.IsNullOrWhiteSpace(massarComparisonStatusMessage);
    public bool MassarComparisonHasError => massarComparisonHasError;
    public string ResultsBusyText => IsMassarComparisonBusy ? "جارٍ مقارنة ملف مسار…" : "جارٍ حساب المعدلات…";
    public string MassarComparisonVisibleCountText =>
        $"{VisibleMassarComparisonRows.Count} من {massarComparisonSectionRows.Length}";
    public string MassarComparisonEmptyText => massarComparisonSectionRows.Length > 0
        ? "غيّر البحث أو مرشح الفروق لعرض سطور أخرى."
        : massarComparisonSectionFilter.Length > 0
            ? $"لا توجد ورقة قابلة للمقارنة للقسم {massarComparisonSectionFilter} في ملف مسار."
            : "لم يحتوِ ملف مسار على سطور تلاميذ قابلة للمقارنة.";
    public string? MassarComparisonStatusMessage => massarComparisonStatusMessage;
    public string MassarComparisonContextText
    {
        get
        {
            string[] values =
            [
                string.IsNullOrWhiteSpace(massarComparisonFileName)
                    ? "ملف مسار"
                    : $"الملف: {massarComparisonFileName}",
                string.IsNullOrWhiteSpace(massarComparisonSchoolYear)
                    ? string.Empty
                    : $"السنة: {massarComparisonSchoolYear}",
                string.IsNullOrWhiteSpace(massarComparisonCycleCode)
                    ? string.Empty
                    : $"السلك: {CycleLabel(massarComparisonCycleCode)}",
                massarComparisonSemester is null
                    ? string.Empty
                    : $"الدورة: {massarComparisonSemester.Value}",
                massarComparisonReferenceDateLabel ?? string.Empty,
            ];
            return string.Join(" · ", values.Where(value => value.Length > 0));
        }
    }

    public MassarComparisonRowViewModel? SelectedMassarComparisonRow
    {
        get => selectedMassarComparisonRow;
        set => SetProperty(ref selectedMassarComparisonRow, value);
    }

    public bool ShowMassarComparisonDetails
    {
        get => showMassarComparisonDetails;
        set => SetProperty(ref showMassarComparisonDetails, value);
    }

    public string MassarComparisonSearchText
    {
        get => massarComparisonSearchText;
        set
        {
            if (SetProperty(ref massarComparisonSearchText, value ?? string.Empty))
            {
                RefreshVisibleMassarComparisonRows();
            }
        }
    }

    public string MassarComparisonSectionFilter
    {
        get => massarComparisonSectionFilter;
        set
        {
            if (value is not null && SetProperty(ref massarComparisonSectionFilter,
                ImportNormalizer.NormalizeSectionCode(value)))
            {
                RefreshMassarComparisonSection();
            }
        }
    }

    public bool MassarComparisonDifferencesOnly
    {
        get => massarComparisonDifferencesOnly;
        set
        {
            if (SetProperty(ref massarComparisonDifferencesOnly, value))
            {
                RefreshVisibleMassarComparisonRows();
            }
        }
    }

    private void InitializeMassarComparison()
    {
        PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(IsBusy))
            {
                NotifyMassarComparisonCommands();
            }
        };
        NotifyMassarComparisonCommands();
    }

    public async Task CompareMassarFileAsync(string path, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(path))
        {
            SetMassarComparisonFailure("اختر ملف Excel من مسار للمتابعة.");
            return;
        }

        if (massarComparisonService is null)
        {
            SetMassarComparisonFailure("خدمة المقارنة مع مسار غير متاحة حالياً.");
            return;
        }

        if (string.IsNullOrWhiteSpace(SchoolYear) || string.IsNullOrWhiteSpace(CycleCode))
        {
            SetMassarComparisonFailure("حدّد سنة الجلسة والسلك قبل المقارنة مع مسار.");
            return;
        }

        string requestedYear = SchoolYear;
        string requestedCycle = CycleCode;
        DateOnly? requestedReferenceDate = ReferenceDate;
        string? requestedReferenceDateText = ReferenceDateText;
        string? preferredSection = IsMassarComparisonReportVisible ? MassarComparisonSectionFilter
            : SectionFilter.Length > 0 ? SectionFilter : ClassName;
        int generation = BeginMassarComparison(path);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        massarComparisonCancellation = linked;

        try
        {
            MassarAverageComparisonReport report = await massarComparisonService.CompareAsync(
                new MassarAverageComparisonRequest(
                    path, requestedYear, requestedCycle, requestedReferenceDate, requestedReferenceDateText),
                linked.Token).ConfigureAwait(true);

            if (generation != massarComparisonGeneration || linked.IsCancellationRequested)
            {
                return;
            }

            ApplyMassarComparisonReport(report, preferredSection);
        }
        catch (OperationCanceledException)
        {
            if (generation == massarComparisonGeneration && !PageToken.IsCancellationRequested)
            {
                SetMassarComparisonInformation("أُلغيت المقارنة مع مسار ولم تُحفظ أي بيانات.");
            }
        }
        catch (MassarAverageWorkbookException exception)
        {
            if (generation != massarComparisonGeneration)
            {
                return;
            }

            SetMassarComparisonFailure(DescribeError(exception).Message);
        }
        catch (IOException exception)
        {
            if (generation != massarComparisonGeneration)
            {
                return;
            }

            SetMassarComparisonFailure(
                "تعذر فتح ملف مسار. تحقّق من أن الملف موجود ومتاح للقراءة ثم أعد المحاولة.",
                exception);
        }
        catch (UnauthorizedAccessException exception)
        {
            if (generation != massarComparisonGeneration)
            {
                return;
            }

            SetMassarComparisonFailure(
                "ليست لديك صلاحية قراءة ملف مسار المحدد. اختر ملفاً متاحاً للقراءة.",
                exception);
        }
        catch (Exception exception)
        {
            if (generation != massarComparisonGeneration)
            {
                return;
            }

            UserError error = DescribeError(exception);
            SetMassarComparisonFailure("تعذرت المقارنة مع مسار. " + error.Message);
        }
        finally
        {
            if (generation == massarComparisonGeneration)
            {
                SetMassarComparisonBusy(false);
            }

            if (ReferenceEquals(massarComparisonCancellation, linked))
            {
                massarComparisonCancellation = null;
            }
        }
    }

    private async Task CompareMassarAsync(CancellationToken ct)
    {
        if (CycleCode != CycleCodes.Collegial)
        {
            SetMassarComparisonFailure("مقارنة معدلات مسار متاحة حالياً للسلك الثانوي الإعدادي فقط.");
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "اختيار ملف MoyenneCc من مسار",
            Filter = "ملفات Excel من مسار (*.xlsx)|*.xlsx",
            DefaultExt = ".xlsx",
            CheckFileExists = true,
            Multiselect = false,
        };

        try
        {
            if (dialog.ShowDialog() == true)
            {
                await CompareMassarFileAsync(dialog.FileName, ct).ConfigureAwait(true);
            }
        }
        catch (OperationCanceledException)
        {
            if (!PageToken.IsCancellationRequested)
            {
                SetMassarComparisonInformation("أُلغيت المقارنة مع مسار ولم تُحفظ أي بيانات.");
            }
        }
        catch (Exception exception)
        {
            UserError error = DescribeError(exception);
            SetMassarComparisonFailure(
                "تعذر فتح نافذة اختيار ملف مسار. حاول مرة أخرى.",
                referenceSuffix: error.ReferenceSuffix);
        }
    }

    private int BeginMassarComparison(string path)
    {
        massarComparisonCancellation?.Cancel();
        int generation = ++massarComparisonGeneration;
        ClearMassarComparisonReport();
        massarComparisonFileName = Path.GetFileName(path);
        SetMassarComparisonBusy(true);
        SetMassarComparisonInformation($"جارٍ قراءة {massarComparisonFileName} ومقارنته بسياق النتائج الحالي…");
        OnPropertyChanged(nameof(MassarComparisonContextText));
        return generation;
    }

    private void ApplyMassarComparisonReport(MassarAverageComparisonReport report, string? preferredSection)
    {
        var subjects = report.Rows.SelectMany(row => row.Subjects)
            .Select(subject => (Key: MassarComparisonSubjectViewModel.KeyFor(subject.SubjectCode, subject.Subject),
                Label: subject.Subject))
            .DistinctBy(subject => subject.Key, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        string[] subjectKeys = subjects.Select(subject => subject.Key).ToArray();
        MassarComparisonSubjectColumns = subjects.Select(subject => subject.Label).ToArray();
        massarComparisonRows = report.Rows
            .Select(row => new MassarComparisonRowViewModel(row, report.CycleCode, subjectKeys))
            .ToArray();
        massarComparisonFileName = report.FileName;
        massarComparisonSchoolYear = report.SchoolYear;
        massarComparisonCycleCode = report.CycleCode;
        massarComparisonSemester = report.Semester;
        massarComparisonReferenceDateLabel = report.ReferenceDateLabel
            ?? ReferenceDateLabel
            ?? (string.IsNullOrWhiteSpace(ReferenceDateText) ? null : $"تاريخ الحساب: {ReferenceDateText}");
        massarComparisonSearchText = string.Empty;
        massarComparisonSectionFilter = ImportNormalizer.NormalizeSectionCode(preferredSection
            ?? massarComparisonRows.FirstOrDefault(row =>
                row.AppAverage.HasValue && row.MassarAverage.HasValue
                || row.Subjects.Any(subject => subject.AppAverage.HasValue && subject.MassarAverage.HasValue))?.Section);
        massarComparisonDifferencesOnly = false;

        MassarComparisonSectionOptions = Options(
            massarComparisonRows.Select(row => ImportNormalizer.NormalizeSectionCode(row.Section))
                .Append(massarComparisonSectionFilter),
            "كل الأقسام");

        hasMassarComparisonReport = true;
        isMassarComparisonReportVisible = true;
        RefreshMassarComparisonSection();
        OnPropertyChanged(nameof(MassarComparisonSubjectColumns));
        SetMassarComparisonInformation(
            $"اكتملت مقارنة {massarComparisonRows.Length.ToString(CultureInfo.InvariantCulture)} سطراً مع مسار.");
        OnPropertyChanged(nameof(MassarComparisonRows));
        OnPropertyChanged(nameof(MassarComparisonSectionOptions));
        OnPropertyChanged(nameof(MassarComparisonSearchText));
        OnPropertyChanged(nameof(MassarComparisonSectionFilter));
        OnPropertyChanged(nameof(MassarComparisonDifferencesOnly));
        OnPropertyChanged(nameof(HasMassarComparisonReport));
        OnPropertyChanged(nameof(IsMassarComparisonReportVisible));
        OnPropertyChanged(nameof(CanShowMassarComparisonReport));
        OnPropertyChanged(nameof(MassarComparisonContextText));
        NotifyMassarComparisonCommands();
    }

    private void RefreshMassarComparisonSection()
    {
        massarComparisonSectionRows = massarComparisonSectionFilter.Length == 0
            ? massarComparisonRows
            : massarComparisonRows.Where(row =>
                ImportNormalizer.NormalizeSectionCode(row.Section) == massarComparisonSectionFilter).ToArray();
        int matches = massarComparisonSectionRows.Count(row => row.IsMatch);
        int differences = massarComparisonSectionRows.Count(row => row.IsDifference);
        int review = massarComparisonSectionRows.Length - matches - differences;
        int reconstructed = massarComparisonSectionRows.Count(row => row.HasReconstructedAverage);
        MassarComparisonMetrics =
        [
            new("السطور", massarComparisonSectionRows.Length.ToString(CultureInfo.InvariantCulture),
                Detail: reconstructed == 0 ? null : $"أعيد تجميع {reconstructed} معدل دورة"),
            new("مطابقة", matches.ToString(CultureInfo.InvariantCulture), ResultsMetricTone.Success),
            new("اختلاف في المعدل", differences.ToString(CultureInfo.InvariantCulture), ResultsMetricTone.Danger),
            new("للمراجعة", review.ToString(CultureInfo.InvariantCulture), ResultsMetricTone.Warning),
        ];
        OnPropertyChanged(nameof(MassarComparisonMetrics));
        RefreshVisibleMassarComparisonRows();
    }

    private void RefreshVisibleMassarComparisonRows()
    {
        string query = ImportNormalizer.FoldArabic(massarComparisonSearchText);
        VisibleMassarComparisonRows = massarComparisonSectionRows.Where(row =>
            (!massarComparisonDifferencesOnly || !row.IsMatch)
            && (query.Length == 0
                || ImportNormalizer.FoldArabic(row.StudentName).Contains(query, StringComparison.OrdinalIgnoreCase)
                || row.StudentCode.Contains(query, StringComparison.OrdinalIgnoreCase)))
            .ToArray();

        if (selectedMassarComparisonRow is null
            || !VisibleMassarComparisonRows.Contains(selectedMassarComparisonRow))
        {
            selectedMassarComparisonRow = VisibleMassarComparisonRows.Count == 0
                ? null
                : VisibleMassarComparisonRows[0];
        }

        OnPropertyChanged(nameof(VisibleMassarComparisonRows));
        OnPropertyChanged(nameof(SelectedMassarComparisonRow));
        OnPropertyChanged(nameof(MassarComparisonVisibleCountText));
        OnPropertyChanged(nameof(HasNoVisibleMassarComparisonRows));
        OnPropertyChanged(nameof(MassarComparisonEmptyText));
    }

    private void InvalidateMassarComparison()
    {
        ++massarComparisonGeneration;
        massarComparisonCancellation?.Cancel();
        ClearMassarComparisonReport();
        SetMassarComparisonBusy(false);
        SetMassarComparisonInformation(null);
        OnPropertyChanged(nameof(MassarComparisonContextText));
    }

    private void ClearMassarComparisonReport()
    {
        massarComparisonRows = [];
        massarComparisonSectionRows = [];
        VisibleMassarComparisonRows = [];
        MassarComparisonSubjectColumns = [];
        ShowMassarComparisonDetails = false;
        MassarComparisonSectionOptions = [];
        MassarComparisonMetrics = [];
        selectedMassarComparisonRow = null;
        massarComparisonSearchText = string.Empty;
        massarComparisonSectionFilter = string.Empty;
        massarComparisonDifferencesOnly = false;
        massarComparisonFileName = null;
        massarComparisonSchoolYear = null;
        massarComparisonCycleCode = null;
        massarComparisonSemester = null;
        massarComparisonReferenceDateLabel = null;
        hasMassarComparisonReport = false;
        isMassarComparisonReportVisible = false;
        OnPropertyChanged(nameof(MassarComparisonRows));
        OnPropertyChanged(nameof(VisibleMassarComparisonRows));
        OnPropertyChanged(nameof(MassarComparisonSubjectColumns));
        OnPropertyChanged(nameof(MassarComparisonSectionOptions));
        OnPropertyChanged(nameof(MassarComparisonMetrics));
        OnPropertyChanged(nameof(SelectedMassarComparisonRow));
        OnPropertyChanged(nameof(MassarComparisonSearchText));
        OnPropertyChanged(nameof(MassarComparisonSectionFilter));
        OnPropertyChanged(nameof(MassarComparisonDifferencesOnly));
        OnPropertyChanged(nameof(MassarComparisonVisibleCountText));
        OnPropertyChanged(nameof(HasNoVisibleMassarComparisonRows));
        OnPropertyChanged(nameof(MassarComparisonEmptyText));
        OnPropertyChanged(nameof(HasMassarComparisonReport));
        OnPropertyChanged(nameof(IsMassarComparisonReportVisible));
        OnPropertyChanged(nameof(CanShowMassarComparisonReport));
        NotifyMassarComparisonCommands();
    }

    private void CancelMassarComparison()
    {
        massarComparisonCancellation?.Cancel();
        SetMassarComparisonInformation("جارٍ إيقاف المقارنة…");
    }

    private void ShowMassarComparison()
    {
        if (!hasMassarComparisonReport)
        {
            return;
        }

        SetMassarComparisonReportVisible(true);
    }

    private void CloseMassarComparison()
    {
        SetMassarComparisonReportVisible(false);
    }

    private void SetMassarComparisonReportVisible(bool visible)
    {
        if (SetProperty(ref isMassarComparisonReportVisible, visible, nameof(IsMassarComparisonReportVisible)))
        {
            OnPropertyChanged(nameof(CanShowMassarComparisonReport));
            NotifyMassarComparisonCommands();
        }
    }

    private void SetMassarComparisonBusy(bool busy)
    {
        if (SetProperty(ref isMassarComparisonBusy, busy, nameof(IsMassarComparisonBusy)))
        {
            OnPropertyChanged(nameof(ResultsBusyText));
            NotifyMassarComparisonCommands();
        }
    }

    private void SetMassarComparisonInformation(string? message)
    {
        massarComparisonHasError = false;
        massarComparisonStatusMessage = message;
        OnPropertyChanged(nameof(MassarComparisonHasError));
        OnPropertyChanged(nameof(MassarComparisonStatusMessage));
        OnPropertyChanged(nameof(HasMassarComparisonInformationMessage));
    }

    private void SetMassarComparisonFailure(
        string message, Exception? exception = null, string? referenceSuffix = null)
    {
        if (exception is not null && referenceSuffix is null)
        {
            referenceSuffix = DescribeError(exception).ReferenceSuffix;
        }

        massarComparisonHasError = true;
        massarComparisonStatusMessage = message + (referenceSuffix ?? string.Empty);
        OnPropertyChanged(nameof(MassarComparisonHasError));
        OnPropertyChanged(nameof(MassarComparisonStatusMessage));
        OnPropertyChanged(nameof(HasMassarComparisonInformationMessage));
    }

    private void NotifyMassarComparisonCommands()
    {
        CompareMassarCommand?.NotifyCanExecuteChanged();
        CancelMassarComparisonCommand?.NotifyCanExecuteChanged();
        ShowMassarComparisonCommand?.NotifyCanExecuteChanged();
        CloseMassarComparisonCommand?.NotifyCanExecuteChanged();
        if (ComputeCommand is IAsyncRelayCommand computeCommand)
        {
            computeCommand.NotifyCanExecuteChanged();
        }
    }

    private static string CycleLabel(string? cycleCode) => cycleCode switch
    {
        CycleCodes.Primary => "الابتدائي",
        CycleCodes.Collegial => "الثانوي الإعدادي",
        CycleCodes.Qualifiant => "الثانوي التأهيلي",
        _ => cycleCode ?? string.Empty,
    };

    public override void Dispose()
    {
        InvalidateMassarComparison();
        massarComparisonCancellation = null;
        base.Dispose();
    }
}

public sealed class MassarComparisonRowViewModel
{
    internal MassarComparisonRowViewModel(
        MassarAverageComparisonRow row, string cycleCode, IReadOnlyList<string> subjectKeys)
    {
        StudentCode = row.StudentCode;
        StudentName = row.StudentName;
        Section = row.Section;
        LocalSection = row.LocalSection;
        SourceSheet = row.SourceSheet;
        SourceRow = row.SourceRow;
        AppAverage = row.AppAverage;
        MassarAverage = row.MassarAverage;
        ReconstructedAverage = row.ReconstructedAverage;
        Status = row.Status;
        Delta = ComparisonDelta(Status, AppAverage, MassarAverage);
        ReconstructedDelta = Subtract(ReconstructedAverage, MassarAverage);
        AppAverageText = GradeValues.FormatResultAverage(AppAverage, cycleCode);
        MassarAverageText = GradeValues.FormatResultAverage(MassarAverage, cycleCode);
        ReconstructedAverageText = GradeValues.FormatResultAverage(ReconstructedAverage, cycleCode);
        DeltaText = FormatDelta(Delta);
        ReconstructedDeltaText = FormatDelta(ReconstructedDelta);
        Subjects = row.Subjects
            .Select(subject => new MassarComparisonSubjectViewModel(subject, cycleCode))
            .ToArray();
        var subjectsByKey = Subjects.ToLookup(subject =>
            MassarComparisonSubjectViewModel.KeyFor(subject.SubjectCode, subject.Subject),
            StringComparer.OrdinalIgnoreCase);
        SubjectCells = subjectKeys.Select(key => subjectsByKey[key].FirstOrDefault()).ToArray();
    }

    public string StudentCode { get; }
    public string StudentName { get; }
    public string? Section { get; }
    public string? LocalSection { get; }
    public string? SourceSheet { get; }
    public int? SourceRow { get; }
    public double? AppAverage { get; }
    public double? MassarAverage { get; }
    public double? ReconstructedAverage { get; }
    public double? Delta { get; }
    public double? ReconstructedDelta { get; }
    public MassarAverageComparisonStatus Status { get; }
    public IReadOnlyList<MassarComparisonSubjectViewModel> Subjects { get; }
    public IReadOnlyList<MassarComparisonSubjectViewModel?> SubjectCells { get; }
    public string AppAverageText { get; }
    public string MassarAverageText { get; }
    public string ReconstructedAverageText { get; }
    public string DeltaText { get; }
    public string ReconstructedDeltaText { get; }
    public bool IsMatch => Status == MassarAverageComparisonStatus.Match;
    public bool IsDifference => Status == MassarAverageComparisonStatus.Difference;
    public bool IsError => Status == MassarAverageComparisonStatus.StudentNotFound;
    public bool IsWarning => !IsMatch && !IsDifference && !IsError;
    public bool HasReconstructedAverage => ReconstructedAverage.HasValue;
    public bool HasSubjects => Subjects.Count > 0;
    public bool HasPositiveDelta => Delta is > 0;
    public bool HasNegativeDelta => Delta is < 0;
    public string StatusText => IsDifference && Delta == 0 ? "فرق في معدلات المواد" : StatusLabel(Status);
    public string SectionText => string.IsNullOrWhiteSpace(Section) ? "غير محدد" : Section;
    public string SectionDetailText => string.IsNullOrWhiteSpace(LocalSection)
        ? string.Empty
        : Same(LocalSection, Section) ? "مطابق للتطبيق" : $"في التطبيق: {LocalSection}";
    public string SourceContextText => SourceSheet is null && SourceRow is null
        ? "لا يوجد سطر مقابل في ورقة هذا القسم"
        : string.Join(" · ", new[]
        {
            string.IsNullOrWhiteSpace(SourceSheet) ? "ورقة غير معروفة" : $"ورقة: {SourceSheet}",
            SourceRow is null ? string.Empty : $"السطر: {SourceRow.Value}",
        }.Where(value => value.Length > 0));
    public string ReconstructionContextText => HasReconstructedAverage
        ? "أعيد تجميع معدلات مواد مسار بقواعد التطبيق؛ يعرض هذا العمود النتيجة الجديدة والفرق عن مسار."
        : "لا تتوفر إعادة تجميع لمعدلات مواد هذا السطر.";

    internal static double? ComparisonDelta(MassarAverageComparisonStatus status, double? left, double? right) =>
        status is MassarAverageComparisonStatus.Match or MassarAverageComparisonStatus.Difference
            or MassarAverageComparisonStatus.MissingMarks
            ? Subtract(left, right)
            : null;

    private static double? Subtract(double? left, double? right) =>
        left is { } l && right is { } r
        && !double.IsNaN(l) && !double.IsInfinity(l)
        && !double.IsNaN(r) && !double.IsInfinity(r)
            ? GradeValues.Round2(l - r)
            : null;

    internal static string FormatDelta(double? value) =>
        value is { } delta && !double.IsNaN(delta) && !double.IsInfinity(delta)
            ? GradeValues.Round2(delta).ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture)
            : GradeValues.AveragePlaceholder;

    internal static string StatusLabel(MassarAverageComparisonStatus status) => status switch
    {
        MassarAverageComparisonStatus.Match => "مطابق",
        MassarAverageComparisonStatus.Difference => "فرق في المعدل",
        MassarAverageComparisonStatus.MissingReference => "مرجع مسار ناقص",
        MassarAverageComparisonStatus.MissingMarks => "النقط غير مكتملة",
        MassarAverageComparisonStatus.MissingRule => "قاعدة الحساب غير متوفرة",
        MassarAverageComparisonStatus.StudentNotFound => "التلميذ غير موجود",
        MassarAverageComparisonStatus.SectionMismatch => "القسم غير متطابق",
        _ => "غير محدد",
    };

    private static bool Same(string? left, string? right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}

public sealed class MassarComparisonSubjectViewModel
{
    public MassarComparisonSubjectViewModel(MassarAverageSubjectComparison subject, string cycleCode)
    {
        SubjectCode = subject.SubjectCode;
        Subject = subject.Subject;
        AppAverage = subject.AppAverage;
        MassarAverage = subject.MassarAverage;
        Status = subject.Status;
        Delta = MassarComparisonRowViewModel.ComparisonDelta(Status, AppAverage, MassarAverage);
        AppAverageText = GradeValues.FormatResultAverage(AppAverage, cycleCode);
        MassarAverageText = GradeValues.FormatResultAverage(MassarAverage, cycleCode);
        DeltaText = MassarComparisonRowViewModel.FormatDelta(Delta);
        CalculationInputsText = BuildCalculationInputs(subject.Calculation, cycleCode);
    }

    public string? SubjectCode { get; }
    public string Subject { get; }
    public double? AppAverage { get; }
    public double? MassarAverage { get; }
    public double? Delta { get; }
    public MassarAverageComparisonStatus Status { get; }
    public string AppAverageText { get; }
    public string MassarAverageText { get; }
    public string DeltaText { get; }
    public string CalculationInputsText { get; }
    public bool IsMatch => Status == MassarAverageComparisonStatus.Match;
    public bool IsDifference => Status == MassarAverageComparisonStatus.Difference;
    public bool IsError => Status == MassarAverageComparisonStatus.StudentNotFound;
    public bool IsWarning => !IsMatch && !IsDifference && !IsError;
    public bool HasPositiveDelta => Delta is > 0;
    public bool HasNegativeDelta => Delta is < 0;
    public string SubjectLabel => string.IsNullOrWhiteSpace(SubjectCode)
        ? Subject
        : $"{Subject} ({SubjectCode})";
    public string StatusText => MassarComparisonRowViewModel.StatusLabel(Status);
    public bool NeedsReview => !IsMatch && !IsDifference && (AppAverage.HasValue || MassarAverage.HasValue);
    public string ComparisonText =>
        $"{Subject} · التطبيق {AppAverageText} · مسار {MassarAverageText} · {StatusText}"
        + (Delta.HasValue && !IsMatch ? $" · الفرق {DeltaText}" : string.Empty);

    internal static string KeyFor(string? subjectCode, string subject) => string.IsNullOrWhiteSpace(subjectCode)
        ? "NAME:" + LookupNormalizer.Normalize(subject)
        : "CODE:" + subjectCode;

    private static string BuildCalculationInputs(ClassResultSubjectDetails? calculation, string cycleCode)
    {
        if (calculation is null)
        {
            return "لا تتوفر مدخلات تفصيلية للحساب.";
        }

        var inputs = new List<string>();
        if (calculation.Coefficient?.Details.LevelCode is { Length: > 0 } levelCode)
        {
            inputs.Add($"المستوى المستخدم: {levelCode}");
        }

        inputs.Add($"معدل التطبيق المحتسب: {GradeValues.FormatResultAverage(calculation.Average, cycleCode)}");
        if (calculation.Average is { } average && Math.Abs(average - GradeValues.Round2(average)) >= 1e-6)
        {
            inputs.Add($"قبل التقريب: {average.ToString("0.####", CultureInfo.InvariantCulture)}");
        }
        if (calculation.ExpectedExamCount is { } expected)
        {
            inputs.Add($"عدد الفروض المتوقع: {expected.ToString(CultureInfo.InvariantCulture)}");
        }

        if (calculation.Assessments.Count > 0)
        {
            inputs.Add("النقط: " + string.Join("، ", calculation.Assessments.Select(mark =>
            {
                string value = mark.IsJustifiedAbsence
                    ? "غياب مبرر"
                    : GradeValues.FormatResultAverage(mark.Mark, cycleCode);
                return $"{AssessmentLabel(mark.Assessment)}: {value}";
            })));
        }

        if (calculation.Weights is { } weights)
        {
            inputs.Add(
                $"الأوزان: الفروض {(weights.ExamWeight * 100).ToString("0.##", CultureInfo.InvariantCulture)}% · "
                + $"الأنشطة {(weights.ActivityWeight * 100).ToString("0.##", CultureInfo.InvariantCulture)}% "
                + $"({(weights.IsAuthoritative ? "معتمدة" : "احتياطية للعرض")})"
                + (string.IsNullOrWhiteSpace(weights.Code) ? string.Empty : $" · الرمز: {weights.Code}"));
        }

        if (calculation.Coefficient is { } coefficient)
        {
            inputs.Add(coefficient.Ok
                ? $"المعامل: {coefficient.Coefficient.ToString(CultureInfo.InvariantCulture)}"
                  + (string.IsNullOrWhiteSpace(coefficient.Source) ? string.Empty : $" · المصدر: {coefficient.Source}")
                : "المعامل: " + StageRuleErrorCodes.GetMessage(coefficient.Code));
        }

        if (!string.IsNullOrWhiteSpace(calculation.RuleError))
        {
            inputs.Add("تعذر الحساب: " + StageRuleErrorCodes.GetMessage(calculation.RuleError));
        }

        return inputs.Count == 0 ? "لا تتوفر مدخلات تفصيلية للحساب." : string.Join(Environment.NewLine, inputs);
    }

    private static string AssessmentLabel(string? assessment)
    {
        assessment ??= string.Empty;
        if (string.Equals(assessment, "ACTIVITIES", StringComparison.OrdinalIgnoreCase))
        {
            return "الأنشطة المندمجة";
        }

        const string examPrefix = "EXAM_";
        return assessment.StartsWith(examPrefix, StringComparison.OrdinalIgnoreCase)
            ? "الفرض " + assessment[examPrefix.Length..]
            : assessment;
    }
}
