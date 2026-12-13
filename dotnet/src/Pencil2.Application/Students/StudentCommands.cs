// M1 Students — write use-cases (CQRS-lite handlers).
// Role + cycle checks are enforced here in Application, never in the UI.
// The actor and cycle always come from the injected session provider.

using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Students;
using System.Security.Cryptography;
using System.Text.Json;

namespace Pencil2.Application.Students;

/// <summary>
/// The Import Center's year-clear seam. The clear must run through the student
/// service so its cascades share one unit; the narrow interface keeps the App
/// testable without a real database.
/// </summary>
public interface IStudentYearClear
{
    Task<int> DeleteByYearAsync(string schoolYear, CancellationToken ct = default);
}

public sealed record StudentCorrectionRequest(
    long StudentId,
    string SchoolYear,
    IReadOnlyDictionary<string, object?> Fields,
    DateTime? ExpectedUpdatedAt,
    string Reason);

public sealed partial class StudentCommandService : IStudentYearClear
{
    public const string CorrectStudentOperation = "student.update";
    private readonly IStudentRepository _repo;
    private readonly IActorProvider _actor;
    private readonly IUnitOfWork _unit;
    private readonly IAcademicWriteGuard _guard;
    private readonly TimeProvider _clock;
    private readonly IStudentFileCorrectionStore? _fileCorrections;

    public StudentCommandService(
        IStudentRepository repo,
        IActorProvider actor,
        IUnitOfWork unit,
        IAcademicWriteGuard? guard = null,
        TimeProvider? clock = null,
        IStudentFileCorrectionStore? fileCorrections = null)
    {
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(unit);
        _repo = repo;
        _actor = actor;
        _unit = unit;
        _clock = clock ?? TimeProvider.System;
        _guard = guard ?? new AcademicWriteGuard(actor, () => PermissiveSchoolYearCalendarSnapshot.Instance, _clock);
        _fileCorrections = fileCorrections;
    }

