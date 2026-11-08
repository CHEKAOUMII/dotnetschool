// Pencil2 — M4 grades UI (package rules-grades-core).
// GradesSheetsViewModel: grade entry grid (server paging 20, filters).
// GradesResultsViewModel: weighted results + mentions + export gate.
using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Application.StageRules;
using Pencil2.Application.Students;
using Pencil2.App.Services;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;

namespace Pencil2.App.Grades;

public sealed class GradeRowViewModel : ObservableObject
{
    private double? grade;
    private bool isDirty;
    private bool suppressDirty;
    private bool hasParseError;
    private readonly Action? onEdited;

    public GradeRowViewModel(Action? onEdited = null)
    {
        this.onEdited = onEdited;
    }

    public int Id { get; set; }
    public string StudentCode { get; set; } = string.Empty;
    public string StudentName { get; set; } = string.Empty;
    public string Subject { get; set; } = string.Empty;
    public string? Semester { get; set; }
    public string? Absence { get; set; }

    public double? Grade
    {
        get => grade;
        set
        {
            if (SetProperty(ref grade, value) && !suppressDirty)
            {
                IsDirty = true;
                onEdited?.Invoke();
            }
        }
    }

    public bool IsDirty
    {
        get => isDirty;
        private set => SetProperty(ref isDirty, value);
    }

    public bool HasParseError
    {
        get => hasParseError;
        set
        {
            if (SetProperty(ref hasParseError, value))
            {
                if (value && !suppressDirty)
                {
                    IsDirty = true;
                    onEdited?.Invoke();
                }
            }
        }
    }

    public void MarkClean()
    {
        suppressDirty = true;
        try
        {
            IsDirty = false;
            HasParseError = false;
        }
        finally
        {
            suppressDirty = false;
        }
    }
}

public sealed class GradeCorrectionEditorViewModel : PageViewModel
{
    private double? proposedGrade;
    private bool isJustifiedAbsence;
    private string proposedGradeText = string.Empty;

    public GradeCorrectionEditorViewModel(
        ICommandErrorSink errorSink,
        GradeCorrectionSnapshot snapshot,
        Func<Task> onConfirm,
        Action onCancel)
        : base(errorSink)
    {
        Snapshot = snapshot;
        ProposedGrade = snapshot.Grade;
        IsJustifiedAbsence = string.Equals(snapshot.Absence, GradeValues.JustifiedAbsence, StringComparison.OrdinalIgnoreCase);
        ConfirmCommand = GuardedCommand(_ => onConfirm());
        CancelCommand = GuardedSyncCommand(onCancel);
    }

    public GradeCorrectionSnapshot Snapshot { get; }
    public int GradeId => Snapshot.GradeId;
    public string StudentCode => Snapshot.StudentCode;
    public string StudentName => Snapshot.StudentName;
    public string Subject => Snapshot.Subject;
    public string? Semester => Snapshot.Semester;
    public string AssessmentText => Pencil2.Application.ImportCenter.NotesCc.NotesCcAssessments
        .ResolveCode(Snapshot.Assessment)?.HeaderAr ?? "تقييم غير محدد";
    public double? OldGrade => Snapshot.Grade;
    public string? OldAbsence => Snapshot.Absence;
    public string OldValueText => OldAbsence is not null ? "غياب مبرر"
        : OldGrade?.ToString(System.Globalization.CultureInfo.CurrentCulture) ?? "بدون نقطة";

    public double? ProposedGrade
    {
        get => proposedGrade;
        set => ProposedGradeText = value?.ToString(System.Globalization.CultureInfo.CurrentCulture) ?? string.Empty;
    }

    public string ProposedGradeText
    {
        get => proposedGradeText;
        set
        {
            if (!SetProperty(ref proposedGradeText, value))
            {
                return;
            }
            bool parsed = double.TryParse(value, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.CurrentCulture, out double number)
                || double.TryParse(value, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out number);
            HasParseError = !string.IsNullOrWhiteSpace(value) && !parsed;
            SetProperty(ref proposedGrade, parsed ? number : null, nameof(ProposedGrade));
            if (parsed)
            {
                SetProperty(ref isJustifiedAbsence, false, nameof(IsJustifiedAbsence));
            }
            OnPropertyChanged(nameof(HasParseError));
        }
    }

    public bool HasParseError { get; private set; }

    public bool IsJustifiedAbsence
    {
        get => isJustifiedAbsence;
        set
        {
            if (SetProperty(ref isJustifiedAbsence, value) && value)
            {
                ProposedGradeText = string.Empty;
            }
        }
    }

