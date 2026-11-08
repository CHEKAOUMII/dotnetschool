using System.Collections.ObjectModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pencil2.Application.Auth;
using Pencil2.Application.Issuance;
using Pencil2.Domain.Issuance;

namespace Pencil2.App.StudentProfile;

public sealed partial class StudentProfileIssuanceHistoryViewModel : ObservableObject
{
    private readonly ICalculationIssuanceStore _issuanceStore;
    private readonly string _studentCode;
    private readonly string? _documentSchoolYear;
    private readonly string? _cycleCode;
    private readonly IActorProvider? _actor;

    [ObservableProperty]
    private string _studentName;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string? _statusMessage;

    [ObservableProperty]
    private string? _snapshotErrorMessage;

    [ObservableProperty]
    private CalculationIssuanceRecord? _selectedRecord;

    [ObservableProperty]
    private AcademicGradingSnapshot? _selectedSnapshot;

    [ObservableProperty]
    private IReadOnlyList<KeyValuePair<string, double>> _storedSubjectAverages = [];

    public ObservableCollection<CalculationIssuanceRecord> Records { get; } = [];

    public IAsyncRelayCommand LoadCommand { get; }
    public ICommand CloseCommand { get; }

    public event Action? CloseRequested;

    public StudentProfileIssuanceHistoryViewModel(
        ICalculationIssuanceStore issuanceStore,
        string studentCode,
        string? documentSchoolYear = null,
        string? studentName = null,
        string? cycleCode = null,
        IActorProvider? actor = null)
    {
        ArgumentNullException.ThrowIfNull(issuanceStore);
        ArgumentException.ThrowIfNullOrWhiteSpace(studentCode);

        _issuanceStore = issuanceStore;
        _studentCode = studentCode;
        _documentSchoolYear = documentSchoolYear;
        _studentName = studentName ?? studentCode;
        _cycleCode = cycleCode;
        _actor = actor;

        LoadCommand = new AsyncRelayCommand(LoadAsync);
        CloseCommand = new RelayCommand(() => CloseRequested?.Invoke());
    }

    public async Task LoadAsync(CancellationToken ct = default)
    {
        IsBusy = true;
        StatusMessage = null;
        SnapshotErrorMessage = null;
        try
        {
            if (_actor is not null)
            {
                if (!AccessPolicy.IsAllowed(_actor.Current, Capability.PageView("student-profile-prototype")))
                {
                    StatusMessage = "غير مصرح للمستخدم بالاطلاع على سجلات الإصدار.";
                    Records.Clear();
                    SelectedRecord = null;
                    return;
                }

                if (!string.IsNullOrWhiteSpace(_cycleCode)
                    && !string.IsNullOrWhiteSpace(_actor.Current.CycleCode)
                    && !string.Equals(_actor.Current.CycleCode, _cycleCode, StringComparison.Ordinal))
                {
                    StatusMessage = "سياق السلك التعليمي الحالي للمستخدم لا يطابق سياق السجل المطلوب.";
                    Records.Clear();
                    SelectedRecord = null;
                    return;
                }
            }

            string? effectiveCycle = _cycleCode ?? _actor?.Current.CycleCode;
            var items = await _issuanceStore.ListByStudentAsync(_studentCode, effectiveCycle, _documentSchoolYear, ct).ConfigureAwait(true);
            Records.Clear();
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
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            StatusMessage = $"تعذر تحميل سجلات الإصدار: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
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
        catch
        {
            SelectedSnapshot = null;
            StoredSubjectAverages = [];
            SnapshotErrorMessage = "حمولة الأثر الحسابي غير صالحة.";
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
