// M1 Students — write use-cases (CQRS-lite handlers).
// Role + cycle checks are enforced here in Application, never in the UI.
// Every method takes the session-resolved ActorContext explicitly.

using Pencil2.Domain.Students;

namespace Pencil2.Application.Students;

public sealed class StudentCommandService
{
    private readonly IStudentRepository _repo;

    public StudentCommandService(IStudentRepository repo) => _repo = repo;

    /// <summary>students:add — required: code, full_name, school_year.</summary>
    public async Task<long> CreateAsync(
        CreateStudentRequest request, ActorContext actor, CancellationToken ct = default)
    {
        actor.RequireWriteRole();
        string cycle = actor.RequireCycle();
        var fields = new Dictionary<string, object?>
        {
            ["code"] = request.Code, ["full_name"] = request.FullName, ["school_year"] = request.SchoolYear,
        };
        StudentValidation.RequireFields(fields, "code", "full_name", "school_year");
        string year = StudentValidation.RequireSchoolYear(request.SchoolYear);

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
        IReadOnlyList<CreateStudentRequest> items, ActorContext actor, CancellationToken ct = default)
    {
        actor.RequireWriteRole();
        string cycle = actor.RequireCycle();
        if (items.Count > Student.MaxBulkBatch)
        {
            throw new StudentValidationException("Batch size exceeds maximum of 5000");
        }

        var students = new List<Student>(items.Count);
        var statusesProvided = new List<bool>(items.Count);
        foreach (var request in items)
        {
            var fields = new Dictionary<string, object?>
            {
                ["code"] = request.Code, ["full_name"] = request.FullName, ["school_year"] = request.SchoolYear,
            };
            StudentValidation.RequireFields(fields, "code", "full_name", "school_year");
            string year = StudentValidation.RequireSchoolYear(request.SchoolYear);
            if (request.Status is not null && !StudentStatusCodes.IsValid(request.Status))
            {
                throw new StudentValidationException("وضعية التلميذ غير صالحة");
            }

            statusesProvided.Add(request.Status is not null);
            students.Add(new Student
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
                Status = request.Status is null
                    ? StudentStatus.Active
                    : StudentStatusCodes.Parse(request.Status),
                RegistrationType = request.RegistrationType ?? "new",
                CycleCode = cycle,
            });
        }

