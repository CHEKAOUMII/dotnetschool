using CommunityToolkit.Mvvm.ComponentModel;

namespace Pencil2.App.DirectorLicensing;

/// <summary>
/// One row of the trial-merge conflict review: a single server-reported disagreement
/// between the trial workspace and the destination school, plus the director's explicit
/// per-conflict decision. <see cref="KeepExisting"/> starts false and is only ever set by
/// the director in the UI — the view-model never checks it on the director's behalf, so a
/// conflict can never be skipped silently. Keeping the existing record is the only v1
/// resolution; the alternative is cancelling the whole migration.
/// </summary>
public sealed class DirectorTrialMergeConflictReviewItem : ObservableObject
{
    private bool _keepExisting;

    public DirectorTrialMergeConflictReviewItem(DirectorTrialMergeConflict conflict)
    {
        ArgumentNullException.ThrowIfNull(conflict);
        Scope = conflict.Scope ?? string.Empty;
        NaturalKey = conflict.NaturalKey ?? string.Empty;
        Kind = conflict.Kind ?? string.Empty;
        SourcePayloadHash = conflict.SourcePayloadHash;
        DestinationPayloadHash = conflict.DestinationPayloadHash;
    }

    public string Scope { get; }

    public string NaturalKey { get; }

    public string Kind { get; }

    public string? SourcePayloadHash { get; }

    public string? DestinationPayloadHash { get; }

    /// <summary>True only after the director explicitly chose to keep the destination record for this conflict.</summary>
    public bool KeepExisting
    {
        get => _keepExisting;
        set
        {
            if (SetProperty(ref _keepExisting, value))
            {
                OnPropertyChanged(nameof(DisplayLine));
            }
        }
    }

    /// <summary>Arabic review line: scope, natural key, disagreement kind and the current decision.</summary>
    public string DisplayLine
    {
        get
        {
            string kindLabel = Kind switch
            {
                DirectorTrialMergeKinds.ContentMismatch => "المحتوى مختلف عن السجل الموجود في الوجهة",
                DirectorTrialMergeKinds.ScopeMismatch => "خارج نطاق الوجهة المعتمد",
                "DuplicateBusinessKey" => "يوجد سجل بالمعرّف نفسه في المؤسسة",
                "ParentConflict" => "يعتمد على سجل آخر فيه تعارض",
                _ => string.IsNullOrWhiteSpace(Kind) ? "تعارض" : Kind,
            };
            string decision = _keepExisting ? "الاحتفاظ بالموجود" : "لم يُقرَّر بعد";
            string label = NaturalKey;
            if (Scope == "SchoolWork" && NaturalKey.Split('/') is [string table, string hash] && hash.Length == 64)
            {
                string name = table switch
                {
                    "students" => "التلاميذ",
                    "teachers" => "الموظفون والأساتذة",
                    "student_files" => "ملفات التلاميذ",
                    "grades" => "النقط",
                    "settings" => "إعدادات المؤسسة",
                    "absence_days" or "absences" => "الغياب",
                    "work_certificates" => "شهادات العمل",
                    _ => table,
                };
                label = $"{name} ({hash[..10]})";
            }

            return $"{label} — {kindLabel} — {decision}";
        }
    }
}
