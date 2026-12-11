using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Pencil2.Application.Auth;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Students;

namespace Pencil2.Application.Students;

public sealed record StudentMovementCorrectionRequest(
    int MovementId,
    int StudentId,
    string StudentCode,
    string SchoolYear,
    string CycleCode,
    // Expected movement state
    MovementType ExpectedMovementType,
    string? ExpectedFromSection,
    string? ExpectedToSection,
    DateOnly ExpectedMovementDate,
    string? ExpectedNotes,
    DateTime? ExpectedMovementUpdatedAt,
    // Proposed movement state
    MovementType ProposedMovementType,
    string? ProposedFromSection,
    string? ProposedToSection,
    DateOnly ProposedMovementDate,
    string? ProposedNotes,
    // Expected student state
    string? ExpectedStudentSection,
    StudentStatus ExpectedStudentStatus,
    DateTime? ExpectedStudentUpdatedAt,
    // Proposed student state (explicitly reviewed)
    string? ProposedStudentSection,
    StudentStatus ProposedStudentStatus,
    bool EnrollmentExplicitlyReviewed,
    // Hashes & Reason
    string ExpectedTimelineHash,
    string ExpectedMovementHash,
    string ExpectedStudentHash,
    string Reason);

public sealed record StudentMovementCorrectionSnapshot(
    int MovementId,
    int StudentId,
    string StudentCode,
    string StudentFullName,
    string SchoolYear,
    string CycleCode,
    MovementType MovementType,
    string? FromSection,
    string? ToSection,
    DateOnly MovementDate,
    string? Notes,
    DateTime? MovementUpdatedAt,
    string? StudentSection,
    StudentStatus StudentStatus,
    DateTime? StudentUpdatedAt,
    bool IsLatestMovement,
    string TimelineHash,
    string MovementStateHash,
    string StudentStateHash);

public interface IStudentMovementCorrectionStore
{
    Task<StudentMovementCorrectionSnapshot?> ReadSnapshotAsync(
        int movementId, CancellationToken ct = default);

    Task<IReadOnlyList<string>> ListCanonicalSectionsAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default);

    Task CorrectAsync(
        StudentMovementCorrectionRequest request, CancellationToken ct = default);
}

public sealed class StudentMovementCorrectionService
{
    private readonly IStudentMovementCorrectionStore _store;
    private readonly IAcademicWriteGuard _guard;
    private readonly IActorProvider _actor;
    private readonly TimeProvider _clock;

    public StudentMovementCorrectionService(
        IStudentMovementCorrectionStore store,
        IAcademicWriteGuard guard,
        IActorProvider actor,
        TimeProvider? clock = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _guard = guard ?? throw new ArgumentNullException(nameof(guard));
        _actor = actor ?? throw new ArgumentNullException(nameof(actor));
        _clock = clock ?? TimeProvider.System;
    }

    [ReadOnlyOperation]
    public Task<StudentMovementCorrectionSnapshot?> ReadSnapshotAsync(int movementId, CancellationToken ct = default) =>
        _store.ReadSnapshotAsync(movementId, ct);

    public Task<IReadOnlyList<string>> ListCanonicalSectionsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
        _store.ListCanonicalSectionsAsync(schoolYear, cycleCode, ct);

