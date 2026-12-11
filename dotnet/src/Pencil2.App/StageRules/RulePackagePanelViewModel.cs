using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;
using Pencil2.Application.Auth;
using Pencil2.Application.StageRules;
using Pencil2.Application.StageRules.Packages;
using Pencil2.Domain.Calendar;

namespace Pencil2.App.StageRules;

public sealed record PackageRevisionOption(int Id, int Revision, bool IsActive)
{
    public string Label => IsActive ? $"الإصدار {Revision} — الحالي" : $"الإصدار {Revision}";
}

public sealed record PackageDiffRow(string Section, string Key, string OldValue, string NewValue);

public sealed class RulePackagePanelViewModel : PageViewModel
{
    private readonly IRulePackageService service;
    private readonly IRulePackageFiles files;
    private readonly IMessageService messages;
    private readonly CorrectionExecution corrections;
    private readonly AppSession session;
    private readonly IRuleEditAuthorizer authorizer;
    private readonly TimeProvider clock;
    private readonly IAsyncRelayCommand openCommand;
    private readonly IAsyncRelayCommand exportCommand;
    private readonly IAsyncRelayCommand restoreCommand;
    private readonly IAsyncRelayCommand publishCommand;
    private readonly IRelayCommand cancelCommand;
    private string year = string.Empty;
    private string cycle = string.Empty;
    private string status = string.Empty;
    private string summary = string.Empty;
    private Guid? token;
    private RulePackageCorrectionRequest? correctionTemplate;
    private long generation;
    private bool disposed;
    private PackageRevisionOption? selectedRevision;

    public RulePackagePanelViewModel(IRulePackageService service, IRulePackageFiles files,
        IMessageService messages, CorrectionExecution corrections, AppSession session, IRuleEditAuthorizer authorizer,
        ICommandErrorSink errors, TimeProvider clock) : base(errors)
    {
        this.service = service;
        this.files = files;
        this.messages = messages;
        this.corrections = corrections;
        this.session = session;
        this.authorizer = authorizer;
        this.clock = clock;
        openCommand = GuardedCommand(OpenAsync, () => CanStage && !IsBusy);
        exportCommand = GuardedCommand(ExportAsync, () => HasSelection && !IsBusy);
        restoreCommand = GuardedCommand(RestoreAsync, () => CanStage && HasSelection && !IsBusy);
        publishCommand = GuardedCommand(PublishAsync, () => CanStage && HasReview && !IsBusy);
        cancelCommand = GuardedSyncCommand(CancelReview, () => HasReview && !IsBusy);
        session.ContextChanged += OnContextChanged;
    }

    public ObservableCollection<PackageRevisionOption> Revisions { get; } = [];
    public ObservableCollection<PackageDiffRow> Changes { get; } = [];
    public ObservableCollection<string> Diagnostics { get; } = [];
    public ICommand OpenCommand => openCommand;
    public ICommand ExportCommand => exportCommand;
    public ICommand RestoreCommand => restoreCommand;
    public ICommand PublishCommand => publishCommand;
    public ICommand CancelCommand => cancelCommand;
    public bool HasReview => token.HasValue;
    public bool HasSelection => !disposed && SelectedRevision is not null;
    public bool IsHistoricalYear => year.Length > 0
        && string.CompareOrdinal(year, SchoolYearCalendar.FromTimeProvider(clock)) < 0;
    public bool CanStage
    {
        get
        {
            if (disposed || year.Length == 0 || cycle.Length == 0)
            {
                return false;
            }

            string currentYear = SchoolYearCalendar.FromTimeProvider(clock);
            if (string.Equals(year, currentYear, StringComparison.Ordinal))
            {
                return authorizer.CanEditRules;
            }

            if (string.CompareOrdinal(year, currentYear) < 0)
            {
                return authorizer.CanEditRules && HasYearReopen;
            }

            return false;
        }
    }

    public string Limitation
    {
        get
        {
            if (!CanStage)
            {
                return "الاستيراد والنشر متاحان للمخولين وفي السنة الدراسية الحالية فقط؛ يمكن تصفح الإصدارات وتصديرها.";
            }

            if (IsHistoricalYear)
            {
                return "تصحيح سنة سابقة: النشر ينشئ إصدارًا جديدًا؛ إعادة الحساب اللاحقة تستخدم هذا الإصدار الجديد، وتبقى النسخ السابقة وأدلة الإصدار المحفوظة دون تغيير.";
            }

            return string.Empty;
        }
    }
    public string Status { get => status; private set => SetProperty(ref status, value); }
    public string Summary { get => summary; private set => SetProperty(ref summary, value); }