    public IAsyncRelayCommand ConfirmCommand { get; }
    public IRelayCommand CancelCommand { get; }
}

public sealed partial class GradesSheetsViewModel : PageViewModel, IPageActivation, IDisposable
{
    private readonly GradeService grades;
    private readonly Pencil2.Application.Auth.IAcademicWriteGuard? guard;
    private readonly ISchoolYearProvider? schoolYears;
    private readonly ICycleProvider? cycles;
    private CancellationTokenSource? loadCts;
    private int total;
    private int page = 1;
    private string? statusMessage;
    private bool isReadOnly;
    private string? readOnlyReason;

    private readonly IStudentRepository? students;
    private readonly IMessageService? messages;

    public GradesSheetsViewModel(
        GradeService grades,
        ICommandErrorSink errors,
        Pencil2.Application.Auth.IAcademicWriteGuard? guard = null,
        IStudentRepository? students = null,
        IMessageService? messages = null,
        ISchoolYearProvider? schoolYears = null,
        ICycleProvider? cycles = null,
        Pencil2.Application.Auth.ICorrectionSession? correctionSession = null,
        Pencil2.Application.Auth.CorrectionExecution? corrections = null,
        TimeProvider? clock = null)
        : base(errors)
    {
        this.grades = grades;
        this.guard = guard;
        this.students = students;
        this.messages = messages;
        this.schoolYears = schoolYears;
        this.cycles = cycles;
        this.correctionSession = correctionSession;
        this.corrections = corrections;
        this.clock = clock ?? TimeProvider.System;
        Rows = new ObservableCollection<GradeRowViewModel>();
        LoadCommand = GuardedCommand(ct => LoadAsync(ct));
        SaveCommand = GuardedCommand(ct => SaveAsync(ct));
        BeginCorrectionCommand = GuardedCommand(BeginCorrectionAsync, () => CanCorrect);
        BeginTeacherCorrectionCommand = GuardedCommand(BeginTeacherCorrectionAsync, () => CanCorrectTeacher);
        if (schoolYears is not null)
        {
            schoolYears.ActiveYearChanged += InvalidateCorrectionForYear;
        }
        if (correctionSession is AppSession appSession)
        {
            appSession.ContextChanged += InvalidateCorrectionContext;
        }
    }

    public async Task ActivateAsync(CancellationToken ct = default)
    {
        if (schoolYears != null)
        {
            Filter.SchoolYear = await schoolYears.GetActiveAsync(ct).ConfigureAwait(true) ?? string.Empty;
        }

        if (cycles != null)
        {
            Filter.CycleCode = await cycles.GetActiveAsync(ct).ConfigureAwait(true) ?? string.Empty;
        }

        OnPropertyChanged(nameof(Filter));
        await LoadAsync(ct).ConfigureAwait(true);
    }

    public bool IsReadOnly
    {
        get => isReadOnly;
        private set
        {
            if (SetProperty(ref isReadOnly, value))
            {
                OnPropertyChanged(nameof(CanSave));
                RaiseCorrectionState();
                RaiseTeacherCorrectionState();
            }
        }
    }

    public bool CanSave => !IsReadOnly;

    public string? ReadOnlyReason
    {
        get => readOnlyReason;
        private set => SetProperty(ref readOnlyReason, value);
    }

    public ObservableCollection<GradeRowViewModel> Rows { get; }

    public bool IsEmpty => Rows.Count == 0;

    public GradeFilter Filter { get; } = new() { PageSize = 20 };

    public int Page
    {
        get => page;
        set => SetProperty(ref page, value);
    }

    public int Total
    {
        get => total;
        private set => SetProperty(ref total, value);
    }

    public string? StatusMessage
    {
        get => statusMessage;
        private set => SetProperty(ref statusMessage, value);
    }

    public ICommand LoadCommand { get; }

    public ICommand SaveCommand { get; }