    public async Task CorrectHistoricalMovementAsync(StudentMovementCorrectionRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        StudentMovementCorrection.Validate(request);

        ActorContext actor = _actor.Current;
        AccessPolicy.Require(actor, Capability.StudentsWrite);
        AccessPolicy.Require(actor, Capability.YearReopen);
        string actorCycle = AccessPolicy.RequireCycle(actor);
        if (!string.Equals(actorCycle, request.CycleCode, StringComparison.Ordinal))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, string.Empty);
        }

        string currentYear = SchoolYearCalendar.FromTimeProvider(_clock);
        if (string.CompareOrdinal(request.SchoolYear, currentYear) >= 0)
        {
            throw new BusinessRuleException(
                "تصحيح حركة التلميذ مخصص للسنوات الدراسية السابقة فقط.",
                AcademicWriteGuardErrorCodes.NonCurrentYear);
        }

        CorrectionOperation op = StudentMovementCorrection.For(request, request.CycleCode);

        var intent = new AcademicWriteIntent(
            Capability.StudentsWrite,
            request.SchoolYear,
            Section: request.ProposedStudentSection ?? request.ExpectedStudentSection,
            StudentId: request.StudentId,
            Operation: StudentMovementCorrection.Operation,
            TargetDigest: op.Target.InputDigest,
            CycleCode: request.CycleCode,
            MovementId: request.MovementId);

        _guard.Require(intent);

        await _store.CorrectAsync(request, ct).ConfigureAwait(false);
    }
}

public static class StudentMovementCorrection
{
    public static string? EnrollmentStatusError(MovementType movement, StudentStatus status,
        MovementType previousMovement, StudentStatus previousStatus)
    {
        if (movement == MovementType.Dropout && status == StudentStatus.Inactive
            && previousMovement == movement && previousStatus == status)
        {
            return null;
        }

        return MovementTypeCodes.ResultingStatus(movement) switch
        {
            StudentStatus.Active when status != StudentStatus.Active => "حركة الوافد تتطلب أن تكون وضعية التلميذ متمدرس.",
            StudentStatus.Inactive when status != StudentStatus.Inactive => "حركة المغادرة تتطلب أن تكون وضعية التلميذ غير متمدرس.",
            StudentStatus.Dropout when status != StudentStatus.Dropout => "حركة الانقطاع تتطلب أن تكون وضعية التلميذ منقطعاً.",
            _ => null,
        };
    }

    public const string Operation = "student_movement.update";

    public static CorrectionOperation For(StudentMovementCorrectionRequest request, string cycleCode)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(cycleCode);
        Validate(request);

