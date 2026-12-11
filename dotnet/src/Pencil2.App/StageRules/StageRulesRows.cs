// Task 8: display rows for the reference-data page. Every rule row carries the
// official, local and effective value plus its source and the drift marker;
// label rows carry the official and effective Arabic name. Rows are immutable
// projections of the Application view records: the page edits through
// RuleEditViewModel, so a persisted row never mutates in place. The drift
// marker is text (glyph + word) so no signal relies on colour alone.
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Pencil2.Application.StageRules;

namespace Pencil2.App.StageRules;

/// <summary>Source vocabulary of the custom-over-official rule layer.</summary>
public static class RuleSourceText
{
    public const string Official = "official";
    public const string Custom = "custom";

    public static string Label(string? source) => source switch
    {
        Custom => "محلي",
        Official => "رسمي",
        _ => "—",
    };
}

/// <summary>Arabic caption for a reference-data catalog table.</summary>
public static class ReferenceDataTableText
{
    public static string Label(string? tableName) => tableName switch
    {
        ReferenceDataTables.Levels => "مستوى",
        ReferenceDataTables.Streams => "مسلك",
        ReferenceDataTables.Subjects => "مادة",
        ReferenceDataTables.Coefficients => "معاملات",
        ReferenceDataTables.ExamCounts => "عدد الفروض",
        ReferenceDataTables.Weights => "نسب",
        _ => tableName ?? "—",
    };
}

/// <summary>Basis-point (10000 = 100%) formatting shared by rows and the edit panel.</summary>
public static class WeightDisplay
{
    public static string Format(int? examBps, int? activityBps) =>
        examBps is null && activityBps is null
            ? "—"
            : $"{Percent(examBps)} / {Percent(activityBps)}";

    public static string Percent(int? bps) =>
        bps is null ? "—" : (bps.Value / 100m).ToString("0.##", CultureInfo.InvariantCulture) + "%";

    public static decimal ToPercent(int? bps) => bps is null ? 0m : bps.Value / 100m;

    public static int ToBasisPoints(decimal percent) =>
        (int)Math.Round(percent * 100m, MidpointRounding.AwayFromZero);
}

/// <summary>Source plus drift marker shared by every rule row.</summary>
public abstract class RuleRowViewModel
{
    protected RuleRowViewModel(string? source, bool isDrifted)
    {
        Source = source;
        IsDrifted = isDrifted;
    }

    public string? Source { get; }

    public bool IsDrifted { get; }

    public bool HasCustom => string.Equals(Source, RuleSourceText.Custom, StringComparison.Ordinal);

    public string SourceLabel => RuleSourceText.Label(Source);

    /// <summary>Text marker (glyph + word) so drift never relies on colour alone.</summary>
    public string DriftMarker => IsDrifted ? "⚠ منحرف" : string.Empty;
}

/// <summary>One coefficient row: official / local / effective + drift.</summary>
public sealed class CoefficientRowViewModel : RuleRowViewModel
{
    public CoefficientRowViewModel(CoefficientRuleView view)
        : base(view?.Source, view?.IsDrifted ?? false)
    {
        ArgumentNullException.ThrowIfNull(view);
        CycleCode = view.CycleCode;
        LevelCode = view.LevelCode;
        StreamCode = view.StreamCode;
        SubjectCode = view.SubjectCode;
        SubjectLabel = view.SubjectLabel;
        OfficialCoefficient = view.OfficialCoefficient;
        CustomCoefficient = view.CustomCoefficient;
        EffectiveCoefficient = view.EffectiveCoefficient;
    }

    public string CycleCode { get; }

    public string LevelCode { get; }

    public string StreamCode { get; }

    public string SubjectCode { get; }

    public string SubjectLabel { get; }

    public int? OfficialCoefficient { get; }

    public int? CustomCoefficient { get; }

    public int? EffectiveCoefficient { get; }
}

