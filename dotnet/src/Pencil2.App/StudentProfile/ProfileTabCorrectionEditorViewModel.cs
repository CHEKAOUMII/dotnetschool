using System.Text.Json;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.StudentProfile.Tabs;
using Pencil2.Application.Profile;
using Pencil2.Domain.Profile;

namespace Pencil2.App.StudentProfile;

public sealed class ProfileTabCorrectionEditorViewModel : PageViewModel
{
    private readonly Func<Task> _onConfirm;
    private readonly Action _onCancel;

    public ProfileTabCorrectionEditorViewModel(
        ICommandErrorSink errorSink,
        ProfileCorrectionSnapshot snapshot,
        Func<Task> onConfirm,
        Action onCancel)
        : base(errorSink)
    {
        Snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
        _onConfirm = onConfirm ?? throw new ArgumentNullException(nameof(onConfirm));
        _onCancel = onCancel ?? throw new ArgumentNullException(nameof(onCancel));

        ProposedTab = CreateTabViewModel(snapshot.TabKey, errorSink);
        ProposedTab.Load(snapshot.DataJson ?? "{}");

        ConfirmCommand = GuardedCommand(_ => _onConfirm());
        CancelCommand = GuardedSyncCommand(_onCancel);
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
        ? "تبويب محفوظ سابقاً (تعديل استثنائي)"
        : "تبويب غير مسجل سابقاً (إنشاء مدروس لتبويب متخلف عنه)";

    public ICommand ConfirmCommand { get; }
    public ICommand CancelCommand { get; }

    public string DescribeChanges()
    {
        string proposedJson = ProposedTab.ToJson();
        ProfileTabSanitizer.Sanitize(Snapshot.TabKey, proposedJson, out string sanitizedProposed);
        ProfileTabSanitizer.Sanitize(Snapshot.TabKey, Snapshot.DataJson ?? "{}", out string sanitizedOld);

        if (Snapshot.Exists && string.Equals(sanitizedOld, sanitizedProposed, StringComparison.Ordinal))
        {
            return "لا توجد تعديلات مدخلة.";
        }

        try
        {
            using var oldDoc = JsonDocument.Parse(sanitizedOld);
            using var newDoc = JsonDocument.Parse(sanitizedProposed);
            var changedLines = new List<string>();

            var allowedFields = ProfileTabs.Allowlist.TryGetValue(Snapshot.TabKey, out var fields)
                ? fields
                : new HashSet<string>(StringComparer.Ordinal);

            foreach (string fieldKey in allowedFields)
            {
                bool hasOld = oldDoc.RootElement.TryGetProperty(fieldKey, out JsonElement oldEl);
                bool hasNew = newDoc.RootElement.TryGetProperty(fieldKey, out JsonElement newEl);

                string oldRaw = hasOld ? oldEl.ToString() : string.Empty;
                string newRaw = hasNew ? newEl.ToString() : string.Empty;

                if (!string.Equals(oldRaw, newRaw, StringComparison.Ordinal))
                {
                    string fieldLabel = ProfileCorrection.GetFieldLabel(Snapshot.TabKey, fieldKey);
                    string oldFormatted = hasOld ? ProfileCorrection.FormatFieldValue(fieldKey, oldEl) : "—";
                    string newFormatted = hasNew ? ProfileCorrection.FormatFieldValue(fieldKey, newEl) : "—";

                    if (!Snapshot.Exists)
                    {
                        if (hasNew && newFormatted != "—")
                        {
                            changedLines.Add($"• {fieldLabel}: [{newFormatted}]");
                        }
                    }
                    else
                    {
                        changedLines.Add($"• {fieldLabel}: من [{oldFormatted}] إلى [{newFormatted}]");
                    }
                }
            }

            if (changedLines.Count > 0)
            {
                return string.Join("\n", changedLines);
            }
        }
        catch (JsonException)
        {
        }

        return Snapshot.Exists
            ? $"تعديل محتوى تبويب {TabLabel}."
            : $"إنشاء تبويب {TabLabel} لأول مرة بقيم معتمدة ومراجعة.";
    }

    private static ProfileTabViewModel CreateTabViewModel(string tabKey, ICommandErrorSink errorSink) => tabKey switch
    {
        "economic" => new EconomicTabViewModel(errorSink),
        "social" => new SocialTabViewModel(errorSink),
        "health" => new HealthTabViewModel(errorSink),
        "followup" => new FollowupTabViewModel(errorSink),
        "guidance" => new GuidanceTabViewModel(errorSink),
        _ => throw new ArgumentOutOfRangeException(nameof(tabKey), $"Unknown tabKey: {tabKey}"),
    };
}