    public async Task CorrectHistoricalStudentFileAsync(
        StudentFileCorrectionRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        StudentFileCorrection.Validate(request);

        if (_fileCorrections is null)
        {
            throw new InvalidOperationException("Student file correction store is not configured.");
        }

        string year = SchoolYearCalendar.ValidateSchoolYear(request.SchoolYear);
        string currentYear = SchoolYearCalendar.FromTimeProvider(_clock);
        if (string.CompareOrdinal(year, currentYear) >= 0)
        {
            throw new BusinessRuleException(
                "التصحيح مخصص للسنوات السابقة فقط.", AcademicWriteGuardErrorCodes.NonCurrentYear);
        }

        ActorContext actor = _actor.Current;
        AccessPolicy.Require(actor, Capability.YearReopen);
        AccessPolicy.Require(actor, Capability.StudentFilesWrite);
        string cycle = AccessPolicy.RequireCycle(actor);
        if (!string.Equals(cycle, request.CycleCode, StringComparison.Ordinal))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, string.Empty);
        }

        CorrectionOperation expectedOp = StudentFileCorrection.For(request, cycle);
        ConfirmedCorrection correction = ConfirmedCorrection.Current
            ?? throw new InvalidOperationException("The student file correction must run inside a confirmed operation.");
        if (correction.ActorId != actor.UserId
            || !correction.Matches(expectedOp)
            || request.Reason.Trim() != correction.Reason)
        {
            throw new InvalidOperationException("The student file correction does not match the confirmed operation.");
        }

        _guard.Require(new AcademicWriteIntent(
            Capability.StudentFilesWrite,
            year,
            StudentId: request.StudentId,
            DocumentKey: request.DocKey.Trim(),
            Operation: StudentFileCorrection.Operation,
            TargetDigest: expectedOp.Target.InputDigest,
            CycleCode: cycle));

        await _fileCorrections.CorrectAsync(request, ct).ConfigureAwait(false);
    }

    /// <summary>students:add — required: code, full_name, school_year.</summary>
    public async Task<long> CreateAsync(
        CreateStudentRequest request, CancellationToken ct = default)
    {
        var fields = new Dictionary<string, object?>
        {
            ["code"] = request.Code, ["full_name"] = request.FullName, ["school_year"] = request.SchoolYear,
        };
        StudentValidation.RequireFields(fields, "code", "full_name", "school_year");
        string year = StudentValidation.RequireSchoolYear(request.SchoolYear);
        string cycle = _guard.Require(AcademicWriteIntent.ForStudentRoster(year));

        var student = new Student
        {
            Code = request.Code.Trim(),
            FullName = request.FullName.Trim(),
            FamilyName = request.FamilyName?.Trim(),
            BirthDate = StudentValidation.OptionalDate("birth_date", request.BirthDate),
            BirthPlace = request.BirthPlace ?? string.Empty,
            Gender = request.Gender?.Trim(),
            Section = request.Section?.Trim(),
            // --- STEP3-LEVEL-FREEZE (owned by Step 3): create ignores inbound
            // level — students.level is derived from sections at read time.
            Level = string.Empty,
            SchoolName = request.SchoolName ?? string.Empty,
            SchoolYear = year,
            Status = request.Status is null
                ? StudentStatus.Active
                : StudentStatusCodes.Parse(request.Status),
            RegistrationType = request.RegistrationType ?? "new",
            CycleCode = cycle,
        };
        return await _repo.InsertAsync(student, ct);
    }

    /// <summary>
    /// students:addBulk — roster or status import. Max 5000 rows. Per-item validation
    /// mirrors the IPC handler; status semantics mirror addBulk (status updated only
    /// when the item provides a value — PQ-3). Audit labeling (students vs
    /// student-status) is the import-audit concern of the ImportCenter package.
    /// </summary>
    public async Task<BulkUpsertResult> BulkUpsertAsync(
        IReadOnlyList<CreateStudentRequest> items, CancellationToken ct = default)
    {
        ActorContext actor = _actor.Current;
        AccessPolicy.Require(actor, Capability.StudentsWrite);
        string cycle = AccessPolicy.RequireCycle(actor);
        if (items.Count > Student.MaxBulkBatch)
        {
            throw new StudentValidationException("حجم الدفعة يتجاوز الحد الأقصى المسموح به (5000).");
        }

        var rows = new List<StudentBulkUpsert>(items.Count);
        foreach (var request in items)
        {
            var fields = new Dictionary<string, object?>
            {
                ["code"] = request.Code, ["full_name"] = request.FullName, ["school_year"] = request.SchoolYear,
            };
            StudentValidation.RequireFields(fields, "code", "full_name", "school_year");
            string year = StudentValidation.RequireSchoolYear(request.SchoolYear);
            cycle = _guard.Require(AcademicWriteIntent.ForYear(Capability.StudentsWrite, year));
            if (request.Status is not null && !StudentStatusCodes.IsValid(request.Status))
            {
                throw new StudentValidationException("وضعية التلميذ غير صالحة");
            }

            // H10: null means "not provided" and is carried to the repository as
            // such; an explicit "active" must be able to re-activate a dropout.
            StudentStatus? status = request.Status is null
                ? null
                : StudentStatusCodes.Parse(request.Status);
            rows.Add(new StudentBulkUpsert(new Student
            {
                Code = request.Code.Trim(),
                FullName = request.FullName.Trim(),
                FamilyName = request.FamilyName?.Trim(),
                BirthDate = StudentValidation.OptionalDate("birth_date", request.BirthDate),
                BirthPlace = request.BirthPlace ?? string.Empty,
                Gender = request.Gender?.Trim(),
                Section = request.Section?.Trim(),
                // --- STEP3-LEVEL-FREEZE (owned by Step 3): bulk ignores inbound
                // level — students.level is derived from sections at read time.
                Level = string.Empty,
                SchoolName = request.SchoolName ?? string.Empty,
                SchoolYear = year,
                Status = status ?? StudentStatus.Active,
                RegistrationType = request.RegistrationType ?? "new",
                CycleCode = cycle,
            }, status));
        }

        return await _repo.UpsertBulkAsync(rows, cycle, ct);
    }

    /// <summary>
    /// students:update — only UpdatableFields present in <paramref name="fields"/>
    /// are written; cycle_code and school_year are always ignored (immutable key columns).
    /// </summary>
    public Task<(bool Success, string? Error, int Updated)> UpdateAsync(
        long id, IReadOnlyDictionary<string, object?> fields, CancellationToken ct) =>
        UpdateAsync(id, fields, null, ct);

    public Task<(bool Success, string? Error, int Updated)> UpdateAsync(
        long id, IReadOnlyDictionary<string, object?> fields, DateTime? expectedUpdatedAt = null, CancellationToken ct = default)
        => UpdateCoreAsync(id, fields, expectedUpdatedAt, null, ct);

    private async Task<(bool Success, string? Error, int Updated)> UpdateCoreAsync(
        long id, IReadOnlyDictionary<string, object?> fields, DateTime? expectedUpdatedAt, string? operation, CancellationToken ct)
    {
        ActorContext actor = _actor.Current;
        AccessPolicy.Require(actor, Capability.StudentsWrite);
        string cycle = AccessPolicy.RequireCycle(actor);
        if (id <= 0)
        {
            return (false, "معرف التلميذ غير صالح.", 0);
        }

        var normalized = StudentValidation.NormalizeAliases(fields);
        var updates = normalized
            .Where(kv => !string.Equals(kv.Key, "cycle_code", StringComparison.Ordinal)
                && !string.Equals(kv.Key, "school_year", StringComparison.Ordinal))
            .Where(kv => Student.UpdatableFields.Contains(kv.Key))
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);

        if (updates.Count == 0)
        {
            return (false, "لا توجد حقول صالحة للتحديث.", 0);
        }

        Student? existing = await _repo.GetByIdAsync(id, cycle, ct).ConfigureAwait(false);
        if (existing is not null && !string.IsNullOrWhiteSpace(existing.SchoolYear))
        {
            _guard.Require(operation is null
                ? AcademicWriteIntent.ForStudentRoster(existing.SchoolYear) with { StudentId = id }
                : new AcademicWriteIntent(Capability.StudentsWrite, existing.SchoolYear,
                    StudentId: id, Operation: operation));
        }

        if (updates.TryGetValue("status", out object? status))
        {
            if (status is not string s || !StudentStatusCodes.IsValid(s))
            {
                return (false, "وضعية التلميذ غير صالحة.", 0);
            }

            updates["status"] = StudentStatusCodes.ToCode(StudentStatusCodes.Parse(s));
        }

        int updated = await _repo.UpdateFieldsAsync(id, cycle, updates, expectedUpdatedAt, ct);
        return (true, null, updated);
    }

    public async Task<(bool Success, string? Error, int Updated)> CorrectHistoricalStudentAsync(
        StudentCorrectionRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var capturedFields = StudentValidation.NormalizeAliases(request.Fields);
        if (capturedFields.Values.Any(value => value is not null and not string and not DateOnly))
        {
            throw new ArgumentException("Correction fields must contain immutable student values.", nameof(request));
        }

        request = request with { Fields = capturedFields };
        string year = SchoolYearCalendar.ValidateSchoolYear(request.SchoolYear);
        if (string.CompareOrdinal(year, SchoolYearCalendar.FromTimeProvider(_clock)) >= 0)
        {
            throw new BusinessRuleException("التصحيح مخصص للسنوات السابقة فقط.", AcademicWriteGuardErrorCodes.NonCurrentYear);
        }

        ConfirmedCorrection correction = ConfirmedCorrection.Current
            ?? throw new InvalidOperationException("The student correction must run inside a confirmed operation.");
        if (!correction.Matches(CorrectionFor(request, correction.Operation.CycleCode))
            || request.Reason.Trim() != correction.Reason)
        {
            throw new InvalidOperationException("The student correction does not match the confirmed operation.");
        }

        ActorContext actor = _actor.Current;
        AccessPolicy.Require(actor, Capability.YearReopen);
        AccessPolicy.Require(actor, Capability.StudentsWrite);
        string cycle = AccessPolicy.RequireCycle(actor);
        Student? student = await _repo.GetByIdAsync(request.StudentId, cycle, ct).ConfigureAwait(false);
        if (student is null || student.SchoolYear != year)
        {
            throw new BusinessRuleException("لم يعد التلميذ موجوداً في السنة المحددة.", AcademicWriteGuardErrorCodes.NonCurrentYear);
        }

        var fields = StudentValidation.NormalizeAliases(request.Fields);
        if (fields.TryGetValue("school_year", out object? requestedYear) && !Equals(requestedYear, year))
        {
            throw new BusinessRuleException("لا يمكن نقل سجل السنة أثناء التصحيح.", AcademicWriteGuardErrorCodes.NonCurrentYear);
        }

        ct.ThrowIfCancellationRequested();
        return await UpdateCoreAsync(request.StudentId, fields, request.ExpectedUpdatedAt, CorrectStudentOperation, ct).ConfigureAwait(false);
    }

    public static CorrectionOperation CorrectionFor(StudentCorrectionRequest request, string cycle)
    {
        var fields = StudentValidation.NormalizeAliases(request.Fields);
        bool sectionSpecified = fields.TryGetValue("section", out object? sectionValue);
        string? section = sectionSpecified
            ? (sectionValue as string)?.Trim()
            : null;
        var orderedFields = new SortedDictionary<string, object?>(fields, StringComparer.Ordinal);
        byte[] serialized = JsonSerializer.SerializeToUtf8Bytes(new { Fields = orderedFields, request.ExpectedUpdatedAt });
        string digest = Convert.ToHexString(SHA256.HashData(serialized));
        return new CorrectionOperation(CorrectStudentOperation, request.SchoolYear, cycle, Capability.StudentsWrite,
            new CorrectionTarget(nameof(Student), request.StudentId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                string.IsNullOrEmpty(section) ? null : section, digest, sectionSpecified));
    }

    /// <summary>students:delete — soft delete (DeletedAt + audit), cycle-scoped.</summary>
    public async Task<(bool Success, string? Error, int Deleted)> DeleteAsync(
        long id, CancellationToken ct = default)
    {
        ActorContext actor = _actor.Current;
        AccessPolicy.Require(actor, Capability.StudentsWrite);
        string cycle = AccessPolicy.RequireCycle(actor);
        if (id <= 0)
        {
            return (false, "معرف التلميذ غير صالح.", 0);
        }

        Student? existing = await _repo.GetByIdAsync(id, cycle, ct).ConfigureAwait(false);
        if (existing is not null && !string.IsNullOrWhiteSpace(existing.SchoolYear))
        {
            _guard.Require(AcademicWriteIntent.ForYear(Capability.StudentsWrite, existing.SchoolYear));
        }

        int deleted = await _unit.ExecuteAsync(
            token => _repo.SoftDeleteByIdAsync(id, cycle, token), ct);
        return (true, null, deleted);
    }

    /// <summary>students:deleteByYear — cycle-scoped year clear (soft).</summary>
    public async Task<int> DeleteByYearAsync(
        string schoolYear, CancellationToken ct = default)
    {
        string year = StudentValidation.RequireSchoolYear(schoolYear);
        string cycle = _guard.Require(AcademicWriteIntent.ForYear(Capability.StudentsWrite, year));
        return await _unit.ExecuteAsync(
            token => _repo.SoftDeleteByYearAsync(year, cycle, token), ct);
    }

    /// <summary>
    /// students:updateStatusBulk — max 500 items; invalid rows skipped.
    /// The data-school-year guard and the batch write share one unit of work.
    /// A refusal rolls that unit back, and both steps lease its ambient context.
    /// </summary>
    public async Task<int> UpdateStatusBulkAsync(
        IReadOnlyList<(long StudentId, string Status)> items, CancellationToken ct = default)
    {
        ActorContext actor = _actor.Current;
        AccessPolicy.Require(actor, Capability.StudentsWrite);
        string cycle = AccessPolicy.RequireCycle(actor);
        if (items.Count > Student.MaxStatusBulkBatch)
        {
            throw new StudentValidationException("حجم الدفعة يتجاوز الحد الأقصى المسموح به (500).");
        }

        return await _unit.ExecuteAsync(async token =>
        {
            await RequireBulkStatusYearsAsync(items, cycle, token).ConfigureAwait(false);
            return await _repo.UpdateStatusBulkAsync(items, cycle, token).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// One cycle-scoped year lookup for every id the bulk write would load.
    /// Invalid ids are not queried. An invalid student status still participates:
    /// a closed data school year refuses the batch before any row is skipped.
    /// </summary>
    private async Task RequireBulkStatusYearsAsync(
        IReadOnlyList<(long StudentId, string Status)> items, string cycle, CancellationToken ct)
    {
        long[] ids = items
            .Select(item => item.StudentId)
            .Where(id => id > 0 && id <= int.MaxValue)
            .Distinct()
            .ToArray();
        if (ids.Length == 0)
        {
            return;
        }

        IReadOnlyList<StudentRecordYear> rows = await _repo
            .ListRecordYearsByIdsAsync(ids, cycle, ct)
            .ConfigureAwait(false);
        Dictionary<long, string> yearById = new(rows.Count);
        foreach (StudentRecordYear row in rows)
        {
            yearById[row.StudentId] = row.SchoolYear;
        }

        foreach (long studentId in ids)
        {
            if (yearById.TryGetValue(studentId, out string? schoolYear))
            {
                _guard.Require(AcademicWriteIntent.ForYear(Capability.StudentsWrite, schoolYear));
            }
        }
    }

    /// <summary>
    /// studentMovements:add — ownership resolves from the student code; the resolved
    /// row id is authoritative. Unknown code throws; foreign-cycle owner throws.
    /// The movement insert and its student side-effect share one unit, so a failure
    /// leaves neither the movement nor the section/status change. Competing writes for
    /// the same student record are serialized (per-record lock on PostgreSQL), and the
    /// side-effect applies only when the new movement is the latest in its projection
    /// under <see cref="StudentMovementChronology"/>: an older out-of-order entry stays
    /// in history without overwriting a newer status or section, while status and
    /// section effects are evaluated independently.
    /// </summary>
    public async Task AddMovementAsync(
        AddMovementRequest request, CancellationToken ct = default)
    {
        string code = request.StudentCode?.Trim() ?? string.Empty;
        if (code.Length == 0)
        {
            throw new StudentValidationException("رمز التلميذ مطلوب");
        }

        string year = StudentValidation.RequireSchoolYear(request.SchoolYear);
        string cycle = _guard.Require(AcademicWriteIntent.ForYear(Capability.StudentsWrite, year));
        var type = MovementTypeCodes.Parse(request.MovementType);
        var date = StudentValidation.RequireDate("movement_date", request.MovementDate);
        var movement = new StudentMovement
        {
            MovementType = type,
            FromSection = request.FromSection?.Trim(),
            ToSection = request.ToSection?.Trim(),
            MovementDate = date,
            Notes = request.Notes?.Trim(),
            SchoolYear = year,
            CycleCode = cycle,
        };

        await _unit.ExecuteAsync(async token =>
        {
            Student? student = await _repo.GetByCodeAsync(code, year, cycle, token)
                .ConfigureAwait(false);
            if (student is null)
            {
                bool foreignCycle = await _repo.ExistsInAnyCycleAsync(code, year, token)
                    .ConfigureAwait(false);
                throw foreignCycle
                    ? new AuthorizationException(AuthorizationErrorCodes.Forbidden, string.Empty)
                    : new StudentValidationException($"لا يوجد تلميذ بالرمز {code}.");
            }

            movement.StudentId = student.Id;
            movement.CycleCode = student.CycleCode;

            // Serialize against competing movement writes for this record, then re-read
            // it under the lock so FromSection defaults and the chronology check below
            // observe the committed state, not the pre-lock resolution.
            await _repo.AcquireStudentMovementLockAsync(student.Id, year, student.CycleCode, token)
                .ConfigureAwait(false);
            Student? locked = await _repo.GetByIdAsync(student.Id, student.CycleCode, token)
                .ConfigureAwait(false);
            if (locked is null
                || locked.SchoolYear != year
                || !string.Equals(locked.Code, code, StringComparison.Ordinal)
                || !string.Equals(locked.CycleCode, student.CycleCode, StringComparison.Ordinal))
            {
                throw new BusinessRuleException(
                    "تم تعديل سجل التلميذ في جلسة أخرى؛ يرجى إعادة التحميل.", "CONCURRENT_CHANGE");
            }

            student = locked;
            if (type is MovementType.Departure or MovementType.Dropout && string.IsNullOrEmpty(movement.FromSection))
            {
                movement.FromSection = student.Section;
            }

            await _repo.InsertMovementAsync(movement, token).ConfigureAwait(false);

            // The inserted movement now carries its Id, so the shared (date, Id)
            // chronology decides whether it may move the roster: only the latest
            // movement of the relevant projection (status or section) applies.
            IReadOnlyList<StudentMovement> history = await _repo
                .ListMovementsByStudentAsync(student.Id, year, student.CycleCode, token)
                .ConfigureAwait(false);

            if (type == MovementType.Internal && movement.ToSection is not null)
            {
                if (StudentMovementChronology.IsLatestSectionMovement(movement, history))
                {
                    await _repo.UpdateSectionAsync(student.Id, student.CycleCode, movement.ToSection, token)
                        .ConfigureAwait(false);
                }
            }
            else if (MovementTypeCodes.ResultingStatus(type) is StudentStatus status)
            {
                if (StudentMovementChronology.IsLatestStatusMovement(movement, history))
                {
                    await _repo.UpdateStatusAsync(student.Id, student.CycleCode, status, token)
                        .ConfigureAwait(false);
                }
            }
        }, ct);
    }

    /// <summary>studentFiles:setDocumentStatus / upsert — single doc cell.</summary>
    public async Task SetDocumentStatusAsync(
        string studentCode, string schoolYear, string docKey, bool isPresent,
        CancellationToken ct = default)
    {
        string code = studentCode?.Trim() ?? string.Empty;
        if (code.Length == 0)
        {
            throw new StudentValidationException("رمز التلميذ مطلوب");
        }

        string year = StudentValidation.RequireSchoolYear(schoolYear);
        string cycle = _guard.Require(AcademicWriteIntent.ForYear(Capability.StudentFilesWrite, year));
        if (string.IsNullOrWhiteSpace(docKey))
        {
            throw new StudentValidationException("مفتاح الوثيقة مطلوب");
        }

        await _repo.SetDocumentStatusAsync(code, year, cycle, docKey.Trim(), isPresent, ct);
    }

    /// <summary>studentFiles:upsertBulk — unknown codes throw; foreign-cycle skipped.</summary>
    public async Task<FilesBulkResult> UpsertFilesBulkAsync(
        IReadOnlyList<FileUpsertItem> items, CancellationToken ct = default)
    {
        ActorContext actor = _actor.Current;
        AccessPolicy.Require(actor, Capability.StudentFilesWrite);
        string cycle = AccessPolicy.RequireCycle(actor);
        foreach (var item in items)
        {
            string year = StudentValidation.RequireSchoolYear(item.SchoolYear);
            cycle = _guard.Require(AcademicWriteIntent.ForYear(Capability.StudentFilesWrite, year));
        }

        return await _repo.UpsertFilesBulkAsync(items, cycle, ct);
    }
}