/// <summary>One exam-count row: official / local / effective + drift.</summary>
public sealed class ExamCountRowViewModel : RuleRowViewModel
{
    public ExamCountRowViewModel(ExamCountRuleView view, string? levelLabel = null)
        : base(view?.Source, view?.IsDrifted ?? false)
    {
        ArgumentNullException.ThrowIfNull(view);
        CycleCode = view.CycleCode;
        LevelCode = view.LevelCode;
        LevelDisplay = LevelFormat(view.LevelCode, levelLabel);
        SubjectCode = view.SubjectCode;
        SubjectLabel = view.SubjectLabel;
        OfficialExamCount = view.OfficialExamCount;
        CustomExamCount = view.CustomExamCount;
        EffectiveExamCount = view.EffectiveExamCount;
    }

    public string CycleCode { get; }

    public string LevelCode { get; }

    public string LevelDisplay { get; }

    public string SubjectCode { get; }

    public string SubjectLabel { get; }

    public int? OfficialExamCount { get; }

    public int? CustomExamCount { get; }

    public int? EffectiveExamCount { get; }

    internal static string LevelFormat(string levelCode, string? levelLabel) =>
        string.Equals(levelCode, "*", StringComparison.Ordinal)
            ? "كل المستويات (*)"
            : string.IsNullOrWhiteSpace(levelLabel)
                ? levelCode
                : $"{levelLabel} ({levelCode})";
}

/// <summary>One subject-weight row (basis points rendered as percentages).</summary>
public sealed class WeightRowViewModel : RuleRowViewModel
{
    public WeightRowViewModel(SubjectWeightRuleView view, string? levelLabel = null)
        : base(view?.Source, view?.IsDrifted ?? false)
    {
        ArgumentNullException.ThrowIfNull(view);
        CycleCode = view.CycleCode;
        LevelCode = view.LevelCode;
        LevelDisplay = ExamCountRowViewModel.LevelFormat(view.LevelCode, levelLabel);
        SubjectCode = view.SubjectCode;
        SubjectLabel = view.SubjectLabel;
        OfficialExamWeightBps = view.OfficialExamWeightBps;
        OfficialActivityWeightBps = view.OfficialActivityWeightBps;
        CustomExamWeightBps = view.CustomExamWeightBps;
        CustomActivityWeightBps = view.CustomActivityWeightBps;
        EffectiveExamWeightBps = view.EffectiveExamWeightBps;
        EffectiveActivityWeightBps = view.EffectiveActivityWeightBps;
    }

    public string CycleCode { get; }

    public string LevelCode { get; }

    public string LevelDisplay { get; }

    public string SubjectCode { get; }

    public string SubjectLabel { get; }

    public int? OfficialExamWeightBps { get; }

    public int? OfficialActivityWeightBps { get; }

    public int? CustomExamWeightBps { get; }

    public int? CustomActivityWeightBps { get; }

    public int? EffectiveExamWeightBps { get; }

    public int? EffectiveActivityWeightBps { get; }

    public string OfficialWeightsDisplay =>
        WeightDisplay.Format(OfficialExamWeightBps, OfficialActivityWeightBps);

    public string CustomWeightsDisplay =>
        WeightDisplay.Format(CustomExamWeightBps, CustomActivityWeightBps);

    public string EffectiveWeightsDisplay =>
        WeightDisplay.Format(EffectiveExamWeightBps, EffectiveActivityWeightBps);
}

/// <summary>One catalog label row (level, stream or subject).</summary>
public sealed class LabelRowViewModel : RuleRowViewModel
{
    public LabelRowViewModel(LookupLabelView view)
        : base(view?.IsCustom == true ? RuleSourceText.Custom : RuleSourceText.Official, isDrifted: false)
    {
        ArgumentNullException.ThrowIfNull(view);
        TableName = view.TableName;
        Code = view.Code;
        CycleCode = view.CycleCode;
        OfficialLabel = view.OfficialLabel;
        CustomLabel = view.CustomLabel;
        EffectiveLabel = view.EffectiveLabel;
        IsCustom = view.IsCustom;
    }