    public async Task LoadAsync(CancellationToken ct = default)
    {
        if (IsDirty && messages is not null)
        {
            var answer = await messages.ConfirmAsync(new ConfirmRequest(
                "تغييرات غير محفوظة",
                "توجد تغييرات غير محفوظة، هل تريد المتابعة وتجاهل التغييرات؟",
                ConfirmType.Warning), ct).ConfigureAwait(true);
            if (!answer.Confirmed)
            {
                return;
            }
        }

        CancelCorrection();
        SelectedRow = null;
        loadCts?.Cancel();
        loadCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using IDisposable busy = BeginBusy();
        try
        {
            Filter.Page = Page;
            var result = await grades.ListAsync(Filter, loadCts.Token).ConfigureAwait(true);

            Dictionary<string, string> studentNames = new(StringComparer.OrdinalIgnoreCase);
            if (students is not null && !string.IsNullOrWhiteSpace(Filter.SchoolYear) && !string.IsNullOrWhiteSpace(Filter.CycleCode))
            {
                var studentList = await students.ListByYearAsync(Filter.SchoolYear, Filter.CycleCode, loadCts.Token).ConfigureAwait(true);
                foreach (var s in studentList)
                {
                    studentNames[s.Code] = s.FullName;
                }
            }

            Rows.Clear();
            foreach (var row in result.Rows)
            {
                studentNames.TryGetValue(row.StudentCode, out string? studentName);
                var vm = new GradeRowViewModel(() => MarkDirty())
                {
                    Id = row.Id,
                    StudentCode = row.StudentCode,
                    StudentName = studentName ?? string.Empty,
                    Subject = row.Subject,
                    Semester = row.Semester,
                    Grade = row.Grade,
                };
                vm.MarkClean();
                Rows.Add(vm);
            }
            ClearDirty();

            Total = result.Total;
            if (guard is not null)
            {
                var decision = guard.Evaluate(Pencil2.Application.Auth.AcademicWriteIntent.ForGrade(
                    Filter.SchoolYear,
                    section: Filter.ClassName,
                    subjectCode: Filter.Subject,
                    termCode: Filter.Semester));
                IsReadOnly = decision.IsRefused;
                ReadOnlyReason = decision.Reason;
                if (IsReadOnly)
                {
                    StatusMessage = ReadOnlyReason;
                }
                else
                {
                    StatusMessage = Total == 0 ? "لا توجد نتائج" : $"{Total} نتيجة";
                }
            }
            else
            {
                StatusMessage = Total == 0 ? "لا توجد نتائج" : $"{Total} نتيجة";
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            OnPropertyChanged(nameof(IsEmpty));
        }
    }

    public async Task SaveAsync(CancellationToken ct = default)
    {
        if (IsReadOnly)
        {
            StatusMessage = ReadOnlyReason ?? "الموسم الدراسي مغلق ولا يقبل التعديل.";
            return;
        }

        if (Rows.Count == 0)
        {
            StatusMessage = "لا توجد درجات للحفظ";
            return;
        }

        var dirtyRows = Rows.Where(r => r.IsDirty).ToList();
        if (dirtyRows.Count == 0)
        {
            StatusMessage = "لا توجد تغييرات للحفظ";
            return;
        }

        if (dirtyRows.Any(r => r.HasParseError))
        {
            StatusMessage = "النقطة المدخلة غير صالحة؛ يرجى تصحيح الخطأ قبل الحفظ";
            return;
        }

        // M14: validate all dirty rows before writing. One invalid row must not
        // leave the rows before it persisted.
        var records = new List<GradeRecord>(dirtyRows.Count);
        foreach (var row in dirtyRows)
        {
            var record = new GradeRecord
            {
                Id = row.Id,
                SchoolYear = Filter.SchoolYear,
                CycleCode = Filter.CycleCode,
                StudentCode = row.StudentCode,
                Subject = row.Subject,
                Semester = row.Semester,
                Grade = row.Grade,
            };
            string? code = GradeEntryValidation.Validate(record);
            if (code is not null)
            {
                StatusMessage = StageRuleErrorCodes.GetMessage(code);
                return;
            }

            records.Add(record);
        }

        using IDisposable busy = BeginBusy();
        try
        {
            // One atomic batch, attributed to the signed-in user by GradeService.
            await grades.SaveManyAsync(records, ct).ConfigureAwait(true);
            foreach (var row in dirtyRows)
            {
                row.MarkClean();
            }
            ClearDirty();
            StatusMessage = $"{records.Count} نتيجة محفوظة";
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            StatusMessage = DescribeError(ex).Message;
        }
    }

    public override void Dispose()
    {
        correctionDisposed = true;
        CancelCorrection();
        CancelTeacherCorrection();
        if (schoolYears is not null)
        {
            schoolYears.ActiveYearChanged -= InvalidateCorrectionForYear;
        }
        if (correctionSession is AppSession appSession)
        {
            appSession.ContextChanged -= InvalidateCorrectionContext;
        }
        loadCts?.Cancel();
        base.Dispose();
    }
}

public sealed class StudentResultRow
{
    public string StudentCode { get; set; } = string.Empty;
    public string StudentName { get; set; } = string.Empty;
    public string Term1Text { get; set; } = GradeValues.AveragePlaceholder;
    public string Term2Text { get; set; } = GradeValues.AveragePlaceholder;
    public string GeneralText { get; set; } = GradeValues.AveragePlaceholder;
    public string? Mention { get; set; }
    public string? Comment { get; set; }
    public string? PassingText { get; set; }
    public ResultMetadata? Metadata { get; set; }
    public bool IsIncomplete { get; set; }
}

public sealed class GradesResultsViewModel : PageViewModel, IPageActivation
{
    private readonly IGradeStore gradeStore;
    private readonly IStageRuleSetStore ruleStore;
    private readonly ISchoolYearProvider? schoolYears;
    private readonly ICycleProvider? cycles;
    private readonly TimeProvider clock;
    private readonly IStudentRepository? students;
    private string? statusMessage;
    private bool officialExportBlocked = true;
    private DateOnly? referenceDate;
    private string? referenceDateText;
    private CalculationReferenceDateSelection? referenceDateSelection;
    private string? referenceDateLabel;

