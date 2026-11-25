using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.Application.Students;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Students;

namespace Pencil2.App.Students;

public sealed record MovementTypeOption(MovementType Type, string DisplayName);
public sealed record StudentStatusOption(StudentStatus Status, string DisplayName);

public sealed record CorrectionProposalDescriptor(
    long Generation,
    MovementType MovementType,
    string? FromSection,
    string? ToSection,
    DateOnly MovementDate,
    string? Notes,
    string? StudentSection,
    StudentStatus StudentStatus,
    bool EnrollmentExplicitlyReviewed);

public sealed class StudentMovementCorrectionEditorViewModel : PageViewModel
{
    private static readonly IReadOnlyList<MovementTypeOption> AllMovementTypes = new List<MovementTypeOption>
    {
        new(MovementType.Arrival, "وافد (Arrival)"),
        new(MovementType.Departure, "مغادر (Departure)"),
        new(MovementType.Internal, "داخلي (Internal)"),
        new(MovementType.Dropout, "منقطع (Dropout)"),
        new(MovementType.Expulsion, "مفصول (Expulsion)"),
        new(MovementType.NotEnrolled, "غير ملتحق (NotEnrolled)"),
        new(MovementType.TransferredIn, "منقول داخلياً (TransferredIn)"),
    };

    private static readonly IReadOnlyList<StudentStatusOption> AllStatuses = new List<StudentStatusOption>
    {
        new(StudentStatus.Active, "متمدرس (Active)"),
        new(StudentStatus.Dropout, "منقطع (Dropout)"),
        new(StudentStatus.Expelled, "مفصول (Expelled)"),
        new(StudentStatus.NotEnrolled, "غير ملتحق (NotEnrolled)"),
        new(StudentStatus.TransferredIn, "منقول (TransferredIn)"),
        new(StudentStatus.Inactive, "غير متمدرس (Inactive)"),
    };

    private long _generation;
    private readonly IReadOnlyList<MovementTypeOption> _movementTypes;
    private readonly IReadOnlyList<StudentStatusOption> _statuses;
    private readonly string _warningNotice;
    private const string WarningText = "تنبيه: تصحيح أحدث حركة يراجع ويعتمد وضعية وقسم التلميذ صراحة دون إعادة حساب بقية الحركات. تبقى الحركات السابقة وسجلات الإصدارات التاريخية مصونة دون تغيير، وقد تنعكس التغييرات في الوثائق والكشوف اللاحقة.";
    private MovementType _proposedMovementType;
    private string _proposedMovementDateText;
    private string? _proposedFromSection;
    private string? _proposedToSection;
    private string? _proposedNotes;
    private string? _proposedStudentSection;
    private StudentStatus _proposedStudentStatus;
    private bool _enrollmentExplicitlyReviewed;
    private string? _validationError;

    public StudentMovementCorrectionEditorViewModel(
        ICommandErrorSink errorSink,
        StudentMovementCorrectionSnapshot snapshot,
        IReadOnlyList<string> canonicalSections,
        Func<Task> onConfirm,
        Action onCancel)
        : base(errorSink)
    {
        Snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
        CanonicalSections = new ObservableCollection<string>(canonicalSections);
        _movementTypes = AllMovementTypes;
        _statuses = AllStatuses;
        _warningNotice = WarningText;

        _proposedMovementType = snapshot.MovementType;
        _proposedMovementDateText = snapshot.MovementDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        _proposedFromSection = snapshot.FromSection;
        _proposedToSection = snapshot.ToSection;
        _proposedNotes = snapshot.Notes;
        _proposedStudentSection = snapshot.StudentSection;
        _proposedStudentStatus = snapshot.StudentStatus;

        ConfirmCommand = GuardedCommand(_ => onConfirm(), () => CanConfirm);
        CancelCommand = GuardedSyncCommand(onCancel);

        UpdateValidation();
    }

    public StudentMovementCorrectionSnapshot Snapshot { get; }
    public ObservableCollection<string> CanonicalSections { get; }
    public IReadOnlyList<MovementTypeOption> MovementTypes => _movementTypes;
    public IReadOnlyList<StudentStatusOption> Statuses => _statuses;

    public int MovementId => Snapshot.MovementId;
    public int StudentId => Snapshot.StudentId;
    public string StudentCode => Snapshot.StudentCode;
    public string StudentName => Snapshot.StudentFullName;
    public string SchoolYear => Snapshot.SchoolYear;
    public string CycleCode => Snapshot.CycleCode;

    public string OldMovementTypeText => MovementTypeOptionFor(Snapshot.MovementType)?.DisplayName ?? Snapshot.MovementType.ToString();
    public string OldMovementDateText => Snapshot.MovementDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
    public string OldFromSectionText => string.IsNullOrWhiteSpace(Snapshot.FromSection) ? "—" : Snapshot.FromSection;
    public string OldToSectionText => string.IsNullOrWhiteSpace(Snapshot.ToSection) ? "—" : Snapshot.ToSection;
    public string OldNotesText => string.IsNullOrWhiteSpace(Snapshot.Notes) ? "—" : Snapshot.Notes;
    public string OldStudentSectionText => string.IsNullOrWhiteSpace(Snapshot.StudentSection) ? "—" : Snapshot.StudentSection;
    public string OldStudentStatusText => StudentStatusOptionFor(Snapshot.StudentStatus)?.DisplayName ?? Snapshot.StudentStatus.ToString();