    public string TableName { get; }

    public string Code { get; }

    public string? CycleCode { get; }

    public string OfficialLabel { get; }

    public string? CustomLabel { get; }

    public string EffectiveLabel { get; }

    public bool IsCustom { get; }

    public string TableLabel => ReferenceDataTableText.Label(TableName);

    /// <summary>Explicit custom/official marker next to the source column.</summary>
    public string CustomDisplay => IsCustom ? "نعم" : "لا";
}

/// <summary>One missing-rule gap (coefficient, weight or exam count for a level/stream pair).</summary>
public sealed class MissingRuleRowViewModel
{
    public MissingRuleRowViewModel(MissingRuleView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        CycleCode = view.CycleCode;
        LevelCode = view.LevelCode;
        StreamCode = view.StreamCode;
        Kind = view.Kind;
        Subjects = view.Subjects ?? Array.Empty<ReferenceDataSubjectOption>();
    }

    public string CycleCode { get; }

    public string LevelCode { get; }

    public string StreamCode { get; }

    public string Kind { get; }

    /// <summary>Subjects lacking the rule; empty for a whole-context coefficient gap.</summary>
    public IReadOnlyList<ReferenceDataSubjectOption> Subjects { get; }

    public string KindLabel => Kind switch
    {
        MissingRuleKinds.Coefficient => "معاملات المسلك",
        MissingRuleKinds.Weight => "نسبة مادة",
        MissingRuleKinds.ExamCount => "عدد الفروض",
        _ => Kind,
    };

    public string SubjectsDisplay => Subjects.Count == 0
        ? "كل المواد"
        : string.Join("، ", Subjects.Select(subject => subject.Label));

    /// <summary>The '*' sentinel means the gap applies to the whole cycle/level.</summary>
    public string StreamDisplay =>
        string.Equals(StreamCode, "*", StringComparison.Ordinal) ? "كل المسالك" : StreamCode;
}

/// <summary>One append-only change-log row, newest first.</summary>
public sealed class ChangeLogRowViewModel
{
    public ChangeLogRowViewModel(RuleChangeLogView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        Id = view.Id;
        ChangedAt = view.ChangedAt;
        ChangedBy = view.ChangedBy;
        TableName = view.TableName;
        RuleSetId = view.RuleSetId;
        EntityKey = view.EntityKey;
        Action = view.Action;
        OldValue = view.OldValue;
        NewValue = view.NewValue;
        Reason = view.Reason;
        MemoRef = view.MemoRef;
    }

    public int Id { get; }

    public DateTime ChangedAt { get; }

    public string ChangedBy { get; }

    public string TableName { get; }

    public int? RuleSetId { get; }

    public string EntityKey { get; }

    public string Action { get; }

    public string? OldValue { get; }

    public string? NewValue { get; }

    public string? Reason { get; }

    public string? MemoRef { get; }

    public string ChangedAtDisplay =>
        ChangedAt.ToLocalTime().ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);

    public string TableLabel => ReferenceDataTableText.Label(TableName);

    public string ActionLabel => Action switch
    {
        "upsert_custom" => "تصحيح محلي",
        "reset_official" => "عودة إلى الرسمي",
        "seed_update" => "تحديث البذور",
        "label_update" => "تصحيح اسم",
        "label_reset" => "عودة الاسم الرسمي",
        _ => Action,
    };
}

/// <summary>Which reference-data entity the open edit panel writes.</summary>
public enum RuleEditKind
{
    Coefficient,
    ExamCount,
    Weight,
    Label,
}