    public PackageRevisionOption? SelectedRevision
    {
        get => selectedRevision;
        set
        {
            if (SetProperty(ref selectedRevision, value))
            {
                CancelReview();
                OnPropertyChanged(nameof(HasSelection));
            }
        }
    }

    public Func<CancellationToken, Task>? AfterPublicationAsync { get; set; }

    public async Task SetContextAsync(string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        CancelReview();
        year = schoolYear;
        cycle = cycleCode;
        Revisions.Clear();
        SelectedRevision = null;
        NotifyContext();
        if (year.Length == 0 || cycle.Length == 0)
        {
            return;
        }

        long request = generation;
        try
        {
            IReadOnlyList<RulePackageRevision> revisions = await Task.Run(
                () => service.ListRevisionsAsync(schoolYear, cycleCode, ct), ct).ConfigureAwait(true);
            if (request != generation || disposed)
            {
                return;
            }

            foreach (RulePackageRevision revision in revisions)
            {
                Revisions.Add(new PackageRevisionOption(revision.RuleSetId, revision.Revision, revision.IsActive));
            }

            SelectedRevision = Revisions.FirstOrDefault();
            Status = Revisions.Count == 0 ? "لا توجد إصدارات قواعد لهذه السنة." : string.Empty;
        }
        catch (AuthorizationException)
        {
            if (request != generation || disposed) { return; }
            Status = "غير مصرح باستعراض إصدارات هذا السلك.";
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (request != generation || disposed) { return; }
            ReportError(ex);
        }
    }

    public async Task OpenAsync(CancellationToken ct = default)
    {
        CancelReview();
        if (!CanStage) { return; }
        long request = generation;
        string? json;
        try
        {
            json = await files.OpenAsync(ct);
        }
        catch (RulePackageFileTooLargeException)
        {
            Status = "الملف أكبر من الحجم المسموح لحزمة القواعد.";
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = "تعذر قراءة ملف حزمة القواعد.";
            ReportError(ex);
            return;
        }

        if (json is not null && request == generation && !disposed)
        {
            await ReviewAsync(json, ct);
        }
    }

    public async Task ExportAsync(CancellationToken ct = default)
    {
        CancelReview();
        if (disposed || SelectedRevision is not { } revision) { return; }
        long request = generation;
        RulePackageExport export = await service.ExportAsync(year, cycle, revision.Id, ct);
        if (request != generation || disposed) { return; }
        if (!ShowExportErrors(export)) { return; }
        using var saveCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        void CancelSave() => saveCancellation.Cancel();
        session.ContextChanged += CancelSave;
        bool saved;
        try
        {
            saved = await files.SaveAsync(export.CanonicalJson!, saveCancellation.Token);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = "تعذر حفظ ملف الحزمة المصدرة.";
            ReportError(ex);
            return;
        }
        finally
        {
            session.ContextChanged -= CancelSave;
        }

        if (request == generation && !disposed)
        {
            Status = saved ? "تم تصدير الإصدار المحدد." : "أُلغي التصدير.";
        }
    }

    public async Task RestoreAsync(CancellationToken ct = default)
    {
        CancelReview();
        if (!CanStage || SelectedRevision is not { } revision) { return; }
        long request = generation;
        RulePackageExport export = await service.ExportAsync(year, cycle, revision.Id, ct);
        if (request != generation || disposed || !ShowExportErrors(export)) { return; }
        await ReviewAsync(export.CanonicalJson!, ct);
    }

