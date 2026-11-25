using System.Collections.ObjectModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.Application.Auth;
using Pencil2.Application.Issuance;
using Pencil2.Domain.Issuance;
using Serilog;

namespace Pencil2.App.StudentProfile;

public sealed partial class StudentProfileIssuanceHistoryViewModel : PageViewModel
{
    private readonly ICalculationIssuanceStore _issuanceStore;
    private readonly string _studentCode;
    private readonly string? _documentSchoolYear;
    private readonly string? _cycleCode;
    private readonly IActorProvider? _actor;

    [ObservableProperty]
    private string _studentName;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatusMessage))]
    private string? _statusMessage;

    public bool HasStatusMessage
    {
        get => !string.IsNullOrWhiteSpace(StatusMessage);
        set
        {
            if (!value)
            {
                StatusMessage = null;
            }
        }
    }

    [ObservableProperty]
    private string? _snapshotErrorMessage;

    [ObservableProperty]
    private CalculationIssuanceRecord? _selectedRecord;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSnapshotVerified))]
    private AcademicGradingSnapshot? _selectedSnapshot;

    [ObservableProperty]
    private IReadOnlyList<KeyValuePair<string, double>> _storedSubjectAverages = [];

    public ObservableCollection<CalculationIssuanceRecord> Records { get; } = [];

    /// <summary>True only when a loaded record's snapshot hash and headers were verified.</summary>
    public bool IsSnapshotVerified => SelectedSnapshot is not null;

    public IAsyncRelayCommand LoadCommand { get; }
    public ICommand CloseCommand { get; }

    public event Action? CloseRequested;

    public StudentProfileIssuanceHistoryViewModel(
        ICalculationIssuanceStore issuanceStore,
        ICommandErrorSink errorSink,
        string studentCode,
        string? documentSchoolYear = null,
        string? studentName = null,
        string? cycleCode = null,
        IActorProvider? actor = null)
        : base(errorSink)
    {
        ArgumentNullException.ThrowIfNull(issuanceStore);
        ArgumentException.ThrowIfNullOrWhiteSpace(studentCode);

        _issuanceStore = issuanceStore;
        _studentCode = studentCode;
        _documentSchoolYear = documentSchoolYear;
        _studentName = studentName ?? studentCode;
        _cycleCode = cycleCode;
        _actor = actor;

        LoadCommand = GuardedCommand(LoadAsync);
        CloseCommand = GuardedSyncCommand(() => CloseRequested?.Invoke());
    }

    public async Task LoadAsync(CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        StatusMessage = null;
        SnapshotErrorMessage = null;
        Records.Clear();
        SelectedRecord = null;
        try
        {
            ActorContext? capturedActor = CaptureAuthorizedActor();
            if (capturedActor is null)
            {
                return;
            }

            IReadOnlyList<CalculationIssuanceRecord> items = await _issuanceStore.AuthorizedListByStudentAsync(
                _studentCode, capturedActor, _documentSchoolYear, ct).ConfigureAwait(true);
            if (!IsSameAuthorizedActor(capturedActor))
            {
                StatusMessage = "تغير سياق المستخدم أثناء تحميل السجلات؛ أعد فتح سجل الإصدارات.";
                return;
            }

            foreach (var item in items)
            {
                Records.Add(item);
            }

            if (Records.Count > 0)
            {
                SelectedRecord = Records[0];
            }
            else
            {
                StatusMessage = "لا توجد سجلات طباعة أو إصدار محفوظة لهذا التلميذ.";
            }
        }
        catch (Exception ex)
        {
            UserError err = DescribeError(ex);
            if (err.Kind == ErrorKind.Cancelled)
            {
                return;
            }

            Records.Clear();
            SelectedRecord = null;
            StatusMessage = $"تعذر تحميل سجلات الإصدار: {err.Message}";
        }
    }

    private ActorContext? CaptureAuthorizedActor()
    {
        if (_actor is null)
        {
            StatusMessage = "يلزم تسجيل الدخول لعرض سجلات الإصدار.";
            return null;
        }

        ActorContext current = _actor.Current;
        if (!AccessPolicy.IsAllowed(current, Capability.PageView("student-profile-prototype")))
        {
            StatusMessage = "غير مصرح للمستخدم بالاطلاع على سجلات الإصدار.";
            return null;
        }
        if (!string.IsNullOrWhiteSpace(_cycleCode)
            && !string.Equals(current.CycleCode, _cycleCode, StringComparison.Ordinal))
        {
            StatusMessage = "سياق السلك التعليمي الحالي للمستخدم لا يطابق سياق السجل المطلوب.";
            return null;
        }
        return current;
    }

    private bool IsSameAuthorizedActor(ActorContext captured)
    {
        if (_actor is null)
        {
            return false;
        }

        ActorContext current = _actor.Current;
        return current.UserId == captured.UserId
            && string.Equals(current.CycleCode, captured.CycleCode, StringComparison.Ordinal)
            && current.Roles.SetEquals(captured.Roles)
            && AccessPolicy.IsAllowed(current, Capability.PageView("student-profile-prototype"));
    }

    partial void OnSelectedRecordChanged(CalculationIssuanceRecord? value)
    {
        SnapshotErrorMessage = null;
        if (value is null)
        {
            SelectedSnapshot = null;
            StoredSubjectAverages = [];
            return;
        }

        if (value.IsBlank)
        {
            SelectedSnapshot = null;
            StoredSubjectAverages = [];
            return;
        }

        if (string.IsNullOrWhiteSpace(value.GradingSnapshotJson))
        {
            SelectedSnapshot = null;
            StoredSubjectAverages = [];
            SnapshotErrorMessage = "لا توجد حمولة حسابية معتمدة لهذا السجل.";
            return;
        }

        // Verify SHA-256 hash before deserialization/display
        byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(value.GradingSnapshotJson));
        string computedHash = Convert.ToHexStringLower(bytes);
        if (!string.Equals(computedHash, value.GradingSnapshotHash, StringComparison.OrdinalIgnoreCase))
        {
            SelectedSnapshot = null;
            StoredSubjectAverages = [];
            SnapshotErrorMessage = "بصمة الأثر الحسابي غير مطابقة أو تالفة؛ تم حجب تفاصيل الحساب لعدم التحقق.";
            return;
        }

        try
        {
            AcademicGradingSnapshot? snap = AcademicGradingSnapshot.Deserialize(value.GradingSnapshotJson);
            if (snap is null)
            {
                SelectedSnapshot = null;
                StoredSubjectAverages = [];
                SnapshotErrorMessage = "تعذر فك ترميز بيانات الأثر الحسابي.";
                return;
            }

            // Verify header consistency between snapshot and record (all frozen headers)
            string? mismatch = snap.ValidateHeaderConsistency(
                value.DocumentSchoolYear,
                value.DataSchoolYear,
                value.CycleCode,
                value.StudentCode,
                value.StudentName,
                value.StudentId,
                value.RuleSetId,
                value.RuleRevision,
                value.Algorithm,
                value.ReferenceDate,
                value.ReferenceDateSource,
                value.ReferenceDateLabel,
                value.GeneralAverage,
                value.Term1Average,
                value.Term2Average,
                value.PassingText,
                value.Mention,
                value.IsLegacy,
                value.IsBlank,
                value.IsProvisional);
            if (mismatch is not null)
            {
                SelectedSnapshot = null;
                StoredSubjectAverages = [];
                SnapshotErrorMessage = "بيانات الأثر الحسابي لا تطابق بيانات سجل الإصدار.";
                return;
            }

            SelectedSnapshot = snap;
            StoredSubjectAverages = snap.SubjectAverages.ToList();
        }
        catch (Exception ex)
        {
            Log.Warning(
                ex,
                "Snapshot consistency check failed for issuance record {IssuanceKey}",
                value.IssuanceKey);
            UserError err = DescribeError(ex);
            SelectedSnapshot = null;
            StoredSubjectAverages = [];
            SnapshotErrorMessage = "فشل التحقق من تطابق النسخة المحفوظة." + err.ReferenceSuffix;
        }
    }

    public static string FormatStatusLabel(string? status) => status?.ToLowerInvariant() switch
    {
        CalculationIssuanceStatus.Submitted => "تم الإرسال للطابعة",
        CalculationIssuanceStatus.Cancelled => "ملغى",
        CalculationIssuanceStatus.Failed => "فشل الإرسال",
        CalculationIssuanceStatus.Prepared => "قيد التجهيز",
        _ => status ?? "غير محدد",
    };
}