    public MovementType ProposedMovementType
    {
        get => _proposedMovementType;
        set
        {
            if (SetProperty(ref _proposedMovementType, value))
            {
                _generation++;
                // Align status suggestion with established semantics
                if (value == MovementType.Arrival && _proposedStudentStatus != StudentStatus.Active)
                {
                    ProposedStudentStatus = StudentStatus.Active;
                }
                else if (value is MovementType.Departure or MovementType.Dropout && _proposedStudentStatus != StudentStatus.Inactive)
                {
                    ProposedStudentStatus = StudentStatus.Inactive;
                }

                UpdateValidation();
            }
        }
    }

    public string ProposedMovementDateText
    {
        get => _proposedMovementDateText;
        set
        {
            if (SetProperty(ref _proposedMovementDateText, value))
            {
                _generation++;
                UpdateValidation();
            }
        }
    }

    public DateOnly ProposedMovementDate
    {
        get
        {
            if (DateOnly.TryParseExact(_proposedMovementDateText, "dd/MM/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly d))
            {
                return d;
            }
            if (DateOnly.TryParse(_proposedMovementDateText, CultureInfo.InvariantCulture, out DateOnly d2))
            {
                return d2;
            }
            return Snapshot.MovementDate;
        }
    }

    public string? ProposedFromSection
    {
        get => _proposedFromSection;
        set
        {
            if (SetProperty(ref _proposedFromSection, value))
            {
                _generation++;
                UpdateValidation();
            }
        }
    }

    public string? ProposedToSection
    {
        get => _proposedToSection;
        set
        {
            if (SetProperty(ref _proposedToSection, value))
            {
                _generation++;
                if (ProposedMovementType == MovementType.Internal && !string.IsNullOrWhiteSpace(value))
                {
                    ProposedStudentSection = value;
                }
                UpdateValidation();
            }
        }
    }

    public string? ProposedNotes
    {
        get => _proposedNotes;
        set
        {
            if (SetProperty(ref _proposedNotes, value))
            {
                _generation++;
                UpdateValidation();
            }
        }
    }

    public string? ProposedStudentSection
    {
        get => _proposedStudentSection;
        set
        {
            if (SetProperty(ref _proposedStudentSection, value))
            {
                _generation++;
                if (ProposedMovementType == MovementType.Internal && !string.IsNullOrWhiteSpace(value) && _proposedToSection != value)
                {
                    _proposedToSection = value;
                    OnPropertyChanged(nameof(ProposedToSection));
                }
                UpdateValidation();
            }
        }
    }

    public StudentStatus ProposedStudentStatus
    {
        get => _proposedStudentStatus;
        set
        {
            if (SetProperty(ref _proposedStudentStatus, value))
            {
                _generation++;
                UpdateValidation();
            }
        }
    }

    public bool EnrollmentExplicitlyReviewed
    {
        get => _enrollmentExplicitlyReviewed;
        set
        {
            if (SetProperty(ref _enrollmentExplicitlyReviewed, value))
            {
                _generation++;
                UpdateValidation();
            }
        }
    }

    public string? ValidationError
    {
        get => _validationError;
        private set
        {
            if (SetProperty(ref _validationError, value))
            {
                OnPropertyChanged(nameof(HasValidationError));
                OnPropertyChanged(nameof(CanConfirm));
                ConfirmCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool HasValidationError => !string.IsNullOrEmpty(ValidationError);

    public bool HasMovementChanges =>
        _proposedMovementType != Snapshot.MovementType
        || !string.Equals(EffectiveProposedFromSection, Snapshot.FromSection, StringComparison.Ordinal)
        || !string.Equals(EffectiveProposedToSection, Snapshot.ToSection, StringComparison.Ordinal)
        || ProposedMovementDate != Snapshot.MovementDate
        || !string.Equals(EffectiveProposedNotes, Snapshot.Notes, StringComparison.Ordinal);

    public bool HasStudentChanges =>
        !string.Equals(EffectiveProposedStudentSection, Snapshot.StudentSection, StringComparison.Ordinal)
        || _proposedStudentStatus != Snapshot.StudentStatus;

    public bool HasChanges => HasMovementChanges || HasStudentChanges;

    public bool CanConfirm => EnrollmentExplicitlyReviewed && HasChanges && !HasValidationError;

    public string? EffectiveProposedFromSection =>
        string.Equals(_proposedFromSection, Snapshot.FromSection, StringComparison.Ordinal)
            ? Snapshot.FromSection
            : (string.IsNullOrWhiteSpace(_proposedFromSection) ? null : _proposedFromSection.Trim());

    public string? EffectiveProposedToSection =>
        string.Equals(_proposedToSection, Snapshot.ToSection, StringComparison.Ordinal)
            ? Snapshot.ToSection
            : (string.IsNullOrWhiteSpace(_proposedToSection) ? null : _proposedToSection.Trim());

    public string? EffectiveProposedNotes =>
        string.Equals(_proposedNotes, Snapshot.Notes, StringComparison.Ordinal)
            ? Snapshot.Notes
            : (string.IsNullOrWhiteSpace(_proposedNotes) ? null : _proposedNotes.Trim());

    public string? EffectiveProposedStudentSection =>
        string.Equals(_proposedStudentSection, Snapshot.StudentSection, StringComparison.Ordinal)
            ? Snapshot.StudentSection // Preserve exact raw legacy section
            : (string.IsNullOrWhiteSpace(_proposedStudentSection) ? null : _proposedStudentSection.Trim());

    public CorrectionProposalDescriptor CreateDescriptor() => new(
        _generation,
        ProposedMovementType,
        EffectiveProposedFromSection,
        EffectiveProposedToSection,
        ProposedMovementDate,
        EffectiveProposedNotes,
        EffectiveProposedStudentSection,
        ProposedStudentStatus,
        EnrollmentExplicitlyReviewed);

    public StudentMovementCorrectionRequest BuildRequest(string reason)
    {
        return new StudentMovementCorrectionRequest(
            Snapshot.MovementId,
            Snapshot.StudentId,
            Snapshot.StudentCode,
            Snapshot.SchoolYear,
            Snapshot.CycleCode,
            Snapshot.MovementType,
            Snapshot.FromSection,
            Snapshot.ToSection,
            Snapshot.MovementDate,
            Snapshot.Notes,
            Snapshot.MovementUpdatedAt,
            ProposedMovementType,
            EffectiveProposedFromSection,
            EffectiveProposedToSection,
            ProposedMovementDate,
            EffectiveProposedNotes,
            Snapshot.StudentSection,
            Snapshot.StudentStatus,
            Snapshot.StudentUpdatedAt,
            EffectiveProposedStudentSection,
            ProposedStudentStatus,
            EnrollmentExplicitlyReviewed,
            Snapshot.TimelineHash,
            Snapshot.MovementStateHash,
            Snapshot.StudentStateHash,
            reason);
    }

    public string WarningNotice => _warningNotice;

    public IAsyncRelayCommand ConfirmCommand { get; }
    public IRelayCommand CancelCommand { get; }

    private void UpdateValidation()
    {
        if (!DateOnly.TryParseExact(_proposedMovementDateText, "dd/MM/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date)
            && !DateOnly.TryParse(_proposedMovementDateText, CultureInfo.InvariantCulture, out date))
        {
            ValidationError = "صيغة تاريخ الحركة غير صالحة (الصيغة المطلوبة: DD/MM/YYYY).";
            return;
        }

        string dateYear = SchoolYearCalendar.FromDate(date);
        if (!string.Equals(dateYear, SchoolYear, StringComparison.Ordinal))
        {
            ValidationError = $"تاريخ الحركة ({date:dd/MM/yyyy}) يقع خارج نطاق السنة الدراسية {SchoolYear}.";
            return;
        }

        if (ProposedMovementType == MovementType.Arrival && ProposedStudentStatus != StudentStatus.Active)
        {
            ValidationError = "حركة الوافد (Arrival) تتطلب أن تكون وضعية التلميذ متمدرس (Active).";
            return;
        }

        if (ProposedMovementType is MovementType.Departure or MovementType.Dropout && ProposedStudentStatus != StudentStatus.Inactive)
        {
            ValidationError = "حركة المغادرة أو الانقطاع (Departure/Dropout) تتطلب أن تكون وضعية التلميذ غير متمدرس (Inactive).";
            return;
        }

        if (ProposedMovementType == MovementType.Internal)
        {
            string? effTo = EffectiveProposedToSection;
            string? effSec = EffectiveProposedStudentSection;

            if (string.IsNullOrWhiteSpace(effTo))
            {
                ValidationError = "الحركة الداخلية (Internal) تتطلب تحديد القسم الهدف.";
                return;
            }

            if (!string.Equals(effTo, effSec, StringComparison.Ordinal))
            {
                ValidationError = "في الحركة الداخلية (Internal) يجب أن يتطابق القسم الهدف مع قسم التلميذ المعتمد.";
                return;
            }
        }

        if (!HasChanges)
        {
            ValidationError = "لم يتم إدخال أي تعديل على بيانات الحركة أو وضعية وقسم التلميذ.";
            return;
        }

        if (!EnrollmentExplicitlyReviewed)
        {
            ValidationError = "يجب التأشير على مراجعة واعتماد قسم ووضعية التلميذ صراحةً.";
            return;
        }

        ValidationError = null;
    }

    private static MovementTypeOption? MovementTypeOptionFor(MovementType type) =>
        AllMovementTypes.FirstOrDefault(o => o.Type == type);

    private static StudentStatusOption? StudentStatusOptionFor(StudentStatus status) =>
        AllStatuses.FirstOrDefault(o => o.Status == status);
}