        byte[] digestBytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            request.MovementId,
            request.StudentId,
            request.StudentCode,
            request.SchoolYear,
            request.CycleCode,
            ExpectedMovementType = request.ExpectedMovementType.ToString(),
            request.ExpectedFromSection,
            request.ExpectedToSection,
            request.ExpectedMovementDate,
            ExpectedNotesHash = HashString(request.ExpectedNotes),
            request.ExpectedMovementUpdatedAt,
            ProposedMovementType = request.ProposedMovementType.ToString(),
            request.ProposedFromSection,
            request.ProposedToSection,
            request.ProposedMovementDate,
            ProposedNotesHash = HashString(request.ProposedNotes),
            request.ExpectedStudentSection,
            ExpectedStudentStatus = request.ExpectedStudentStatus.ToString(),
            request.ExpectedStudentUpdatedAt,
            request.ProposedStudentSection,
            ProposedStudentStatus = request.ProposedStudentStatus.ToString(),
            request.EnrollmentExplicitlyReviewed,
            request.ExpectedTimelineHash,
            request.ExpectedMovementHash,
            request.ExpectedStudentHash,
        });

        string inputDigest = Convert.ToHexString(SHA256.HashData(digestBytes));

        return new CorrectionOperation(
            Operation,
            request.SchoolYear,
            cycleCode,
            Capability.StudentsWrite,
            new CorrectionTarget(
                nameof(StudentMovement),
                request.MovementId.ToString(CultureInfo.InvariantCulture),
                RelatedSection: request.ProposedStudentSection ?? request.ExpectedStudentSection,
                InputDigest: inputDigest));
    }

    public static void Validate(StudentMovementCorrectionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.MovementId <= 0)
        {
            throw new ArgumentException("Movement ID must be positive.", nameof(request));
        }

        if (request.StudentId <= 0)
        {
            throw new ArgumentException("Student ID must be positive.", nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.StudentCode))
        {
            throw new ArgumentException("Student code is required.", nameof(request));
        }

        SchoolYearCalendar.ValidateSchoolYear(request.SchoolYear);

        if (string.IsNullOrWhiteSpace(request.CycleCode))
        {
            throw new ArgumentException("Cycle code is required.", nameof(request));
        }

        if (!request.EnrollmentExplicitlyReviewed)
        {
            throw new StudentValidationException(
                "يجب مراجعة واعتماد قسم التلميذ ووضعيته صراحةً لإتمام عملية التصحيح.");
        }

        if (!Enum.IsDefined(request.ProposedMovementType) || !Enum.IsDefined(request.ProposedStudentStatus))
        {
            throw new StudentValidationException("نوع الحركة أو وضعية التسجيل غير صالح.");
        }

        if (string.IsNullOrWhiteSpace(request.ExpectedTimelineHash))
        {
            throw new ArgumentException("Expected timeline hash is required.", nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.ExpectedMovementHash))
        {
            throw new ArgumentException("Expected movement hash is required.", nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.ExpectedStudentHash))
        {
            throw new ArgumentException("Expected student hash is required.", nameof(request));
        }

        // Validate movement date is in data year (Aug 1 - Jul 31)
        string movementYear = SchoolYearCalendar.FromDate(request.ProposedMovementDate);
        if (!string.Equals(movementYear, request.SchoolYear, StringComparison.Ordinal))
        {
            throw new StudentValidationException(
                $"تاريخ الحركة {request.ProposedMovementDate:dd/MM/yyyy} خارج نطاق السنة الدراسية {request.SchoolYear}.");
        }

        // String length limits
        if (request.ProposedFromSection?.Length > 100)
        {
            throw new StudentValidationException("طول القسم المصدر يتجاوز 100 حرف.");
        }

        if (request.ProposedToSection?.Length > 100)
        {
            throw new StudentValidationException("طول القسم الهدف يتجاوز 100 حرف.");
        }

        if (request.ProposedStudentSection?.Length > 100)
        {
            throw new StudentValidationException("طول قسم التلميذ يتجاوز 100 حرف.");
        }

        if (request.ProposedNotes?.Length > 500)
        {
            throw new StudentValidationException("طول الملاحظات يتجاوز 500 حرف.");
        }

        // Domain semantics
        if (EnrollmentStatusError(request.ProposedMovementType, request.ProposedStudentStatus,
                request.ExpectedMovementType, request.ExpectedStudentStatus) is string statusError)
        {
            throw new StudentValidationException(statusError);
        }

        if (request.ProposedMovementType == MovementType.Internal)
        {
            if (string.IsNullOrWhiteSpace(request.ProposedToSection))
            {
                throw new StudentValidationException(
                    "الحركة الداخلية تتطلب تحديد القسم الهدف.");
            }

            if (!string.Equals(request.ProposedToSection, request.ProposedStudentSection, StringComparison.Ordinal))
            {
                throw new StudentValidationException(
                    "في الحركة الداخلية يجب أن يتطابق القسم الهدف مع قسم التلميذ المعتمد.");
            }
        }

        // Detect if anything changed
        bool movementChanged = HasMovementChanges(request);
        bool studentChanged = HasStudentChanges(request);

        if (!movementChanged && !studentChanged)
        {
            throw new StudentValidationException(
                "لم يطرأ أي تغيير على بيانات أحدث حركة أو وضعية وقسم التلميذ.");
        }
    }

    public static bool HasMovementChanges(StudentMovementCorrectionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.ProposedMovementType != request.ExpectedMovementType
            || !string.Equals(request.ProposedFromSection, request.ExpectedFromSection, StringComparison.Ordinal)
            || !string.Equals(request.ProposedToSection, request.ExpectedToSection, StringComparison.Ordinal)
            || request.ProposedMovementDate != request.ExpectedMovementDate
            || !string.Equals(request.ProposedNotes, request.ExpectedNotes, StringComparison.Ordinal);
    }

    public static bool HasStudentChanges(StudentMovementCorrectionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return !string.Equals(request.ProposedStudentSection, request.ExpectedStudentSection, StringComparison.Ordinal)
            || request.ProposedStudentStatus != request.ExpectedStudentStatus;
    }

    public static string? HashString(string? value)
    {
        // Null stays null so DB null, empty, and hashed free text never collapse
        // into one fingerprint value. Empty hashes its UTF-8 bytes like any
        // other text; only null maps to JSON null.
        if (value is null)
        {
            return null;
        }

        byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return Convert.ToHexString(bytes);
    }

    public static string ComputePairedEvidenceHash(string movementStateHash, string studentStateHash)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(movementStateHash);
        ArgumentException.ThrowIfNullOrWhiteSpace(studentStateHash);

        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            MovementState = movementStateHash,
            StudentState = studentStateHash,
        });
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    public static string ComputeTimelineHash(IEnumerable<StudentMovement> movements)
    {
        ArgumentNullException.ThrowIfNull(movements);
        // Chronological order is preserved (MovementDate asc, Id asc). The
        // payload freezes every mapped scalar per movement, including the
        // exact CreatedAt/UpdatedAt/DeletedAt values and the raw null-vs-empty
        // distinction for section text. Notes remain hashed for privacy, but
        // null (JSON null) differs from the empty-string hash.
        var ordered = movements.OrderBy(m => m.MovementDate).ThenBy(m => m.Id);
        var payload = ordered.Select(m => new
        {
            m.Id,
            m.StudentId,
            MovementType = m.MovementType.ToString(),
            MovementDate = m.MovementDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            FromSection = m.FromSection,
            ToSection = m.ToSection,
            NotesHash = HashString(m.Notes),
            m.SchoolYear,
            m.CycleCode,
            m.CreatedAt,
            m.UpdatedAt,
            m.DeletedAt,
        }).ToArray();

        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    public static string ComputeMovementStateHash(StudentMovement m)
    {
        ArgumentNullException.ThrowIfNull(m);
        // Same exact semantics as ComputeTimelineHash for the target row so a
        // null-vs-empty drift is caught by both fingerprints.
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            m.Id,
            m.StudentId,
            MovementType = m.MovementType.ToString(),
            FromSection = m.FromSection,
            ToSection = m.ToSection,
            MovementDate = m.MovementDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            NotesHash = HashString(m.Notes),
            m.SchoolYear,
            m.CycleCode,
            m.CreatedAt,
            m.UpdatedAt,
            m.DeletedAt,
        });
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    public static string ComputeStudentStateHash(Student s)
    {
        ArgumentNullException.ThrowIfNull(s);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            s.Id,
            s.Code,
            s.FullName,
            s.FamilyName,
            s.NormalizedFullName,
            s.NormalizerVersion,
            BirthDate = s.BirthDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            s.BirthPlace,
            s.Gender,
            s.Section,
            s.Level,
            s.SchoolName,
            s.SchoolYear,
            Status = s.Status.ToString(),
            s.RegistrationType,
            s.CycleCode,
            s.CreatedAt,
            s.UpdatedAt,
            s.DeletedAt,
        });
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    public static string MovementAuditJson(
        int movementId,
        int studentId,
        string studentCode,
        string schoolYear,
        string cycleCode,
        MovementType movementType,
        DateOnly movementDate,
        string? fromSection,
        string? toSection,
        string? notes,
        string? studentSection,
        StudentStatus studentStatus,
        string pairedEvidenceHash)
    {
        return JsonSerializer.Serialize(new
        {
            MovementId = movementId,
            StudentId = studentId,
            StudentCode = studentCode,
            SchoolYear = schoolYear,
            CycleCode = cycleCode,
            MovementType = movementType.ToString(),
            MovementDate = movementDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            FromSection = fromSection,
            ToSection = toSection,
            StudentSection = studentSection,
            StudentStatus = studentStatus.ToString(),
            NotesSha256 = HashString(notes),
            FullStateEvidenceSha256 = pairedEvidenceHash,
        });
    }
}
