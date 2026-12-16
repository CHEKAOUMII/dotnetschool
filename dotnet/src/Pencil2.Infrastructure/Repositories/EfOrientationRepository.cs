using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Profile;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.StageRules;
using Pencil2.Domain.Profile;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

public sealed class EfOrientationRepository : IOrientationRepository
{
    private readonly AmbientDbScope _db;
    private readonly IActorProvider? _actorProvider;

    public EfOrientationRepository(
        IDbContextFactory<Pencil2DbContext> factory,
        AmbientDbScope? ambient = null,
        IActorProvider? actorProvider = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
        _actorProvider = actorProvider;
    }

    public IReadOnlyList<OrientationRecord> List(string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        string year = (schoolYear ?? string.Empty).Trim();
        AccessPolicy.Require(RequireActorForCycle(cycleCode), Capability.PageView(OrientationService.OrientationPageId));
        using DbContextLease lease = _db.Lease();
        IQueryable<StudentOrientation> query = lease.Context.Set<StudentOrientation>()
            .AsNoTracking()
            .Where(o => o.SchoolYear == year && o.CycleCode == cycleCode);

        return query
            .OrderBy(o => o.StudentCode)
            .Select(o => new OrientationRecord(
                o.StudentCode,
                o.SchoolYear,
                o.OriginStream,
                o.AssignedStream,
                o.Average,
                o.RankNum))
            .ToList();
    }

    public async Task<OrientationImportResult> BulkUpsertAsync(
        string schoolYear,
        string cycleCode,
        IReadOnlyList<OrientationRecord> records,
        CancellationToken ct = default)
    {
        AccessPolicy.Require(RequireActorForCycle(cycleCode), Capability.OrientationWrite);
        OrientationImportResult validation = OrientationImportValidator.Validate(schoolYear, records);
        if (!validation.Ok)
        {
            return validation;
        }

        string year = schoolYear.Trim();
        using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;

        Dictionary<string, Student> studentsByCode = await db.Students
            .AsNoTracking()
            .Where(s => s.SchoolYear == year && s.CycleCode == cycleCode)
            .ToDictionaryAsync(s => s.Code, StringComparer.OrdinalIgnoreCase, ct).ConfigureAwait(false);

        // Preserve the import diagnostic without loading another cycle's student records.
        HashSet<string> foreignCodes = await db.Students
            .Where(s => s.SchoolYear == year && s.CycleCode != cycleCode)
            .Select(s => s.Code)
            .ToHashSetAsync(StringComparer.OrdinalIgnoreCase, ct).ConfigureAwait(false);

        IQueryable<StudentOrientation> existingQuery = db.Set<StudentOrientation>()
            .Where(o => o.SchoolYear == year && o.CycleCode == cycleCode);

        Dictionary<string, StudentOrientation> existingByCode = await existingQuery
            .ToDictionaryAsync(o => o.StudentCode, StringComparer.OrdinalIgnoreCase, ct).ConfigureAwait(false);

        int inserted = 0;
        int updated = 0;
        int unchanged = 0;
        int rejected = 0;
        List<string> skipReasons = [.. validation.SkipReasons];

        foreach ((OrientationRecord record, int index) in records.Select((r, i) => (r, i)))
        {
            ct.ThrowIfCancellationRequested();
            string code = (record.StudentCode ?? string.Empty).Trim();
            if (code.Length == 0 || !string.Equals(record.SchoolYear?.Trim(), year, StringComparison.Ordinal)
                || string.IsNullOrWhiteSpace(record.OriginStream))
            {
                continue; // already counted by validator
            }

            if (!studentsByCode.TryGetValue(code, out Student? student))
            {
                rejected++;
                string reason = foreignCodes.Contains(code) ? OrientationWorkflowErrorCodes.ForeignCycle : "STUDENT_NOT_FOUND";
                skipReasons.Add($"row {index + 1}: {reason} ({code})");
                continue;
            }

            string origin = record.OriginStream.Trim();
            string? target = StudentOrientation.NormalizeOptional(record.TargetStream);

            if (existingByCode.TryGetValue(code, out StudentOrientation? existing))
            {
                if (existing.DecisionStatus == OrientationDecisionStatus.Approved)
                {
                    rejected++;
                    skipReasons.Add($"row {index + 1}: ORIENTATION_DECISION_APPROVED ({code})");
                    continue;
                }

                bool same = string.Equals(existing.OriginStream, origin, StringComparison.Ordinal)
                    && string.Equals(existing.AssignedStream, target, StringComparison.Ordinal)
                    && existing.Average == record.Average
                    && existing.RankNum == record.Rank;

                if (same)
                {
                    unchanged++;
                    continue;
                }

                existing.OriginStream = origin;
                existing.AssignedStream = target;
                existing.Average = record.Average;
                existing.RankNum = record.Rank;
                if (existing.DecisionStatus == OrientationDecisionStatus.NoRequest && target is not null)
                {
                    existing.DecisionStatus = OrientationDecisionStatus.UnderReview;
                }

                updated++;
            }
            else
            {
                var entity = new StudentOrientation
                {
                    StudentId = student.Id,
                    StudentCode = student.Code,
                    FullName = student.FullName,
                    Gender = student.Gender,
                    Section = student.Section,
                    Level = student.Level,
                    OriginStream = origin,
                    AssignedStream = target,
                    DecisionStatus = target is not null
                        ? OrientationDecisionStatus.UnderReview
                        : OrientationDecisionStatus.NoRequest,
                    Average = record.Average,
                    RankNum = record.Rank,
                    SchoolYear = year,
                    CycleCode = student.CycleCode,
                };
                db.Set<StudentOrientation>().Add(entity);
                existingByCode[code] = entity;
                inserted++;
            }
        }

        if (inserted > 0 || updated > 0)
        {
            using (AuditSaveChangesInterceptor.WithReason("استيراد/تحديث سجلات التوجيه"))
            {
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
            }
        }

        return new OrientationImportResult(
            true,
            null,
            inserted,
            updated,
            unchanged,
            rejected + validation.Rejected,
            skipReasons.Take(OrientationErrors.MaxSkipReasons).ToList());
    }