    public GradesResultsViewModel(
        IGradeStore gradeStore,
        IStageRuleSetStore ruleStore,
        ICommandErrorSink errors,
        ISchoolYearProvider? schoolYears = null,
        ICycleProvider? cycles = null,
        TimeProvider? clock = null,
        IStudentRepository? students = null)
        : base(errors)
    {
        this.gradeStore = gradeStore;
        this.ruleStore = ruleStore;
        this.schoolYears = schoolYears;
        this.cycles = cycles;
        this.clock = clock ?? TimeProvider.System;
        this.students = students;
        Results = new ObservableCollection<StudentResultRow>();
        ComputeCommand = GuardedCommand(ct => ComputeAsync(ct));
    }

    public async Task ActivateAsync(CancellationToken ct = default)
    {
        if (schoolYears != null)
        {
            SchoolYear = await schoolYears.GetActiveAsync(ct).ConfigureAwait(true) ?? string.Empty;
        }

        if (cycles != null)
        {
            CycleCode = await cycles.GetActiveAsync(ct).ConfigureAwait(true) ?? string.Empty;
        }

        OnPropertyChanged(nameof(SchoolYear));
        OnPropertyChanged(nameof(CycleCode));
        await ComputeAsync(ct).ConfigureAwait(true);
    }

    public ObservableCollection<StudentResultRow> Results { get; }

    public bool IsEmpty => Results.Count == 0;

    public string SchoolYear { get; set; } = string.Empty;

    public string CycleCode { get; set; } = string.Empty;

    public string? ClassName { get; set; }

    public DateOnly? ReferenceDate
    {
        get => referenceDate;
        set
        {
            if (SetProperty(ref referenceDate, value))
            {
                referenceDateText = value?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
                OnPropertyChanged(nameof(ReferenceDateText));
            }
        }
    }

    public string? ReferenceDateText
    {
        get => referenceDateText;
        set
        {
            if (SetProperty(ref referenceDateText, value))
            {
                DateOnly? parsed = CalculationReferenceDate.TryParseDate(value);
                if (parsed != referenceDate)
                {
                    referenceDate = parsed;
                    OnPropertyChanged(nameof(ReferenceDate));
                }
            }
        }
    }

    public CalculationReferenceDateSelection? ReferenceDateSelection
    {
        get => referenceDateSelection;
        private set => SetProperty(ref referenceDateSelection, value);
    }

    public string? ReferenceDateLabel
    {
        get => referenceDateLabel;
        private set => SetProperty(ref referenceDateLabel, value);
    }

    /// <summary>True when ANY row is incomplete or mentions are unavailable: blocks official export.</summary>
    public bool OfficialExportBlocked
    {
        get => officialExportBlocked;
        private set
        {
            if (SetProperty(ref officialExportBlocked, value))
            {
                OnPropertyChanged(nameof(ExportStatusLabel));
            }
        }
    }

    public string ExportStatusLabel => OfficialExportBlocked ? "التصدير الرسمي: محظور" : "التصدير الرسمي: متاح";

    public string? StatusMessage
    {
        get => statusMessage;
        private set => SetProperty(ref statusMessage, value);
    }

    public ICommand ComputeCommand { get; }