    private async Task ReviewAsync(string json, CancellationToken ct)
    {
        long request = generation;
        RulePackageReview review;
        try
        {
            review = await service.PreviewAsync(year, cycle, json, ct);
        }
        catch (OperationCanceledException)
        {
            CancelReview();
            throw;
        }
        catch (Exception ex)
        {
            CancelReview();
            Status = "تعذرت مراجعة الحزمة.";
            ReportError(ex);
            return;
        }

        if (request != generation || disposed || !CanStage)
        {
            if (review.Token is { } stale) { service.Cancel(stale); }
            return;
        }

        ShowDiagnostics(review.Diagnostics);
        if (review.Token is not { } accepted || review.Preview is null || review.CanonicalJson is null)
        {
            if (review.Token is { } invalid) { service.Cancel(invalid); }
            Status = "تعذرت مراجعة الحزمة. صحح المشكلات المعروضة.";
            return;
        }

        token = accepted;
        correctionTemplate = review.CorrectionRequest;
        try
        {
            Summary = DescribePackage(review.CanonicalJson, review.LegacyPolicyUnavailable);
            foreach (RulePackageChange change in review.Preview.Changes)
            {
                Changes.Add(new PackageDiffRow(SectionLabel(change.Section),
                    FormatKey(change.Section, change.Key),
                    change.OldValue ?? "—", change.NewValue ?? "—"));
            }

            Status = $"المراجعة جاهزة: {Changes.Count} تغيير. لن يُنشر شيء دون تأكيد.";
            OnPropertyChanged(nameof(HasReview));
        }
        catch
        {
            CancelReview();
            throw;
        }
    }

    public async Task PublishAsync(CancellationToken ct = default)
    {
        if (!CanStage || token is not { } reviewed)
        {
            return;
        }

        if (IsHistoricalYear)
        {
            await PublishHistoricalAsync(reviewed, ct).ConfigureAwait(true);
            return;
        }

        long request = generation;
        try
        {
            ConfirmResult confirmation = await messages.ConfirmAsync(new ConfirmRequest(
                "نشر حزمة القواعد", $"نشر إصدار جديد للسنة {year} والسلك {cycle}؟",
                ConfirmType.Warning,
                Detail: "سيُستبدل محتوى السلك بالكامل، بما فيه المعاملات وأعداد الفروض والنسب الفارغة (القوائم الفارغة تحذف القواعد السابقة ولا تدمجها). تبقى الإصدارات السابقة محفوظة في السجل التاريخي.",
                ConfirmText: "نشر إصدار جديد", RequireInput: true, InputPlaceholder: "سبب النشر"), ct);
            if (!confirmation.Confirmed || string.IsNullOrWhiteSpace(confirmation.Input)
                || request != generation || token != reviewed || !CanStage)
            {
                Status = "أُلغي النشر أو لم يُقدّم سبب صالح.";
                return;
            }

            await service.PublishAsync(reviewed, confirmation.Input.Trim(), ct);
            if (request != generation || disposed) { return; }
            await SetContextAsync(year, cycle, ct);
            Status = "نُشرت الحزمة في إصدار جديد؛ الإصدارات السابقة محفوظة.";
            if (AfterPublicationAsync is not null) { await AfterPublicationAsync(ct); }
        }
        catch (InvalidOperationException ex)
        {
            Status = "تعذر نشر الحزمة؛ ربما تغير الإصدار أو انتهت صلاحية المراجعة.";
            ReportError(ex);
        }
        catch (AuthorizationException ex)
        {
            Status = "غير مصرح بنشر حزمة القواعد في هذه الوجهة.";
            ReportError(ex);
        }
        finally
        {
            CancelReview();
        }
    }

    private async Task PublishHistoricalAsync(Guid reviewed, CancellationToken ct)
    {
        RulePackageCorrectionRequest template = correctionTemplate
            ?? throw new InvalidOperationException("Historical package review is missing its correction descriptor.");
        long request = generation;
        try
        {
            using PendingCorrection pending = corrections.Prepare(RulePackageCorrection.For(template));
            ConfirmResult confirmation = await messages.ConfirmAsync(new ConfirmRequest(
                "نشر حزمة قواعد سنة سابقة",
                $"نشر إصدار تصحيحي جديد للسنة {year} والسلك {cycle}؟",
                ConfirmType.Warning,
                Detail: "سيُستبدل محتوى السلك بالكامل في الإصدار الجديد، بما فيه الفئات الفارغة. إعادة الحساب اللاحقة تستخدم هذا الإصدار الجديد، وتبقى النسخ السابقة وأدلة الإصدار المحفوظة دون تغيير. الاستعادة تنشئ إصدارًا جديدًا ولا تعدل الإصدار المحدد.",
                ConfirmText: "نشر إصدار تصحيحي جديد", RequireInput: true,
                InputPlaceholder: "سبب التصحيح مطلوب"), ct);
            if (!confirmation.Confirmed || string.IsNullOrWhiteSpace(confirmation.Input)
                || request != generation || token != reviewed || !CanStage || !IsHistoricalYear)
            {
                Status = "أُلغي النشر أو لم يُقدّم سبب صالح.";
                return;
            }

            using ConfirmedCorrection confirmed = pending.Confirm(confirmation.Input);
            RulePackageCorrectionRequest finalRequest = template with { Reason = confirmation.Input.Trim() };
            await confirmed.ExecuteAsync(inner => service.PublishHistoricalAsync(reviewed, finalRequest, inner), ct);
            if (request != generation || disposed) { return; }
            await SetContextAsync(year, cycle, ct);
            Status = "نُشرت حزمة السنة السابقة في إصدار جديد؛ الإصدارات السابقة محفوظة.";
            if (AfterPublicationAsync is not null) { await AfterPublicationAsync(ct); }
        }
        catch (InvalidOperationException ex)
        {
            Status = "تعذر نشر حزمة السنة السابقة؛ ربما تغير الإصدار أو انتهت صلاحية المراجعة.";
            ReportError(ex);
        }
        catch (AuthorizationException ex)
        {
            Status = "غير مصرح بنشر حزمة القواعد في هذه الوجهة.";
            ReportError(ex);
        }
        finally
        {
            CancelReview();
        }
    }