/// <summary>
/// State of the one open edit panel: the value field(s), the mandatory reason,
/// the optional memo reference and whether a custom value exists to reset.
/// </summary>
public sealed class RuleEditViewModel : INotifyPropertyChanged
{
    private int value;
    private decimal examWeightPercent;
    private decimal activityWeightPercent;
    private string labelText = string.Empty;
    private string? reason;
    private string? memoRef;
    private string? levelCode;
    private string? streamCode;
    private string? subjectCode;

    public RuleEditViewModel(RuleEditKind kind, string title, string targetLabel, bool canReset, bool isNew = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetLabel);
        if (isNew && kind == RuleEditKind.Label)
        {
            throw new ArgumentException("Catalog labels are corrected, never added.", nameof(isNew));
        }

        Kind = kind;
        Title = title;
        TargetLabel = targetLabel;
        CanReset = canReset && !isNew;
        IsNew = isNew;
    }

    public RuleEditKind Kind { get; }

    public string Title { get; }

    public string TargetLabel { get; }

    /// <summary>True when a custom row exists, so «العودة إلى الرسمي» is available.</summary>
    public bool CanReset { get; }

    /// <summary>
    /// True for «إضافة قاعدة»: the key (level / stream / subject) is picked in the
    /// panel instead of coming from a selected row. Saving writes a custom row.
    /// </summary>
    public bool IsNew { get; }

    public string CycleCode { get; init; } = string.Empty;

    /// <summary>Rule level; '*' means every level of the cycle. Editable only when <see cref="IsNew"/>.</summary>
    public string? LevelCode
    {
        get => levelCode;
        set => SetField(ref levelCode, value);
    }

    /// <summary>Rule stream; '*' means every stream. Editable only when <see cref="IsNew"/>.</summary>
    public string? StreamCode
    {
        get => streamCode;
        set => SetField(ref streamCode, value);
    }

    /// <summary>Rule subject code. Editable only when <see cref="IsNew"/>.</summary>
    public string? SubjectCode
    {
        get => subjectCode;
        set => SetField(ref subjectCode, value);
    }

    public bool ShowLevelPicker => IsNew && Kind is RuleEditKind.Coefficient or RuleEditKind.ExamCount or RuleEditKind.Weight;

    public bool ShowStreamPicker => IsNew && Kind == RuleEditKind.Coefficient;

    public bool ShowSubjectPicker => IsNew;

    /// <summary>The picked key is complete enough to write (new rules only; existing rows always are).</summary>
    public bool HasCompleteKey =>
        !IsNew
        || (!string.IsNullOrWhiteSpace(SubjectCode)
            && (!ShowLevelPicker || !string.IsNullOrWhiteSpace(LevelCode))
            && (!ShowStreamPicker || !string.IsNullOrWhiteSpace(StreamCode)));

    public string TableName { get; init; } = string.Empty;

    public string CatalogCode { get; init; } = string.Empty;

    public string? LabelCycleCode { get; init; }

    public bool IsValueKind => Kind is RuleEditKind.Coefficient or RuleEditKind.ExamCount;

    public bool IsWeight => Kind == RuleEditKind.Weight;

    public bool IsLabel => Kind == RuleEditKind.Label;

    /// <summary>Coefficient, exam count or exam-weight percentage.</summary>
    public int Value
    {
        get => value;
        set => SetField(ref this.value, value);
    }

    public decimal ExamWeightPercent
    {
        get => examWeightPercent;
        set => SetField(ref examWeightPercent, value);
    }

    public decimal ActivityWeightPercent
    {
        get => activityWeightPercent;
        set => SetField(ref activityWeightPercent, value);
    }

    public string LabelText
    {
        get => labelText;
        set => SetField(ref labelText, value);
    }

    public string? Reason
    {
        get => reason;
        set => SetField(ref reason, value);
    }

    public string? MemoRef
    {
        get => memoRef;
        set => SetField(ref memoRef, value);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void SetField<T>(ref T field, T next, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, next))
        {
            return;
        }

        field = next;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