        // Items without an explicit status must not overwrite an existing status:
        // the repository applies the provided-status-only rule per row.
        return await _repo.UpsertBulkAsync(students, cycle, ct);
    }

    /// <summary>
    /// students:update — only UpdatableFields present in <paramref name="fields"/>
    /// are written; cycle_code is always ignored (PQ-2); school_year re-validated.
    /// </summary>
    public async Task<(bool Success, string? Error, int Updated)> UpdateAsync(
        long id, IReadOnlyDictionary<string, object?> fields, ActorContext actor,
        CancellationToken ct = default)
    {
        actor.RequireWriteRole();
        string cycle = actor.RequireCycle();
        if (id <= 0)
        {
            return (false, "Invalid student id", 0);
        }

        var normalized = StudentValidation.NormalizeAliases(fields);
        var updates = normalized
            .Where(kv => !string.Equals(kv.Key, "cycle_code", StringComparison.Ordinal))
            .Where(kv => Student.UpdatableFields.Contains(kv.Key))
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);

        if (updates.Count == 0)
        {
            return (false, "No valid fields to update", 0);
        }

        if (updates.TryGetValue("school_year", out object? year))
        {
            updates["school_year"] = StudentValidation.RequireSchoolYear(year as string);
        }

        if (updates.TryGetValue("status", out object? status) && status is string s && s.Trim().Length > 0)
        {
            updates["status"] = StudentStatusCodes.ToCode(StudentStatusCodes.Parse(s));
        }

        int updated = await _repo.UpdateFieldsAsync(id, cycle, updates, ct);
        return (true, null, updated);
    }

    /// <summary>students:delete — soft delete (DeletedAt + audit), cycle-scoped.</summary>
    public async Task<(bool Success, string? Error, int Deleted)> DeleteAsync(
        long id, ActorContext actor, CancellationToken ct = default)
    {
        actor.RequireWriteRole();
        string cycle = actor.RequireCycle();
        if (id <= 0)
        {
            return (false, "Invalid student id", 0);
        }

        int deleted = await _repo.SoftDeleteByIdAsync(id, cycle, ct);
        return (true, null, deleted);
    }

    /// <summary>students:deleteByYear — cycle-scoped year clear (soft).</summary>
    public async Task<int> DeleteByYearAsync(
        string schoolYear, ActorContext actor, CancellationToken ct = default)
    {
        actor.RequireWriteRole();
        string cycle = actor.RequireCycle();
        string year = StudentValidation.RequireSchoolYear(schoolYear);
        return await _repo.SoftDeleteByYearAsync(year, cycle, ct);
    }

    /// <summary>students:updateStatusBulk — max 500 items; invalid rows skipped.</summary>
    public async Task<int> UpdateStatusBulkAsync(
        IReadOnlyList<(long StudentId, string Status)> items, ActorContext actor,
        CancellationToken ct = default)
    {
        actor.RequireWriteRole();
        string cycle = actor.RequireCycle();
        if (items.Count > Student.MaxStatusBulkBatch)
        {
            throw new StudentValidationException("Batch size exceeds maximum of 500");
        }

        return await _repo.UpdateStatusBulkAsync(items, cycle, ct);
    }

    /// <summary>
    /// studentMovements:add — ownership resolves from the student code; the resolved
    /// row id is authoritative. Unknown code throws; foreign-cycle owner throws.
    /// </summary>
    public async Task AddMovementAsync(
        AddMovementRequest request, ActorContext actor, CancellationToken ct = default)
    {
        actor.RequireWriteRole();
        string cycle = actor.RequireCycle();
        string code = request.StudentCode?.Trim() ?? string.Empty;
        if (code.Length == 0)
        {
            throw new StudentValidationException("رمز التلميذ مطلوب");
        }

        string year = StudentValidation.RequireSchoolYear(request.SchoolYear);
        var type = MovementTypeCodes.Parse(request.MovementType);
        var date = StudentValidation.RequireDate("movement_date", request.MovementDate);

        await _repo.AddMovementAsync(new StudentMovement
        {
            MovementType = type,
            FromSection = request.FromSection?.Trim(),
            ToSection = request.ToSection?.Trim(),
            MovementDate = date,
            Notes = request.Notes?.Trim(),
            SchoolYear = year,
            CycleCode = cycle,
        }, code, ct);
    }

    /// <summary>studentFiles:setDocumentStatus / upsert — single doc cell.</summary>
    public async Task SetDocumentStatusAsync(
        string studentCode, string schoolYear, string docKey, bool isPresent,
        ActorContext actor, CancellationToken ct = default)
    {
        actor.RequireWriteRole();
        string cycle = actor.RequireCycle();
        string code = studentCode?.Trim() ?? string.Empty;
        if (code.Length == 0)
        {
            throw new StudentValidationException("رمز التلميذ مطلوب");
        }

        string year = StudentValidation.RequireSchoolYear(schoolYear);
        if (string.IsNullOrWhiteSpace(docKey))
        {
            throw new StudentValidationException("مفتاح الوثيقة مطلوب");
        }

        await _repo.SetDocumentStatusAsync(code, year, cycle, docKey.Trim(), isPresent, ct);
    }

    /// <summary>studentFiles:upsertBulk — unknown codes throw; foreign-cycle skipped.</summary>
    public async Task<FilesBulkResult> UpsertFilesBulkAsync(
        IReadOnlyList<FileUpsertItem> items, ActorContext actor, CancellationToken ct = default)
    {
        actor.RequireWriteRole();
        string cycle = actor.RequireCycle();
        foreach (var item in items)
        {
            StudentValidation.RequireSchoolYear(item.SchoolYear);
        }

        return await _repo.UpsertFilesBulkAsync(items, cycle, ct);
    }
}