    public void CancelReview()
    {
        generation++;
        if (token is { } existing) { service.Cancel(existing); }
        token = null;
        correctionTemplate = null;
        Changes.Clear();
        Diagnostics.Clear();
        Summary = string.Empty;
        OnPropertyChanged(nameof(HasReview));
    }

    private bool ShowExportErrors(RulePackageExport export)
    {
        ShowDiagnostics(export.Diagnostics);
        if (export.LegacyPolicyUnavailable)
        {
            Status = "لا تتوفر بيانات سياسة هذا الإصدار القديم؛ لا يمكن تصديره أو استعادته كحزمة.";
            return false;
        }

        if (export.CanonicalJson is null)
        {
            Status = "لا يمكن تمثيل الإصدار المحدد كحزمة صالحة بالمعطيات الحالية.";
            return false;
        }

        return true;
    }

    private void ShowDiagnostics(IReadOnlyList<RulePackageDiagnostic> diagnostics)
    {
        Diagnostics.Clear();
        foreach (RulePackageDiagnostic diagnostic in diagnostics)
        {
            Diagnostics.Add($"{DiagnosticMessage(diagnostic.Code)} ({diagnostic.Path})");
        }
    }

    private static string DiagnosticMessage(string code) => code switch
    {
        RulePackageDiagnosticCodes.InputTooLarge => "الحزمة أكبر من الحجم المسموح",
        RulePackageDiagnosticCodes.MalformedJson or RulePackageDiagnosticCodes.UnexpectedRoot => "ملف JSON غير صالح",
        RulePackageDiagnosticCodes.UnsupportedSchema or RulePackageDiagnosticCodes.UnsupportedAlgorithm => "صيغة الحزمة أو خوارزميتها غير مدعومة",
        RulePackageDiagnosticCodes.ScopeMismatch or RulePackageDiagnosticCodes.InvalidSchoolYear or RulePackageDiagnosticCodes.InvalidCycle => "السنة أو السلك لا يطابق الوجهة",
        RulePackageDiagnosticCodes.InvalidCatalogCode or RulePackageDiagnosticCodes.InvalidLevelStream => "رمز المادة أو المستوى أو المسلك غير صالح",
        RulePackageDiagnosticCodes.DuplicateRuleKey or RulePackageDiagnosticCodes.DuplicateJsonProperty => "يوجد عنصر مكرر",
        RulePackageDiagnosticCodes.WeightSumMismatch => "مجموع النسب غير صالح",
        RulePackageDiagnosticCodes.InvalidBand or RulePackageDiagnosticCodes.BandsGap or RulePackageDiagnosticCodes.BandsOverlap => "نطاقات التقديرات غير صالحة",
        "PACKAGE_ABSENCE_RISK_UNSUPPORTED" => "معايير خطر الغياب غير مدعومة في الحزمة",
        _ => "قيمة أو حقل غير صالح في الحزمة",
    };

    private static string SectionLabel(string section) => section switch
    {
        RulePackagePreviewBuilder.SectionApplicability => "فترة التطبيق",
        RulePackagePreviewBuilder.SectionSource => "المصدر",
        RulePackagePreviewBuilder.SectionGrading => "التقييم",
        RulePackagePreviewBuilder.SectionMentionBands => "التقديرات",
        RulePackagePreviewBuilder.SectionCommentBands => "الملاحظات",
        RulePackagePreviewBuilder.SectionCoefficients => "المعاملات",
        RulePackagePreviewBuilder.SectionExamCounts => "عدد الفروض",
        RulePackagePreviewBuilder.SectionWeights => "النسب",
        RulePackagePreviewBuilder.SectionAbsenceRisk => "خطر الغياب",
        _ => "السياسة",
    };