    public async Task ComputeAsync(CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        try
        {
            if (!string.IsNullOrWhiteSpace(ReferenceDateText)
                && CalculationReferenceDate.TryParseDate(ReferenceDateText) is null)
            {
                Results.Clear();
                ReferenceDateSelection = null;
                ReferenceDateLabel = "تاريخ غير صالح";
                OfficialExportBlocked = true;
                StatusMessage = "أدخل تاريخاً صالحاً للحساب، أو اترك الحقل فارغاً لاستخدام التاريخ الافتراضي المبيّن.";
                return;
            }

            CalculationReferenceDateSelection? selection =
                CalculationReferenceDate.Resolve(SchoolYear, ReferenceDate, clock);
            ReferenceDateSelection = selection;
            ReferenceDateLabel = selection?.DisplayText ?? "تاريخ المرجعية غير محدد";
            OnPropertyChanged(nameof(ReferenceDateLabel));
            OnPropertyChanged(nameof(ReferenceDateSelection));

            DateOnly? date = selection?.Date;
            var rules = date is { } d
                ? await ruleStore.GetForCalculationAsync(SchoolYear, CycleCode, d, ct).ConfigureAwait(true)
                : null;
            var context = new GradingContextInput
            {
                SchoolYear = SchoolYear,
                CycleCode = CycleCode,
                Section = ClassName,
                RuleSet = rules,
            };
            string? branch = BranchDetection.DetectBranch(ClassName);
            var page = await gradeStore.ListAsync(new GradeFilter
            {
                SchoolYear = SchoolYear,
                CycleCode = CycleCode,
                ClassName = ClassName,
                Page = 1,
                PageSize = int.MaxValue,
            }, ct).ConfigureAwait(true);

            Dictionary<string, string> studentNames = new(StringComparer.OrdinalIgnoreCase);
            if (students is not null && !string.IsNullOrWhiteSpace(SchoolYear) && !string.IsNullOrWhiteSpace(CycleCode))
            {
                try
                {
                    var studentList = await students.ListByYearAsync(SchoolYear, CycleCode, ct).ConfigureAwait(true);
                    foreach (var s in studentList)
                    {
                        studentNames[s.Code] = s.FullName;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                }
            }

            Results.Clear();
            CalculationPolicy? policy = rules?.CalculationPolicy;
            bool blocked = rules is not { HasActiveSet: true } || policy is null;
            if (selection?.IsHistoricalDefault == true)
            {
                blocked = true;
            }

            foreach (var group in page.Rows.GroupBy(r => r.StudentCode))
            {
                var averages = StudentAverages.ComputeStudentAverages(group, branch, context);
                if (policy is null)
                {
                    averages = averages with
                    {
                        Incomplete = true,
                        Metadata = averages.Metadata with
                        {
                            Status = "incomplete", OfficialExportBlocked = true, Code = StageRuleErrorCodes.RulesUnavailable,
                        },
                    };
                }
                var mention = averages.General is { } g
                    ? policy?.Mention(g)
                    : null;
                var comment = averages.General is { } g2
                    ? policy?.Comment(g2)
                    : null;
                blocked |= averages.Metadata.OfficialExportBlocked || averages.Incomplete
                    || (averages.General is not null && (mention?.Ok != true || comment?.Ok != true));

                studentNames.TryGetValue(group.Key, out string? studentName);
                Results.Add(new StudentResultRow
                {
                    StudentCode = group.Key,
                    StudentName = studentName ?? string.Empty,
                    Term1Text = GradeValues.FormatAverage(averages.Term1).Text,
                    Term2Text = GradeValues.FormatAverage(averages.Term2).Text,
                    GeneralText = GradeValues.FormatAverage(averages.General).Text,
                    Mention = mention?.Ok == true ? mention.Label : null,
                    Comment = comment?.Ok == true ? comment.Label : null,
                    PassingText = averages.General is { } average && policy is not null
                        ? policy.IsPassing(average) ? "ناجح" : "غير ناجح"
                        : null,
                    Metadata = averages.Metadata,
                    IsIncomplete = averages.Incomplete,
                });
            }

            OfficialExportBlocked = blocked || !ExportGates.IsOfficialExportAllowed(false, blocked);
            if (OfficialExportBlocked)
            {
                if (selection?.IsHistoricalDefault == true && rules is { HasActiveSet: true } && policy is not null && Results.All(r => !r.IsIncomplete))
                {
                    StatusMessage = $"{Results.Count} نتيجة جاهزة (معاينة تاريخية — التصدير الرسمي محظور: يتطلب تاريخ حساب صريح)";
                }
                else
                {
                    StatusMessage = "التصدير الرسمي محظور: نتائج ناقصة أو قواعد غير متوفرة";
                }
            }
            else
            {
                StatusMessage = $"{Results.Count} نتيجة جاهزة";
            }
        }
        finally
        {
            OnPropertyChanged(nameof(IsEmpty));
        }
    }
}