    public async Task<int> ClearYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        string year = (schoolYear ?? string.Empty).Trim();
        AccessPolicy.Require(RequireActorForCycle(cycleCode), Capability.OrientationWrite);
        using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;

        IQueryable<StudentOrientation> query = db.Set<StudentOrientation>()
            .Where(o => o.SchoolYear == year && o.CycleCode == cycleCode);

        List<StudentOrientation> rows = await query.ToListAsync(ct).ConfigureAwait(false);

        if (rows.Count == 0)
        {
            return 0;
        }

        db.Set<StudentOrientation>().RemoveRange(rows);
        using (AuditSaveChangesInterceptor.WithReason("مسح سجلات التوجيه للسنة"))
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        return rows.Count;
    }

    public async Task<bool> DeleteAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        string code = (studentCode ?? string.Empty).Trim();
        string year = (schoolYear ?? string.Empty).Trim();
        AccessPolicy.Require(RequireActorForCycle(cycleCode), Capability.OrientationWrite);
        using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;

        IQueryable<StudentOrientation> query = db.Set<StudentOrientation>()
            .Where(o => o.StudentCode == code && o.SchoolYear == year && o.CycleCode == cycleCode);

        StudentOrientation? row = await query.SingleOrDefaultAsync(ct).ConfigureAwait(false);

        if (row is null)
        {
            return false;
        }

        db.Set<StudentOrientation>().Remove(row);
        using (AuditSaveChangesInterceptor.WithReason("حذف سجل التوجيه"))
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        return true;
    }

    public async Task<OrientationRepositorySnapshot> LoadWorkspaceAsync(
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default)
    {
        string year = schoolYear.Trim();
        string cycle = cycleCode.Trim();

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;

        string currentSchoolName = (await db.SchoolIdentity
            .AsNoTracking()
            .Where(x => x.Key == SchoolIdentityKeys.SchoolName)
            .Select(x => x.Value)
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false))?.Trim() ?? string.Empty;

        List<Student> yearStudents = await db.Students
            .AsNoTracking()
            .Where(s => s.SchoolYear == year)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        Dictionary<string, OrientationStudentIndexEntry> yearStudentIndex = new(StringComparer.OrdinalIgnoreCase);
        foreach (Student s in yearStudents)
        {
            yearStudentIndex.TryAdd(
                s.Code,
                new OrientationStudentIndexEntry(s.Id, s.Code, s.FullName, s.Section, s.Level, s.CycleCode));
        }

        List<Student> cycleStudents = yearStudents
            .Where(s => string.Equals(s.CycleCode, cycle, StringComparison.OrdinalIgnoreCase)
                && s.Status == StudentStatus.Active)
            .OrderBy(s => s.Section, StringComparer.Create(CultureInfo.GetCultureInfo("ar-MA"), ignoreCase: true))
            .ThenBy(s => s.FullName, StringComparer.Create(CultureInfo.GetCultureInfo("ar-MA"), ignoreCase: true))
            .ThenBy(s => s.Code, StringComparer.OrdinalIgnoreCase)
            .ToList();

        Dictionary<string, StudentOrientation> orientationByCode = (await db.Set<StudentOrientation>()
            .AsNoTracking()
            .Where(o => o.SchoolYear == year && o.CycleCode == cycle)
            .ToListAsync(ct)
            .ConfigureAwait(false))
            .ToDictionary(o => o.StudentCode, StringComparer.OrdinalIgnoreCase);

        List<OrientationStreamOption> streamOptions = await db.StreamMasters
            .AsNoTracking()
            .Where(s => s.IsActive && !s.IsWildcard)
            .OrderBy(s => s.CycleCode)
            .ThenBy(s => s.LabelAr)
            .Select(s => new OrientationStreamOption(s.StreamCode, s.LabelAr, s.CycleCode))
            .ToListAsync(ct)
            .ConfigureAwait(false);

        List<string> catalogSections = await db.Sections
            .AsNoTracking()
            .Where(s => s.SchoolYear == year && s.CycleCode == cycle && s.IsActive)
            .Select(s => s.RawName)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        HashSet<string> sectionSet = new(StringComparer.OrdinalIgnoreCase);
        foreach (string sec in catalogSections)
        {
            if (!string.IsNullOrWhiteSpace(sec))
            {
                sectionSet.Add(sec.Trim());
            }
        }

        HashSet<string> institutionSet = new(StringComparer.OrdinalIgnoreCase);
        if (currentSchoolName.Length > 0)
        {
            institutionSet.Add(currentSchoolName);
        }

        List<OrientationCaseDto> cases = new(cycleStudents.Count);
        foreach (Student student in cycleStudents)
        {
            if (!string.IsNullOrWhiteSpace(student.Section))
            {
                sectionSet.Add(student.Section.Trim());
            }

            if (!string.IsNullOrWhiteSpace(student.SchoolName))
            {
                institutionSet.Add(student.SchoolName.Trim());
            }

            orientationByCode.TryGetValue(student.Code, out StudentOrientation? row);
            if (row is not null)
            {
                AddIfNotBlank(institutionSet, row.Choice1Institution);
                AddIfNotBlank(institutionSet, row.Choice2Institution);
                AddIfNotBlank(institutionSet, row.Choice3Institution);
                AddIfNotBlank(institutionSet, row.ReceivingInstitution);
            }

            cases.Add(MapToCaseDto(student, row, currentSchoolName));
        }

        List<string> sectionOptions = sectionSet
            .OrderBy(s => s, StringComparer.Create(CultureInfo.GetCultureInfo("ar-MA"), ignoreCase: true))
            .ToList();

        List<string> institutionOptions = institutionSet
            .OrderBy(i => string.Equals(i, currentSchoolName, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(i => i, StringComparer.Create(CultureInfo.GetCultureInfo("ar-MA"), ignoreCase: true))
            .ToList();

        return new OrientationRepositorySnapshot(
            year,
            cycle,
            currentSchoolName,
            cases,
            streamOptions,
            sectionOptions,
            institutionOptions,
            yearStudentIndex);
    }

    public async Task<OrientationOperationOutcome> SaveChoicesAsync(
        string schoolYear,
        string cycleCode,
        SaveOrientationChoicesRequest request,
        string actorName,
        CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;

        string currentSchoolName = await GetCurrentSchoolNameAsync(db, ct).ConfigureAwait(false);
        Student? student = await db.Students
            .AsNoTracking()
            .SingleOrDefaultAsync(s => s.Code == request.StudentCode && s.SchoolYear == schoolYear, ct)
            .ConfigureAwait(false);

        if (student is null)
        {
            return new OrientationOperationOutcome(
                false, OrientationWorkflowErrorCodes.StudentNotFound, "التلميذ غير مسجل في هذه السنة الدراسية.");
        }

        if (!string.Equals(student.CycleCode, cycleCode, StringComparison.OrdinalIgnoreCase))
        {
            return new OrientationOperationOutcome(
                false, OrientationWorkflowErrorCodes.ForeignCycle, "التلميذ ينتمي إلى سلك تعليمي آخر.");
        }

        StudentOrientation? existing = await db.Set<StudentOrientation>()
            .SingleOrDefaultAsync(o => o.StudentCode == student.Code && o.SchoolYear == schoolYear, ct)
            .ConfigureAwait(false);

        if (existing is not null && !string.Equals(existing.CycleCode, cycleCode, StringComparison.OrdinalIgnoreCase))
        {
            return new OrientationOperationOutcome(
                false, OrientationWorkflowErrorCodes.ForeignCycle, "سجل التوجيه ينتمي إلى سلك تعليمي آخر.");
        }

        if (existing is not null && existing.DecisionStatus == OrientationDecisionStatus.Approved)
        {
            return new OrientationOperationOutcome(
                false,
                OrientationWorkflowErrorCodes.ApprovedProtected,
                "لا يمكن تعديل رغبات تلميذ تم اعتماد قرار توجيهه قبل إعادة فتح القرار للمراجعة.");
        }

        if (existing is not null && request.ExpectedUpdatedAt.HasValue)
        {
            db.Entry(existing).Property(e => e.UpdatedAt).OriginalValue = request.ExpectedUpdatedAt.Value;
        }
        else if (existing is null && request.ExpectedUpdatedAt.HasValue)
        {
            return new OrientationOperationOutcome(
                false, OrientationWorkflowErrorCodes.ConcurrencyConflict, "تم تعديل السجل في جلسة أخرى؛ يرجى التحديث والمحاولة مجدداً.");
        }

        string resolvedOrigin = StudentOrientation.NormalizeOptional(request.OriginStream)
            ?? existing?.OriginStream
            ?? ResolveDefaultOriginStream(student);

        StudentOrientation entity;
        if (existing is null)
        {
            entity = new StudentOrientation
            {
                StudentId = student.Id,
                StudentCode = student.Code,
                SchoolYear = schoolYear,
                CycleCode = cycleCode,
            };
            db.Set<StudentOrientation>().Add(entity);
        }
        else
        {
            entity = existing;
        }

        entity.FullName = student.FullName;
        entity.Gender = student.Gender;
        entity.Section = student.Section;
        entity.Level = student.Level;
        entity.OriginStream = resolvedOrigin;
        entity.SetRankedChoices(request.Choices);
        entity.DecisionStatus = OrientationDecisionStatus.UnderReview;
        if (request.Average.HasValue)
        {
            entity.Average = request.Average;
        }

        if (request.RankNum.HasValue)
        {
            entity.RankNum = request.RankNum;
        }

        if (request.Notes is not null)
        {
            entity.Notes = StudentOrientation.NormalizeOptional(request.Notes);
        }

        try
        {
            using (AuditSaveChangesInterceptor.WithReason($"حفظ رغبات التوجيه ({actorName})"))
            {
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
            }
        }
        catch (DbUpdateConcurrencyException)
        {
            db.Entry(entity).State = EntityState.Detached;
            return new OrientationOperationOutcome(
                false, OrientationWorkflowErrorCodes.ConcurrencyConflict, "تعارض تحديث متزامن؛ أعد تحميل البيانات.");
        }
        catch (DbUpdateException ex) when (DbFailureClassifier.ClassifyChain(ex) is DbFailure.Duplicate or DbFailure.ConcurrentChange)
        {
            db.Entry(entity).State = EntityState.Detached;
            return new OrientationOperationOutcome(
                false, OrientationWorkflowErrorCodes.ConcurrencyConflict, "تعارض حفظ متزامن؛ أعد تحميل البيانات.");
        }

        return new OrientationOperationOutcome(
            true, null, "تم حفظ رغبات التوجيه بنجاح.", MapToCaseDto(student, entity, currentSchoolName));
    }

    public async Task<OrientationOperationOutcome> ApproveDecisionAsync(
        string schoolYear,
        string cycleCode,
        ApproveOrientationDecisionRequest request,
        long actorUserId,
        string actorName,
        DateTime approvedAtUtc,
        CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;

        string currentSchoolName = await GetCurrentSchoolNameAsync(db, ct).ConfigureAwait(false);
        Student? student = await db.Students
            .AsNoTracking()
            .SingleOrDefaultAsync(s => s.Code == request.StudentCode && s.SchoolYear == schoolYear, ct)
            .ConfigureAwait(false);

        if (student is null)
        {
            return new OrientationOperationOutcome(
                false, OrientationWorkflowErrorCodes.StudentNotFound, "التلميذ غير مسجل في هذه السنة الدراسية.");
        }

        if (!string.Equals(student.CycleCode, cycleCode, StringComparison.OrdinalIgnoreCase))
        {
            return new OrientationOperationOutcome(
                false, OrientationWorkflowErrorCodes.ForeignCycle, "التلميذ ينتمي إلى سلك تعليمي آخر.");
        }

        StudentOrientation? existing = await db.Set<StudentOrientation>()
            .SingleOrDefaultAsync(o => o.StudentCode == student.Code && o.SchoolYear == schoolYear, ct)
            .ConfigureAwait(false);

        if (existing is not null && !string.Equals(existing.CycleCode, cycleCode, StringComparison.OrdinalIgnoreCase))
        {
            return new OrientationOperationOutcome(
                false, OrientationWorkflowErrorCodes.ForeignCycle, "سجل التوجيه ينتمي إلى سلك تعليمي آخر.");
        }

        if (existing is not null && existing.DecisionStatus == OrientationDecisionStatus.Approved)
        {
            return new OrientationOperationOutcome(
                false,
                OrientationWorkflowErrorCodes.ApprovedProtected,
                "القرار معتمد مسبقاً ومحمّي من التعديل؛ يرجى إعادة فتحه للمراجعة أولاً مع تدوين السبب.");
        }

        bool differs = StudentOrientation.DiffersFromChoice1(
            existing?.Choice1,
            existing?.Choice1Institution,
            request.AssignedStream,
            request.ReceivingInstitution);

        if (differs && string.IsNullOrWhiteSpace(request.DeviationReason))
        {
            return new OrientationOperationOutcome(
                false,
                OrientationWorkflowErrorCodes.DeviationReasonRequired,
                "يختلف القرار النهائي عن الرغبة الأولى أو مؤسستها؛ يرجى إدخال سبب الاختلاف.");
        }

        if (existing is not null && request.ExpectedUpdatedAt.HasValue)
        {
            db.Entry(existing).Property(e => e.UpdatedAt).OriginalValue = request.ExpectedUpdatedAt.Value;
        }
        else if (existing is null && request.ExpectedUpdatedAt.HasValue)
        {
            return new OrientationOperationOutcome(
                false, OrientationWorkflowErrorCodes.ConcurrencyConflict, "تم تعديل السجل في جلسة أخرى؛ يرجى التحديث والمحاولة مجدداً.");
        }

        StudentOrientation entity;
        if (existing is null)
        {
            entity = new StudentOrientation
            {
                StudentId = student.Id,
                StudentCode = student.Code,
                SchoolYear = schoolYear,
                CycleCode = cycleCode,
                OriginStream = ResolveDefaultOriginStream(student),
            };
            db.Set<StudentOrientation>().Add(entity);
        }
        else
        {
            entity = existing;
        }

        entity.FullName = student.FullName;
        entity.Gender = student.Gender;
        entity.Section = student.Section;
        entity.Level = student.Level;
        if (string.IsNullOrWhiteSpace(entity.OriginStream))
        {
            entity.OriginStream = ResolveDefaultOriginStream(student);
        }

        entity.AssignedStream = request.AssignedStream;
        entity.ReceivingInstitution = request.ReceivingInstitution;
        entity.DeviationReason = differs ? StudentOrientation.NormalizeOptional(request.DeviationReason) : StudentOrientation.NormalizeOptional(request.DeviationReason);
        if (request.Notes is not null)
        {
            entity.Notes = StudentOrientation.NormalizeOptional(request.Notes);
        }

        entity.DecisionStatus = OrientationDecisionStatus.Approved;
        entity.ApprovedByUserId = actorUserId;
        entity.ApprovedByName = actorName;
        entity.ApprovedAtUtc = approvedAtUtc;

        string auditReason = differs
            ? $"اعتماد قرار التوجيه (سبب الاختلاف: {entity.DeviationReason})"
            : "اعتماد قرار التوجيه";

        try
        {
            using (AuditSaveChangesInterceptor.WithReason(auditReason))
            {
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
            }
        }
        catch (DbUpdateConcurrencyException)
        {
            db.Entry(entity).State = EntityState.Detached;
            return new OrientationOperationOutcome(
                false, OrientationWorkflowErrorCodes.ConcurrencyConflict, "تعارض تحديث متزامن؛ أعد تحميل البيانات.");
        }
        catch (DbUpdateException ex) when (DbFailureClassifier.ClassifyChain(ex) is DbFailure.Duplicate or DbFailure.ConcurrentChange)
        {
            db.Entry(entity).State = EntityState.Detached;
            return new OrientationOperationOutcome(
                false, OrientationWorkflowErrorCodes.ConcurrencyConflict, "تعارض حفظ متزامن؛ أعد تحميل البيانات.");
        }

        return new OrientationOperationOutcome(
            true, null, "تم اعتماد قرار التوجيه بنجاح.", MapToCaseDto(student, entity, currentSchoolName));
    }

    public async Task<OrientationOperationOutcome> ReopenDecisionAsync(
        string schoolYear,
        string cycleCode,
        ReopenOrientationDecisionRequest request,
        long actorUserId,
        string actorName,
        CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;

        string currentSchoolName = await GetCurrentSchoolNameAsync(db, ct).ConfigureAwait(false);
        Student? student = await db.Students
            .AsNoTracking()
            .SingleOrDefaultAsync(s => s.Code == request.StudentCode && s.SchoolYear == schoolYear && s.CycleCode == cycleCode, ct)
            .ConfigureAwait(false);

        if (student is null)
        {
            return new OrientationOperationOutcome(
                false, OrientationWorkflowErrorCodes.StudentNotFound, "التلميذ غير مسجل في هذه السنة والسلك.");
        }

        StudentOrientation? existing = await db.Set<StudentOrientation>()
            .SingleOrDefaultAsync(o => o.StudentCode == student.Code && o.SchoolYear == schoolYear && o.CycleCode == cycleCode, ct)
            .ConfigureAwait(false);

        if (existing is null || existing.DecisionStatus != OrientationDecisionStatus.Approved)
        {
            return new OrientationOperationOutcome(
                false, OrientationWorkflowErrorCodes.NotApproved, "قرار التوجيه غير معتمد حالياً.");
        }

        if (request.ExpectedUpdatedAt.HasValue)
        {
            db.Entry(existing).Property(e => e.UpdatedAt).OriginalValue = request.ExpectedUpdatedAt.Value;
        }

        existing.DecisionStatus = OrientationDecisionStatus.UnderReview;
        existing.ApprovedByUserId = null;
        existing.ApprovedByName = null;
        existing.ApprovedAtUtc = null;

        try
        {
            using (AuditSaveChangesInterceptor.WithReason($"إعادة فتح قرار التوجيه ({actorName}): {request.Reason}"))
            {
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
            }
        }
        catch (DbUpdateConcurrencyException)
        {
            db.Entry(existing).State = EntityState.Detached;
            return new OrientationOperationOutcome(
                false, OrientationWorkflowErrorCodes.ConcurrencyConflict, "تعارض تحديث متزامن؛ أعد تحميل البيانات.");
        }

        return new OrientationOperationOutcome(
            true, null, "تمت إعادة فتح قرار التوجيه للمراجعة.", MapToCaseDto(student, existing, currentSchoolName));
    }

    public async Task<OrientationBatchApplyResult> ApplyChoicesBatchAsync(
        string schoolYear,
        string cycleCode,
        IReadOnlyList<OrientationChoiceImportRow> rows,
        string actorName,
        CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;

        Dictionary<string, Student> studentsByCode = await db.Students
            .AsNoTracking()
            .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode)
            .ToDictionaryAsync(s => s.Code, StringComparer.OrdinalIgnoreCase, ct)
            .ConfigureAwait(false);

        Dictionary<string, StudentOrientation> existingByCode = await db.Set<StudentOrientation>()
            .Where(o => o.SchoolYear == schoolYear && o.CycleCode == cycleCode)
            .ToDictionaryAsync(o => o.StudentCode, StringComparer.OrdinalIgnoreCase, ct)
            .ConfigureAwait(false);

        int inserted = 0;
        int updated = 0;
        int unchanged = 0;
        int protectedSkipped = 0;
        int rejected = 0;
        List<string> skipReasons = [];

        foreach (OrientationChoiceImportRow row in rows)
        {
            ct.ThrowIfCancellationRequested();
            if (!studentsByCode.TryGetValue(row.StudentCode, out Student? student))
            {
                rejected++;
                skipReasons.Add($"row {row.RowNumber}: {OrientationWorkflowErrorCodes.StudentNotFound}");
                continue;
            }

            if (existingByCode.TryGetValue(student.Code, out StudentOrientation? existing))
            {
                if (existing.DecisionStatus == OrientationDecisionStatus.Approved)
                {
                    protectedSkipped++;
                    skipReasons.Add($"row {row.RowNumber}: {OrientationWorkflowErrorCodes.ApprovedProtected}");
                    continue;
                }

                IReadOnlyList<OrientationChoiceEntry> prevChoices = existing.GetRankedChoices();
                string? newOrigin = StudentOrientation.NormalizeOptional(row.OriginStream);
                bool sameChoices = prevChoices.Count == row.Choices.Count
                    && prevChoices.Zip(row.Choices).All(p =>
                        string.Equals(p.First.StreamCode, p.Second.StreamCode, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(p.First.TargetInstitution, p.Second.TargetInstitution, StringComparison.OrdinalIgnoreCase));
                bool sameOrigin = newOrigin is null || string.Equals(existing.OriginStream, newOrigin, StringComparison.OrdinalIgnoreCase);

                if (sameChoices && sameOrigin
                    && (!row.Average.HasValue || existing.Average == row.Average)
                    && (!row.RankNum.HasValue || existing.RankNum == row.RankNum)
                    && (row.Notes is null || string.Equals(existing.Notes, row.Notes, StringComparison.Ordinal)))
                {
                    unchanged++;
                    continue;
                }

                existing.FullName = student.FullName;
                existing.Gender = student.Gender;
                existing.Section = student.Section;
                existing.Level = student.Level;
                if (newOrigin is not null)
                {
                    existing.OriginStream = newOrigin;
                }

                existing.SetRankedChoices(row.Choices);
                existing.DecisionStatus = OrientationDecisionStatus.UnderReview;
                if (row.Average.HasValue)
                {
                    existing.Average = row.Average;
                }

                if (row.RankNum.HasValue)
                {
                    existing.RankNum = row.RankNum;
                }

                if (row.Notes is not null)
                {
                    existing.Notes = row.Notes;
                }

                updated++;
            }
            else
            {
                var entity = new StudentOrientation
                {
                    StudentId = student.Id,
                    StudentCode = student.Code,
                    FullName = student.FullName,
                    Gender = student.Gender,
                    Section = student.Section,
                    Level = student.Level,
                    OriginStream = StudentOrientation.NormalizeOptional(row.OriginStream) ?? ResolveDefaultOriginStream(student),
                    DecisionStatus = OrientationDecisionStatus.UnderReview,
                    Average = row.Average,
                    RankNum = row.RankNum,
                    Notes = row.Notes,
                    SchoolYear = schoolYear,
                    CycleCode = cycleCode,
                };
                entity.SetRankedChoices(row.Choices);
                db.Set<StudentOrientation>().Add(entity);
                existingByCode[student.Code] = entity;
                inserted++;
            }
        }

        if (inserted > 0 || updated > 0)
        {
            using (AuditSaveChangesInterceptor.WithReason($"تطبيق دفعة رغبات التوجيه ({actorName})"))
            {
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
            }
        }

        return new OrientationBatchApplyResult(
            true,
            null,
            inserted,
            updated,
            unchanged,
            protectedSkipped,
            rejected,
            skipReasons.Take(OrientationErrors.MaxSkipReasons).ToList());
    }

    private ActorContext RequireActorForCycle(string cycleCode)
    {
        ActorContext actor = _actorProvider?.Current
            ?? throw new AuthorizationException(AuthorizationErrorCodes.AuthRequired, string.Empty);
        if (!string.Equals(AccessPolicy.RequireCycle(actor), cycleCode, StringComparison.Ordinal))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, string.Empty);
        }

        return actor;
    }

    private static async Task<string> GetCurrentSchoolNameAsync(Pencil2DbContext db, CancellationToken ct) =>
        (await db.SchoolIdentity
            .AsNoTracking()
            .Where(x => x.Key == SchoolIdentityKeys.SchoolName)
            .Select(x => x.Value)
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false))?.Trim() ?? string.Empty;

    private static string ResolveDefaultOriginStream(Student student) =>
        BranchDetection.DetectBranch(student.Section)
        ?? StudentOrientation.NormalizeOptional(student.Level)
        ?? StudentOrientation.NormalizeOptional(student.Section)
        ?? string.Empty;

    private static void AddIfNotBlank(HashSet<string> set, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            set.Add(value.Trim());
        }
    }

    private static OrientationCaseDto MapToCaseDto(
        Student student,
        StudentOrientation? row,
        string currentSchoolName)
    {
        if (row is null)
        {
            return new OrientationCaseDto(
                student.Id,
                student.Code,
                student.FullName,
                student.Gender,
                student.Section,
                student.Level,
                student.SchoolName,
                OrientationId: null,
                student.SchoolYear,
                student.CycleCode,
                ResolveDefaultOriginStream(student),
                RankedChoices: [],
                Choice1: null,
                Choice1Institution: null,
                Choice2: null,
                Choice2Institution: null,
                Choice3: null,
                Choice3Institution: null,
                AssignedStream: null,
                ReceivingInstitution: null,
                OrientationDecisionStatus.NoRequest,
                DeviationReason: null,
                DiffersFromChoices: false,
                IsTransferred: false,
                Average: null,
                RankNum: null,
                Notes: null,
                ApprovedByUserId: null,
                ApprovedByName: null,
                ApprovedAtUtc: null,
                UpdatedAt: null);
        }

        IReadOnlyList<OrientationChoiceEntry> ranked = row.GetRankedChoices();
        bool differs = row.DiffersFromChoice1();
        bool isTransferred = OrientationService.IsExternalTransfer(
            row.DecisionStatus,
            row.ReceivingInstitution,
            currentSchoolName);

        return new OrientationCaseDto(
            student.Id,
            student.Code,
            student.FullName,
            student.Gender,
            student.Section,
            student.Level,
            student.SchoolName,
            row.Id,
            row.SchoolYear,
            row.CycleCode ?? student.CycleCode,
            row.OriginStream,
            ranked,
            row.Choice1,
            row.Choice1Institution,
            row.Choice2,
            row.Choice2Institution,
            row.Choice3,
            row.Choice3Institution,
            row.AssignedStream,
            row.ReceivingInstitution,
            row.DecisionStatus,
            row.DeviationReason,
            differs,
            isTransferred,
            row.Average,
            row.RankNum,
            row.Notes,
            row.ApprovedByUserId,
            row.ApprovedByName,
            row.ApprovedAtUtc,
            row.UpdatedAt);
    }
}