    private static string FormatKey(string section, string key) => (section, key) switch
    {
        (RulePackagePreviewBuilder.SectionApplicability, "effectiveFrom") => "تاريخ السريان (effectiveFrom)",
        (RulePackagePreviewBuilder.SectionApplicability, "effectiveTo") => "تاريخ الانتهاء (effectiveTo)",
        (RulePackagePreviewBuilder.SectionSource, "kind") => "نوع المصدر (kind)",
        (RulePackagePreviewBuilder.SectionSource, "memoRef") => "مرجع المذكرة (memoRef)",
        (RulePackagePreviewBuilder.SectionSource, "note") => "ملاحظة (note)",
        (RulePackagePreviewBuilder.SectionGrading, "passMark") => "عتبة النجاح (passMark)",
        (RulePackagePreviewBuilder.SectionGrading, "scaleMax") => "السلم الأقصى (scaleMax)",
        _ => key,
    };

    private string DescribePackage(string json, bool legacy)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        JsonElement source = root.GetProperty("source");
        JsonElement applicability = root.GetProperty("applicability");
        string notice = legacy ? " سياسة الإصدار الحالي القديم غير متوفرة." : string.Empty;
        string revision = Revisions.FirstOrDefault(candidate => candidate.IsActive)?.Label ?? "الإصدار الحالي غير متاح";
        string sourceKind = source.GetProperty("kind").GetString() == "official" ? "رسمي" : "محلي";

        List<string> emptyCategories = [];
        if (root.TryGetProperty("coefficients", out var coeffs) && coeffs.GetArrayLength() == 0)
        {
            emptyCategories.Add("المعاملات");
        }
        if (root.TryGetProperty("examCounts", out var counts) && counts.GetArrayLength() == 0)
        {
            emptyCategories.Add("أعداد الفروض");
        }
        if (root.TryGetProperty("weights", out var weights) && weights.GetArrayLength() == 0)
        {
            emptyCategories.Add("النسب");
        }

        string emptyNotice = emptyCategories.Count > 0
            ? $" تنبيه: الفئات التالية فارغة وستُحذف جميع قواعدها في هذا السلك: {string.Join("، ", emptyCategories)}."
            : string.Empty;
        string historicalNotice = IsHistoricalYear
            ? " النشر ينشئ إصدارًا جديدًا؛ إعادة الحساب اللاحقة تستخدم هذا الإصدار الجديد، وتبقى النسخ السابقة وأدلة الإصدار المحفوظة دون تغيير."
            : string.Empty;

        return $"السنة {year} — السلك {cycle} — {revision} — المصدر {sourceKind} — المذكرة {source.GetProperty("memoRef").GetString()} — من {applicability.GetProperty("effectiveFrom").GetString()} إلى {applicability.GetProperty("effectiveTo").GetString()}.{notice}{emptyNotice}{historicalNotice}";
    }

    private void OnContextChanged()
    {
        CancelReview();
        year = string.Empty;
        cycle = string.Empty;
        Revisions.Clear();
        SelectedRevision = null;
        Status = "تغيرت وجهة الجلسة؛ أعد تحميل الإصدارات.";
        NotifyContext();
    }

    private void NotifyContext()
    {
        OnPropertyChanged(nameof(CanStage));
        OnPropertyChanged(nameof(IsHistoricalYear));
        OnPropertyChanged(nameof(Limitation));
    }

    private bool HasYearReopen
    {
        get
        {
            try
            {
                return AccessPolicy.IsAllowed(session.Current, Capability.YearReopen);
            }
            catch (AuthorizationException)
            {
                return false;
            }
        }
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        openCommand?.NotifyCanExecuteChanged();
        exportCommand?.NotifyCanExecuteChanged();
        restoreCommand?.NotifyCanExecuteChanged();
        publishCommand?.NotifyCanExecuteChanged();
        cancelCommand?.NotifyCanExecuteChanged();
    }

    public override void Dispose()
    {
        if (disposed) { return; }
        disposed = true;
        session.ContextChanged -= OnContextChanged;
        CancelReview();
        base.Dispose();
    }
}
