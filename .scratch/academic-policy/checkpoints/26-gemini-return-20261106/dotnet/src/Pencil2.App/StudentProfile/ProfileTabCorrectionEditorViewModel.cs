using System.Text.Json;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.StudentProfile.Tabs;
using Pencil2.Application.Profile;

namespace Pencil2.App.StudentProfile;

public sealed class ProfileTabCorrectionEditorViewModel : ObservableObject
{
    private readonly Func<Task> _onConfirm;
    private readonly Action _onCancel;

    public ProfileTabCorrectionEditorViewModel(
        ProfileCorrectionSnapshot snapshot,
        Func<Task> onConfirm,
        Action onCancel)
    {
        Snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
        _onConfirm = onConfirm ?? throw new ArgumentNullException(nameof(onConfirm));
        _onCancel = onCancel ?? throw new ArgumentNullException(nameof(onCancel));

        ProposedTab = CreateTabViewModel(snapshot.TabKey);
        ProposedTab.Load(snapshot.DataJson ?? "{}");

        ConfirmCommand = new AsyncRelayCommand(_onConfirm);
        CancelCommand = new RelayCommand(_onCancel);
    }

    public ProfileCorrectionSnapshot Snapshot { get; }
    public int StudentId => Snapshot.StudentId;
    public string StudentCode => Snapshot.StudentCode;
    public string StudentName => Snapshot.StudentName;
    public string SchoolYear => Snapshot.SchoolYear;
    public string CycleCode => Snapshot.CycleCode;
    public string TabKey => Snapshot.TabKey;
    public string TabLabel => ProfileCorrection.GetTabLabel(Snapshot.TabKey);

    public ProfileTabViewModel ProposedTab { get; }

    public bool IsNewTab => !Snapshot.Exists;

    public string ExistingStatusText => Snapshot.Exists
        ? "تبويب محفوظ سابقاً"
        : "تبويب غير مسجل سابقاً (إنشاء مدروس لتبويب متخلف عنه)";

    public ICommand ConfirmCommand { get; }
    public ICommand CancelCommand { get; }

    public string DescribeChanges()
    {
        string proposedJson = ProposedTab.ToJson();
        ProfileTabSanitizer.Sanitize(Snapshot.TabKey, proposedJson, out string sanitizedProposed);
        ProfileTabSanitizer.Sanitize(Snapshot.TabKey, Snapshot.DataJson ?? "{}", out string sanitizedOld);

        if (!Snapshot.Exists)
        {
            return $"إنشاء تبويب {TabLabel} لأول مرة بقيم معتمدة ومراجعة.";
        }

        if (string.Equals(sanitizedOld, sanitizedProposed, StringComparison.Ordinal))
        {
            return "لا توجد تعديلات مدخلة.";
        }

        try
        {
            using var oldDoc = JsonDocument.Parse(sanitizedOld);
            using var newDoc = JsonDocument.Parse(sanitizedProposed);
            var changedKeys = new List<string>();

            foreach (var prop in newDoc.RootElement.EnumerateObject())
            {
                if (!oldDoc.RootElement.TryGetProperty(prop.Name, out var oldProp)
                    || oldProp.ToString() != prop.Value.ToString())
                {
                    changedKeys.Add(prop.Name);
                }
            }

            foreach (var prop in oldDoc.RootElement.EnumerateObject())
            {
                if (!newDoc.RootElement.TryGetProperty(prop.Name, out _) && !changedKeys.Contains(prop.Name))
                {
                    changedKeys.Add(prop.Name);
                }
            }

            if (changedKeys.Count > 0)
            {
                return $"تعديل {changedKeys.Count} حقول في تبويب {TabLabel}.";
            }
        }
        catch (JsonException)
        {
        }

        return $"تعديل محتوى تبويب {TabLabel}.";
    }

    private static ProfileTabViewModel CreateTabViewModel(string tabKey) => tabKey switch
    {
        "economic" => new EconomicTabViewModel(),
        "social" => new SocialTabViewModel(),
        "health" => new HealthTabViewModel(),
        "followup" => new FollowupTabViewModel(),
        "guidance" => new GuidanceTabViewModel(),
        _ => throw new ArgumentOutOfRangeException(nameof(tabKey), $"Unknown tabKey: {tabKey}"),
    };
}
