using System.Globalization;
using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Application.StageRules;
using Pencil2.Domain.Common;
using Pencil2.Domain.Councils;
using Pencil2.Domain.Grading;

namespace Pencil2.Application.Councils;

public sealed class ClassCouncilService
{
    public const string DefaultSuggestionUnavailableText =
        "غير متوفر — يتطلب تثبيت قاموس قرارات المؤسسة";
    public const string RevisionStaleInputsErrorCode = "REVISION_STALE_INPUTS";

    private readonly IClassResultsCalculationService _results;
    private readonly IClassCouncilRepository _repository;
    private readonly IActorProvider _actor;
    private readonly IAcademicWriteGuard _guard;
    private readonly TimeProvider _clock;

    public ClassCouncilService(
        IClassResultsCalculationService results,
        IClassCouncilRepository repository,
        IActorProvider actor,
        IAcademicWriteGuard? guard = null,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(results);
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(actor);
        _results = results;
        _repository = repository;
        _actor = actor;
        _clock = clock ?? TimeProvider.System;
        _guard = guard ?? new AcademicWriteGuard(actor, () => new PermissiveCalendarSnapshot(), _clock);
    }

    [ReadOnlyOperation]
    public async Task<ClassCouncilLoadResult> LoadSectionCouncilAsync(
        string schoolYear,
        string termCode,
        string? sectionCode = null,
        DateOnly? referenceDate = null,
        string? referenceDateText = null,
        CancellationToken ct = default)
    {
        ActorContext actor = _actor.Current;
        AccessPolicy.Require(actor, Capability.PageView("class-council"));
        string cycleCode = AccessPolicy.RequireCycle(actor);

        if (!ClassCouncilTermCodes.IsValid(termCode))
        {
            throw new BusinessRuleException("الدورة الدراسية غير صالحة.", "INVALID_TERM");
        }

        ClassCohortResultsOutput cohort = await _results.ComputeCohortCouncilResultsAsync(
            new ClassCohortResultsQuery(
                schoolYear,
                cycleCode,
                termCode,
                sectionCode,
                referenceDate,
                referenceDateText),
            ct).ConfigureAwait(false);

        if (cohort.IsInvalidReferenceDate)
        {
            return new ClassCouncilLoadResult(
                SchoolYear: schoolYear,
                CycleCode: cycleCode,
                TermCode: termCode,
                SectionCode: sectionCode,
                ReferenceDateLabel: "تاريخ غير صالح",
                IsInvalidReferenceDate: true,
                IsHistoricalDefault: false,
                RulesAvailable: false,
                PolicyAvailable: false,
                RuleSetId: null,
                RuleRevision: null,
                ReferenceDate: null,
                ReferenceDateSource: null,
                Rows: [],
                Summary: EmptySummary());
        }

        IReadOnlyList<ClassCouncilDecision> allTermDecisions = await _repository.ListByScopeAsync(
            schoolYear,
            cycleCode,
            termCode,
            sectionCode,
            includeSuperseded: true,
            ct).ConfigureAwait(false);

        Dictionary<string, List<ClassCouncilDecision>> decisionsByStudent = allTermDecisions
            .GroupBy(d => d.StudentCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => g.OrderByDescending(x => x.Revision).ToList(),
                StringComparer.OrdinalIgnoreCase);

        Dictionary<string, IReadOnlyList<ClassCouncilHistoryEntry>> historyByStudent =
            new(StringComparer.OrdinalIgnoreCase);

        if (termCode == ClassCouncilTermCodes.Term2 && cohort.Rows.Count > 0)
        {
            string[] codes = cohort.Rows
                .Select(r => r.Student.StudentCode)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            var enrollments = await _repository.ListEnrollmentsForStudentsAsync(codes, cycleCode, ct).ConfigureAwait(false);
            var priorDecisions = await _repository.ListHistoryForStudentsAsync(codes, cycleCode, ct).ConfigureAwait(false);

            var decisionLookup = priorDecisions
                .Where(d => d.IsCurrent && d.Status == ClassCouncilDecisionStatus.Approved && d.TermCode == ClassCouncilTermCodes.Term2)
                .GroupBy(d => $"{d.StudentCode}||{d.SchoolYear}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            foreach (IGrouping<string, Domain.Students.Student> group in enrollments
                .GroupBy(e => e.Code, StringComparer.OrdinalIgnoreCase))
            {
                List<ClassCouncilHistoryEntry> entries = group
                    .Where(e => !string.Equals(e.SchoolYear, schoolYear, StringComparison.Ordinal))
                    .OrderByDescending(e => e.SchoolYear, StringComparer.Ordinal)
                    .Select(e =>
                    {
                        decisionLookup.TryGetValue($"{e.Code}||{e.SchoolYear}", out ClassCouncilDecision? dec);
                        return new ClassCouncilHistoryEntry(
                            e.SchoolYear,
                            e.Section,
                            e.Level,
                            dec?.GeneralAverage,
                            dec?.DecisionLabel,
                            dec?.Status);
                    })
                    .ToList();
                historyByStudent[group.Key] = entries;
            }
        }

        List<ClassCouncilStudentRowDto> rows = new(cohort.Rows.Count);
        foreach (ComputedCohortStudentResult computed in cohort.Rows)
        {
            string code = computed.Student.StudentCode;
            decisionsByStudent.TryGetValue(code, out List<ClassCouncilDecision>? studentDecisions);
            ClassCouncilDecision? current = studentDecisions?.FirstOrDefault(d => d.IsCurrent)
                ?? studentDecisions?.FirstOrDefault();

            IReadOnlyList<ClassCouncilHistoryEntry> history =
                historyByStudent.TryGetValue(code, out IReadOnlyList<ClassCouncilHistoryEntry>? hist)
                    ? hist
                    : Array.Empty<ClassCouncilHistoryEntry>();

            IReadOnlyList<ClassCouncilInputDiffItem> diffs = Array.Empty<ClassCouncilInputDiffItem>();
            bool hasStaleInputs = false;
            if (current is not null && !MatchesPersistedSnapshot(current, computed))
            {
                hasStaleInputs = true;
                diffs = BuildInputDiffs(current, computed, cohort);
            }

            List<ClassCouncilRevisionDto> revisionHistory = studentDecisions is null
                ? []
                : studentDecisions.Select(d => new ClassCouncilRevisionDto(
                    d.Id,
                    d.Revision,
                    d.Status,
                    d.DecisionLabel,
                    d.DecisionCode,
                    d.IsOverride,
                    d.OverrideReason,
                    d.RevisionReason,
                    d.ApprovedByName,
                    d.ApprovedAt,
                    d.UpdatedAt)).ToList();

            rows.Add(new ClassCouncilStudentRowDto(
                StudentId: computed.Student.StudentId,
                StudentCode: code,
                StudentName: computed.Student.StudentName,
                SectionCode: computed.Student.Section ?? string.Empty,
                LevelCode: computed.Student.LevelCode,
                Term1Average: computed.Student.Term1Average,
                Term2Average: computed.Student.Term2Average,
                GeneralAverage: computed.Student.GeneralAverage,
                Term1Text: computed.Student.Term1Text,
                Term2Text: computed.Student.Term2Text,
                GeneralText: computed.Student.GeneralText,
                ClassRank: computed.ClassRank,
                ClassCohortSize: computed.ClassCohortSize,
                IsClassTie: computed.IsClassTie,
                LevelRank: computed.LevelRank,
                LevelCohortSize: computed.LevelCohortSize,
                IsLevelTie: computed.IsLevelTie,
                Mention: computed.Student.Mention,
                Comment: computed.Student.Comment,
                PassingText: computed.Student.PassingText,
                IsProvisional: termCode == ClassCouncilTermCodes.Term2
                    && (computed.Term1Incomplete || computed.Term2Incomplete),
                IsIncomplete: computed.Student.IsIncomplete,
                HasGrades: computed.Student.HasGrades,
                IsEligibleForOfficialDecision: computed.IsEligibleForOfficialDecision,
                IneligibilityReason: computed.IneligibilityReason,
                MissingReasons: computed.TermMissingReasons,
                History: history,
                LiveInputSnapshotHash: computed.TermInputSnapshotHash,
                DecisionId: current?.Id,
                Revision: current?.Revision ?? 1,
                DecisionState: current?.Status ?? "pending",
                SuggestedDecisionCode: current?.SuggestedDecisionCode,
                SuggestedDecisionLabel: current?.SuggestedDecisionLabel ?? DefaultSuggestionUnavailableText,
                DecisionCode: current?.DecisionCode,
                DecisionLabel: current?.DecisionLabel,
                IsOverride: current?.IsOverride ?? false,
                OverrideReason: current?.OverrideReason,
                CouncilNote: current?.CouncilNote,
                ReviewedByName: current?.ReviewedByName,
                ReviewedAt: current?.ReviewedAt,
                ApprovedByName: current?.ApprovedByName,
                ApprovedAt: current?.ApprovedAt,
                RevisionReason: current?.RevisionReason,
                HasStaleInputs: hasStaleInputs,
                InputDiffs: diffs,
                RevisionHistory: revisionHistory));
        }

        ClassCouncilSectionSummaryDto summary = BuildSummary(rows);

        return new ClassCouncilLoadResult(
            SchoolYear: schoolYear,
            CycleCode: cycleCode,
            TermCode: termCode,
            SectionCode: sectionCode,
            ReferenceDateLabel: cohort.ReferenceDateLabel,
            IsInvalidReferenceDate: false,
            IsHistoricalDefault: cohort.ReferenceDateSelection?.IsHistoricalDefault == true,
            RulesAvailable: cohort.RulesAvailable,
            PolicyAvailable: cohort.PolicyAvailable,
            RuleSetId: cohort.RuleSet?.RuleSet?.Id,
            RuleRevision: cohort.RuleSet?.RuleSet?.Revision,
            ReferenceDate: cohort.ReferenceDateSelection?.Date,
            ReferenceDateSource: cohort.ReferenceDateSelection?.SourceKind,
            Rows: rows,
            Summary: summary);
    }

    public async Task<ClassCouncilDecision> SaveDraftReviewAsync(
        SaveClassCouncilReviewRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!ClassCouncilTermCodes.IsValid(request.TermCode))
        {
            throw new BusinessRuleException("الدورة الدراسية غير صالحة.", "INVALID_TERM");
        }

        if (string.IsNullOrWhiteSpace(request.SectionCode))
        {
            throw new BusinessRuleException("يرجى تحديد القسم.", "SECTION_REQUIRED");
        }

        if (string.IsNullOrWhiteSpace(request.DecisionLabel))
        {
            throw new BusinessRuleException("يرجى إدخال قرار مجلس القسم.", "DECISION_REQUIRED");
        }

        string cycleCode = _guard.Require(new AcademicWriteIntent(
            Capability.ClassCouncilReview,
            request.SchoolYear,
            Section: request.SectionCode,
            TermCode: request.TermCode));

        ClassCouncilLoadResult loaded = await LoadSectionCouncilAsync(
            request.SchoolYear,
            request.TermCode,
            request.SectionCode,
            request.ReferenceDate,
            request.ReferenceDateText,
            ct).ConfigureAwait(false);

        if (loaded.IsInvalidReferenceDate)
        {
            throw new BusinessRuleException("تاريخ الحساب المرجعي غير صالح.", "INVALID_REFERENCE_DATE");
        }

        ClassCouncilStudentRowDto? student = loaded.Rows.FirstOrDefault(r =>
            string.Equals(r.StudentCode, request.StudentCode, StringComparison.OrdinalIgnoreCase));
        if (student is null)
        {
            throw new BusinessRuleException("التلميذ غير موجود في لائحة القسم المحددة.", "STUDENT_NOT_FOUND");
        }

        ClassCouncilDecision? existing = await _repository.GetCurrentAsync(
            request.SchoolYear,
            cycleCode,
            request.TermCode,
            student.StudentCode,
            ct).ConfigureAwait(false);

        if (existing is not null && existing.Status == ClassCouncilDecisionStatus.Approved)
        {
            throw new BusinessRuleException(
                "لا يمكن تعديل قرار مجلس القسم بعد اعتماده؛ استخدم إجراء المراجعة الموثقة.",
                "CLASS_COUNCIL_ALREADY_APPROVED");
        }

        string trimmedDecision = request.DecisionLabel.Trim();
        string? trimmedCode = string.IsNullOrWhiteSpace(request.DecisionCode) ? null : request.DecisionCode.Trim();
        string? suggested = existing?.SuggestedDecisionLabel;
        bool isOverride = !string.IsNullOrWhiteSpace(suggested)
            && !string.Equals(suggested, DefaultSuggestionUnavailableText, StringComparison.Ordinal)
            && !string.Equals(suggested, trimmedDecision, StringComparison.Ordinal);

        if (isOverride && string.IsNullOrWhiteSpace(request.OverrideReason))
        {
            throw new BusinessRuleException(
                "يجب إدخال سبب واضح عند تجاوز القرار المقترح.",
                "OVERRIDE_REASON_REQUIRED");
        }

        ActorContext actor = _actor.Current;
        DateTime now = UtcNow();
        int revision = existing?.Revision ?? 1;

        ClassCouncilSnapshotPayload snapshotPayload = BuildSnapshotPayload(
            loaded,
            student,
            revision,
            suggestedCode: existing?.SuggestedDecisionCode,
            suggestedLabel: existing?.SuggestedDecisionLabel,
            decisionCode: trimmedCode,
            decisionLabel: trimmedDecision,
            isOverride: isOverride,
            overrideReason: request.OverrideReason?.Trim(),
            councilNote: request.CouncilNote?.Trim());
        (string json, string hash) = ClassCouncilSnapshotPayload.SerializeAndHash(snapshotPayload);

        ClassCouncilDecision entity = existing ?? new ClassCouncilDecision
        {
            SchoolYear = request.SchoolYear,
            CycleCode = cycleCode,
            TermCode = request.TermCode,
            StudentId = student.StudentId is > 0 and <= int.MaxValue ? (int)student.StudentId : null,
            StudentCode = student.StudentCode,
            Revision = 1,
            IsCurrent = true,
            Status = ClassCouncilDecisionStatus.Draft,
        };

        ApplySnapshotToEntity(entity, loaded, student, snapshotPayload, json, hash);
        entity.ReviewedByUserId = actor.UserId.ToString(CultureInfo.InvariantCulture);
        entity.ReviewedByName = actor.Username;
        entity.ReviewedAt = now;

        return await _repository.UpsertDraftAsync(entity, ct).ConfigureAwait(false);
    }

    public async Task<ApproveClassCouncilResult> ApproveDecisionsAsync(
        ApproveClassCouncilRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!ClassCouncilTermCodes.IsValid(request.TermCode))
        {
            throw new BusinessRuleException("الدورة الدراسية غير صالحة.", "INVALID_TERM");
        }

        if (request.Students.Count == 0)
        {
            throw new BusinessRuleException("يرجى اختيار تلميذ واحد على الأقل للاعتماد.", "NO_STUDENTS_SELECTED");
        }

        string cycleCode = _guard.Require(new AcademicWriteIntent(
            Capability.ClassCouncilApprove,
            request.SchoolYear,
            Section: request.SectionCode,
            TermCode: request.TermCode));

        ClassCouncilLoadResult loaded = await LoadSectionCouncilAsync(
            request.SchoolYear,
            request.TermCode,
            request.SectionCode,
            request.ReferenceDate,
            request.ReferenceDateText,
            ct).ConfigureAwait(false);

        if (loaded.IsInvalidReferenceDate)
        {
            return new ApproveClassCouncilResult(false, 0, [], ["تاريخ الحساب المرجعي غير صالح."]);
        }

        if (loaded.IsHistoricalDefault)
        {
            return new ApproveClassCouncilResult(false, 0, [], ["يتطلب اعتماد السنة السابقة تحديد تاريخ حساب صريح."]);
        }

        if (!loaded.RulesAvailable || !loaded.PolicyAvailable)
        {
            return new ApproveClassCouncilResult(false, 0, [], ["قواعد الحساب غير متوفرة لهذه السنة والسلك."]);
        }

        Dictionary<string, ClassCouncilStudentRowDto> liveByCode = loaded.Rows
            .ToDictionary(r => r.StudentCode, StringComparer.OrdinalIgnoreCase);

        IReadOnlyList<ClassCouncilDecision> existingCurrent = await _repository.ListByScopeAsync(
            request.SchoolYear,
            cycleCode,
            request.TermCode,
            request.SectionCode,
            includeSuperseded: false,
            ct).ConfigureAwait(false);

        Dictionary<string, ClassCouncilDecision> existingByCode = existingCurrent
            .Where(d => d.IsCurrent)
            .ToDictionary(d => d.StudentCode, StringComparer.OrdinalIgnoreCase);

        var conflicts = new List<ClassCouncilApprovalConflict>();
        var blockedReasons = new List<string>();
        var toApprove = new List<ClassCouncilDecision>();

        ActorContext actor = _actor.Current;
        DateTime now = UtcNow();

        foreach (ApproveClassCouncilStudentInput input in request.Students)
        {
            if (!liveByCode.TryGetValue(input.StudentCode, out ClassCouncilStudentRowDto? live))
            {
                blockedReasons.Add($"التلميذ {input.StudentCode} غير موجود في القسم المحدد.");
                continue;
            }

            existingByCode.TryGetValue(live.StudentCode, out ClassCouncilDecision? existing);
            if (existing is not null && existing.Status == ClassCouncilDecisionStatus.Approved)
            {
                blockedReasons.Add($"قرار التلميذ {live.StudentName} معتمد مسبقاً؛ أنشئ مراجعة موثقة لتعديله.");
                continue;
            }

            if (!live.IsEligibleForOfficialDecision)
            {
                blockedReasons.Add($"{live.StudentName}: {live.IneligibilityReason ?? "بيانات غير مكتملة للاعتماد الرسمي."}");
                continue;
            }

            // Verify calculation inputs match the user's reviewed preview (`ExpectedInputSnapshotHash`).
            // When a Draft exists from an older input snapshot, refreshing preview lets the user review diffs
            // and approve once `ExpectedInputSnapshotHash` equals the confirmed `live.LiveInputSnapshotHash`.
            if (TryBuildFingerprintMismatchDiffs(input.ExpectedInputSnapshotHash, live, out IReadOnlyList<ClassCouncilInputDiffItem> diffs))
            {
                conflicts.Add(new ClassCouncilApprovalConflict(live.StudentCode, live.StudentName, diffs));
                continue;
            }

            string? effectiveLabel = !string.IsNullOrWhiteSpace(input.DecisionLabel)
                ? input.DecisionLabel.Trim()
                : existing?.DecisionLabel;

            if (string.IsNullOrWhiteSpace(effectiveLabel))
            {
                blockedReasons.Add($"{live.StudentName}: يرجى تسجيل القرار قبل الاعتماد.");
                continue;
            }

            string? effectiveCode = !string.IsNullOrWhiteSpace(input.DecisionCode)
                ? input.DecisionCode.Trim()
                : existing?.DecisionCode;
            string? overrideReason = !string.IsNullOrWhiteSpace(input.OverrideReason)
                ? input.OverrideReason.Trim()
                : existing?.OverrideReason;
            string? councilNote = !string.IsNullOrWhiteSpace(input.CouncilNote)
                ? input.CouncilNote.Trim()
                : existing?.CouncilNote;

            string? suggested = existing?.SuggestedDecisionLabel;
            bool isOverride = !string.IsNullOrWhiteSpace(suggested)
                && !string.Equals(suggested, DefaultSuggestionUnavailableText, StringComparison.Ordinal)
                && !string.Equals(suggested, effectiveLabel, StringComparison.Ordinal);

            if (isOverride && string.IsNullOrWhiteSpace(overrideReason))
            {
                blockedReasons.Add($"{live.StudentName}: سبب تجاوز الاقتراح مطلوب.");
                continue;
            }

            int revision = existing?.Revision ?? 1;
            ClassCouncilSnapshotPayload payload = BuildSnapshotPayload(
                loaded,
                live,
                revision,
                existing?.SuggestedDecisionCode,
                existing?.SuggestedDecisionLabel,
                effectiveCode,
                effectiveLabel,
                isOverride,
                overrideReason,
                councilNote);
            (string json, string hash) = ClassCouncilSnapshotPayload.SerializeAndHash(payload);

            ClassCouncilDecision entity = existing ?? new ClassCouncilDecision
            {
                SchoolYear = request.SchoolYear,
                CycleCode = cycleCode,
                TermCode = request.TermCode,
                StudentId = live.StudentId is > 0 and <= int.MaxValue ? (int)live.StudentId : null,
                StudentCode = live.StudentCode,
                Revision = 1,
                IsCurrent = true,
            };

            ApplySnapshotToEntity(entity, loaded, live, payload, json, hash);
            entity.Status = ClassCouncilDecisionStatus.Approved;
            entity.ReviewedByUserId ??= actor.UserId.ToString(CultureInfo.InvariantCulture);
            entity.ReviewedByName ??= actor.Username;
            entity.ReviewedAt ??= now;
            entity.ApprovedByUserId = actor.UserId.ToString(CultureInfo.InvariantCulture);
            entity.ApprovedByName = actor.Username;
            entity.ApprovedAt = now;

            toApprove.Add(entity);
        }

        if (conflicts.Count > 0 || blockedReasons.Count > 0)
        {
            return new ApproveClassCouncilResult(false, 0, conflicts, blockedReasons);
        }

        await _repository.ApproveBatchAsync(toApprove, ct).ConfigureAwait(false);
        return new ApproveClassCouncilResult(true, toApprove.Count, [], []);
    }

    public async Task<ClassCouncilDecision> CreateRevisionAsync(
        ReviseClassCouncilDecisionRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!ClassCouncilTermCodes.IsValid(request.TermCode))
        {
            throw new BusinessRuleException("الدورة الدراسية غير صالحة.", "INVALID_TERM");
        }

        if (string.IsNullOrWhiteSpace(request.RevisionReason))
        {
            throw new BusinessRuleException("يجب إدخال سبب المراجعة الموثقة.", "REVISION_REASON_REQUIRED");
        }

        if (string.IsNullOrWhiteSpace(request.DecisionLabel))
        {
            throw new BusinessRuleException("يرجى إدخال القرار المحدّث.", "DECISION_REQUIRED");
        }

        string cycleCode = _guard.Require(new AcademicWriteIntent(
            Capability.ClassCouncilApprove,
            request.SchoolYear,
            Section: request.SectionCode,
            TermCode: request.TermCode));

        ClassCouncilDecision? existing = await _repository.GetCurrentAsync(
            request.SchoolYear,
            cycleCode,
            request.TermCode,
            request.StudentCode,
            ct).ConfigureAwait(false);

        if (existing is null || existing.Status != ClassCouncilDecisionStatus.Approved)
        {
            throw new BusinessRuleException("لا يوجد قرار معتمد حالي لإنشاء مراجعة له.", "NO_APPROVED_DECISION");
        }

        ClassCouncilLoadResult loaded = await LoadSectionCouncilAsync(
            request.SchoolYear,
            request.TermCode,
            request.SectionCode,
            request.ReferenceDate,
            request.ReferenceDateText,
            ct).ConfigureAwait(false);

        if (loaded.IsInvalidReferenceDate || loaded.IsHistoricalDefault || !loaded.RulesAvailable || !loaded.PolicyAvailable)
        {
            throw new BusinessRuleException("تعذر التحقق من قواعد الحساب أو التاريخ المرجعي للمراجعة.", "REVISION_CALCULATION_BLOCKED");
        }

        ClassCouncilStudentRowDto? live = loaded.Rows.FirstOrDefault(r =>
            string.Equals(r.StudentCode, request.StudentCode, StringComparison.OrdinalIgnoreCase));
        if (live is null || !live.IsEligibleForOfficialDecision)
        {
            throw new BusinessRuleException(
                live?.IneligibilityReason ?? "بيانات التلميذ غير مكتملة لاعتماد المراجعة.",
                "REVISION_INELIGIBLE");
        }

        if (TryBuildFingerprintMismatchDiffs(request.ExpectedInputSnapshotHash, live, out IReadOnlyList<ClassCouncilInputDiffItem> diffs))
        {
            string diffDetail = string.Join(
                "، ",
                diffs.Select(d => $"{d.FieldLabel}: ({d.SavedValue} ← {d.CurrentValue})"));
            throw new BusinessRuleException(
                $"تغيرت نتائج الحساب أو الترتيب للتلميذ(ة) {live.StudentName} منذ المعاينة ({diffDetail}). تم تحديث المعاينة؛ راجع الفروق قبل إعادة المراجعة.",
                RevisionStaleInputsErrorCode);
        }

        string trimmedDecision = request.DecisionLabel.Trim();
        string? trimmedCode = string.IsNullOrWhiteSpace(request.DecisionCode) ? null : request.DecisionCode.Trim();
        string? overrideReason = string.IsNullOrWhiteSpace(request.OverrideReason) ? null : request.OverrideReason.Trim();

        bool differsFromPrevious = !string.Equals(existing.DecisionLabel, trimmedDecision, StringComparison.Ordinal);
        if (differsFromPrevious && string.IsNullOrWhiteSpace(overrideReason))
        {
            overrideReason = request.RevisionReason.Trim();
        }

        ActorContext actor = _actor.Current;
        DateTime now = UtcNow();
        int nextRevision = existing.Revision + 1;

        ClassCouncilSnapshotPayload payload = BuildSnapshotPayload(
            loaded,
            live,
            nextRevision,
            existing.SuggestedDecisionCode,
            existing.SuggestedDecisionLabel,
            trimmedCode,
            trimmedDecision,
            isOverride: existing.IsOverride || differsFromPrevious,
            overrideReason: overrideReason,
            councilNote: request.CouncilNote?.Trim());
        (string json, string hash) = ClassCouncilSnapshotPayload.SerializeAndHash(payload);

        var revised = new ClassCouncilDecision
        {
            SchoolYear = request.SchoolYear,
            CycleCode = cycleCode,
            TermCode = request.TermCode,
            StudentId = live.StudentId is > 0 and <= int.MaxValue ? (int)live.StudentId : existing.StudentId,
            StudentCode = live.StudentCode,
            Revision = nextRevision,
            SupersedesDecisionId = existing.Id,
            IsCurrent = true,
            Status = ClassCouncilDecisionStatus.Approved,
            ReviewedByUserId = actor.UserId.ToString(CultureInfo.InvariantCulture),
            ReviewedByName = actor.Username,
            ReviewedAt = now,
            ApprovedByUserId = actor.UserId.ToString(CultureInfo.InvariantCulture),
            ApprovedByName = actor.Username,
            ApprovedAt = now,
            RevisionReason = request.RevisionReason.Trim(),
        };

        ApplySnapshotToEntity(revised, loaded, live, payload, json, hash);
        return await _repository.SupersedeAndCreateRevisionAsync(existing.Id, revised, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Builds print-ready rows where any Approved decision strictly reproduces its persisted
    /// immutable snapshot even if live grades or rules have subsequently changed.
    /// </summary>
    [ReadOnlyOperation]
    public async Task<IReadOnlyList<ClassCouncilStudentRowDto>> GetPrintableRowsAsync(
        string schoolYear,
        string termCode,
        string? sectionCode,
        IReadOnlyList<ClassCouncilStudentRowDto> loadedRows,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(loadedRows);
        ActorContext actor = _actor.Current;
        AccessPolicy.Require(actor, Capability.PageView("class-council"));
        string cycleCode = AccessPolicy.RequireCycle(actor);

        IReadOnlyList<ClassCouncilDecision> currentApproved = await _repository.ListByScopeAsync(
            schoolYear,
            cycleCode,
            termCode,
            sectionCode,
            includeSuperseded: false,
            ct).ConfigureAwait(false);

        Dictionary<string, ClassCouncilDecision> approvedByCode = currentApproved
            .Where(d => d.IsCurrent && d.Status == ClassCouncilDecisionStatus.Approved)
            .ToDictionary(d => d.StudentCode, StringComparer.OrdinalIgnoreCase);

        var output = new List<ClassCouncilStudentRowDto>(loadedRows.Count);
        foreach (ClassCouncilStudentRowDto row in loadedRows)
        {
            if (approvedByCode.TryGetValue(row.StudentCode, out ClassCouncilDecision? approved))
            {
                output.Add(ProjectFromApprovedSnapshot(row, approved));
            }
            else
            {
                output.Add(row);
            }
        }

        return output;
    }

    private static ClassCouncilStudentRowDto ProjectFromApprovedSnapshot(
        ClassCouncilStudentRowDto fallbackRow,
        ClassCouncilDecision approved)
    {
        if (!ClassCouncilSnapshotPayload.VerifyHash(approved.SnapshotJson, approved.SnapshotHash))
        {
            throw new BusinessRuleException(
                $"تعذر التحقق من سلامة لقطة القرار المعتمد للتلميذ {approved.StudentCode}.",
                "SNAPSHOT_INTEGRITY_ERROR");
        }

        ClassCouncilSnapshotPayload? snap = ClassCouncilSnapshotPayload.Deserialize(approved.SnapshotJson);

        double? t1 = snap?.Term1Average ?? approved.Term1Average;
        double? t2 = snap?.Term2Average ?? approved.Term2Average;
        double? gen = snap?.GeneralAverage ?? approved.GeneralAverage;

        string? displayCycle = snap?.GradeScaleMaximum == 10 ? snap.CycleCode : null;
        return fallbackRow with
        {
            StudentName = snap?.StudentName ?? approved.StudentName,
            SectionCode = snap?.SectionCode ?? approved.SectionCode,
            LevelCode = snap?.LevelCode ?? approved.LevelCode,
            Term1Average = t1,
            Term2Average = t2,
            GeneralAverage = gen,
            Term1Text = GradeValues.FormatResultAverage(t1, displayCycle),
            Term2Text = GradeValues.FormatResultAverage(t2, displayCycle),
            GeneralText = GradeValues.FormatResultAverage(gen, displayCycle),
            ClassRank = snap?.ClassRank ?? approved.ClassRank,
            ClassCohortSize = snap?.ClassCohortSize ?? approved.ClassCohortSize,
            IsClassTie = snap?.IsClassTie ?? approved.IsClassTie,
            LevelRank = snap?.LevelRank ?? approved.LevelRank,
            LevelCohortSize = snap?.LevelCohortSize ?? approved.LevelCohortSize,
            IsLevelTie = snap?.IsLevelTie ?? approved.IsLevelTie,
            Mention = snap?.Mention ?? approved.Mention,
            Comment = snap?.Comment ?? approved.Comment,
            PassingText = snap?.PassingText ?? approved.PassingText,
            IsProvisional = snap?.IsProvisional ?? approved.IsProvisional,
            History = snap?.History ?? fallbackRow.History,
            DecisionId = approved.Id,
            Revision = approved.Revision,
            DecisionState = approved.Status,
            DecisionCode = approved.DecisionCode,
            DecisionLabel = approved.DecisionLabel,
            IsOverride = approved.IsOverride,
            OverrideReason = approved.OverrideReason,
            CouncilNote = approved.CouncilNote,
            ApprovedByName = approved.ApprovedByName,
            ApprovedAt = approved.ApprovedAt,
            RevisionReason = approved.RevisionReason,
        };
    }

    private static ClassCouncilSnapshotPayload BuildSnapshotPayload(
        ClassCouncilLoadResult loaded,
        ClassCouncilStudentRowDto student,
        int revision,
        string? suggestedCode,
        string? suggestedLabel,
        string? decisionCode,
        string decisionLabel,
        bool isOverride,
        string? overrideReason,
        string? councilNote) =>
        new(
            SchoolYear: loaded.SchoolYear,
            CycleCode: loaded.CycleCode,
            TermCode: loaded.TermCode,
            StudentCode: student.StudentCode,
            StudentName: student.StudentName,
            StudentId: student.StudentId is > 0 and <= int.MaxValue ? (int)student.StudentId : null,
            SectionCode: student.SectionCode,
            LevelCode: student.LevelCode,
            Revision: revision,
            RuleSetId: loaded.RuleSetId,
            RuleRevision: loaded.RuleRevision,
            Algorithm: null,
            ReferenceDate: loaded.ReferenceDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ReferenceDateSource: loaded.ReferenceDateSource,
            ReferenceDateLabel: loaded.ReferenceDateLabel,
            Term1Average: student.Term1Average,
            Term2Average: student.Term2Average,
            GeneralAverage: student.GeneralAverage,
            ClassRank: student.ClassRank,
            ClassCohortSize: student.ClassCohortSize,
            IsClassTie: student.IsClassTie,
            LevelRank: student.LevelRank,
            LevelCohortSize: student.LevelCohortSize,
            IsLevelTie: student.IsLevelTie,
            Mention: student.Mention,
            Comment: student.Comment,
            PassingText: student.PassingText,
            IsProvisional: student.IsProvisional,
            MissingDataSummary: student.MissingReasons.Count > 0 ? string.Join("؛ ", student.MissingReasons) : null,
            SuggestedDecisionCode: suggestedCode,
            SuggestedDecisionLabel: suggestedLabel,
            DecisionCode: decisionCode,
            DecisionLabel: decisionLabel,
            IsOverride: isOverride,
            OverrideReason: overrideReason,
            CouncilNote: councilNote,
            InputSnapshotHash: student.LiveInputSnapshotHash,
            History: student.History,
            GradeScaleMaximum: loaded.CycleCode == CycleCodes.Primary ? 10 : null);

    private static void ApplySnapshotToEntity(
        ClassCouncilDecision entity,
        ClassCouncilLoadResult loaded,
        ClassCouncilStudentRowDto student,
        ClassCouncilSnapshotPayload payload,
        string json,
        string hash)
    {
        entity.StudentName = student.StudentName;
        entity.SectionCode = student.SectionCode;
        entity.LevelCode = student.LevelCode;
        entity.RuleSetId = loaded.RuleSetId;
        entity.RuleRevision = loaded.RuleRevision;
        entity.Algorithm = payload.Algorithm;
        entity.ReferenceDate = loaded.ReferenceDate;
        entity.ReferenceDateSource = loaded.ReferenceDateSource;
        entity.ReferenceDateLabel = loaded.ReferenceDateLabel;
        entity.Term1Average = student.Term1Average;
        entity.Term2Average = student.Term2Average;
        entity.GeneralAverage = student.GeneralAverage;
        entity.ClassRank = student.ClassRank;
        entity.ClassCohortSize = student.ClassCohortSize;
        entity.IsClassTie = student.IsClassTie;
        entity.LevelRank = student.LevelRank;
        entity.LevelCohortSize = student.LevelCohortSize;
        entity.IsLevelTie = student.IsLevelTie;
        entity.Mention = student.Mention;
        entity.Comment = student.Comment;
        entity.PassingText = student.PassingText;
        entity.IsProvisional = student.IsProvisional;
        entity.MissingDataSummary = payload.MissingDataSummary;
        entity.SuggestedDecisionCode = payload.SuggestedDecisionCode;
        entity.SuggestedDecisionLabel = payload.SuggestedDecisionLabel;
        entity.DecisionCode = payload.DecisionCode;
        entity.DecisionLabel = payload.DecisionLabel;
        entity.IsOverride = payload.IsOverride;
        entity.OverrideReason = payload.OverrideReason;
        entity.CouncilNote = payload.CouncilNote;
        entity.InputSnapshotHash = student.LiveInputSnapshotHash;
        entity.SnapshotJson = json;
        entity.SnapshotHash = hash;
    }

    private static List<ClassCouncilInputDiffItem> BuildInputDiffs(
        ClassCouncilDecision saved,
        ComputedCohortStudentResult live,
        ClassCohortResultsOutput cohort)
    {
        var diffs = new List<ClassCouncilInputDiffItem>();

        CompareAvg(diffs, "معدل الدورة 1", saved.Term1Average, live.Student.Term1Average);
        CompareAvg(diffs, "معدل الدورة 2", saved.Term2Average, live.Student.Term2Average);
        CompareAvg(diffs, "المعدل العام", saved.GeneralAverage, live.Student.GeneralAverage);

        if (saved.ClassRank != live.ClassRank
            || saved.ClassCohortSize != live.ClassCohortSize
            || saved.IsClassTie != live.IsClassTie)
        {
            diffs.Add(new(
                "رتبة القسم",
                FormatRankForDiff(saved.ClassRank, saved.ClassCohortSize, saved.IsClassTie),
                FormatRankForDiff(live.ClassRank, live.ClassCohortSize, live.IsClassTie)));
        }

        if (saved.LevelRank != live.LevelRank
            || saved.LevelCohortSize != live.LevelCohortSize
            || saved.IsLevelTie != live.IsLevelTie)
        {
            diffs.Add(new(
                "رتبة المستوى",
                FormatRankForDiff(saved.LevelRank, saved.LevelCohortSize, saved.IsLevelTie),
                FormatRankForDiff(live.LevelRank, live.LevelCohortSize, live.IsLevelTie)));
        }

        int? liveRuleId = cohort.RuleSet?.RuleSet?.Id;
        int? liveRuleRev = cohort.RuleSet?.RuleSet?.Revision;
        if (saved.RuleSetId != liveRuleId || saved.RuleRevision != liveRuleRev)
        {
            diffs.Add(new("إصدار قواعد الحساب",
                saved.RuleSetId is null ? "—" : $"#{saved.RuleSetId} v{saved.RuleRevision}",
                liveRuleId is null ? "—" : $"#{liveRuleId} v{liveRuleRev}"));
        }

        DateOnly? liveRefDate = cohort.ReferenceDateSelection?.Date;
        if (saved.ReferenceDate != liveRefDate)
        {
            diffs.Add(new("تاريخ المرجعية",
                saved.ReferenceDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "—",
                liveRefDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "—"));
        }

        if (diffs.Count == 0)
        {
            diffs.Add(new(
                "مدخلات النقط التفصيلية",
                ShortFingerprint(saved.InputSnapshotHash),
                ShortFingerprint(live.TermInputSnapshotHash)));
        }

        return diffs;
    }

    private static bool MatchesPersistedSnapshot(
        ClassCouncilDecision current,
        ComputedCohortStudentResult computed)
    {
        if (current.InputSnapshotHash.StartsWith(
            ClassResultsCalculationService.CohortFingerprintVersionPrefix,
            StringComparison.Ordinal))
        {
            return string.Equals(
                current.InputSnapshotHash,
                computed.TermInputSnapshotHash,
                StringComparison.OrdinalIgnoreCase);
        }

        return string.Equals(
                current.InputSnapshotHash,
                computed.Student.InputSnapshotHash,
                StringComparison.OrdinalIgnoreCase)
            && current.ClassRank == computed.ClassRank
            && current.ClassCohortSize == computed.ClassCohortSize
            && current.IsClassTie == computed.IsClassTie
            && current.LevelRank == computed.LevelRank
            && current.LevelCohortSize == computed.LevelCohortSize
            && current.IsLevelTie == computed.IsLevelTie;
    }

    private static string FormatRankForDiff(int? rank, int cohortSize, bool isTie) =>
        rank is { } r
            ? isTie
                ? $"{r.ToString(CultureInfo.InvariantCulture)} / {cohortSize.ToString(CultureInfo.InvariantCulture)} (تعادل)"
                : $"{r.ToString(CultureInfo.InvariantCulture)} / {cohortSize.ToString(CultureInfo.InvariantCulture)}"
            : "—";

    private static bool TryBuildFingerprintMismatchDiffs(
        string? expectedHash,
        ClassCouncilStudentRowDto live,
        out IReadOnlyList<ClassCouncilInputDiffItem> diffs)
    {
        if (!string.IsNullOrWhiteSpace(expectedHash)
            && string.Equals(expectedHash, live.LiveInputSnapshotHash, StringComparison.OrdinalIgnoreCase))
        {
            diffs = [];
            return false;
        }

        diffs = live.InputDiffs.Count > 0
            ? live.InputDiffs
            : [new ClassCouncilInputDiffItem(
                "نتيجة المعاينة (بصمة الحساب والترتيب)",
                ShortFingerprint(expectedHash),
                ShortFingerprint(live.LiveInputSnapshotHash))];
        return true;
    }

    private static string ShortFingerprint(string? hash)
    {
        if (string.IsNullOrWhiteSpace(hash))
        {
            return "—";
        }

        string trimmed = hash.Trim();
        int length = trimmed.StartsWith(
            ClassResultsCalculationService.CohortFingerprintVersionPrefix,
            StringComparison.Ordinal)
            ? ClassResultsCalculationService.CohortFingerprintVersionPrefix.Length + 8
            : 8;
        return trimmed[..Math.Min(length, trimmed.Length)];
    }

    private static void CompareAvg(
        List<ClassCouncilInputDiffItem> diffs,
        string label,
        double? saved,
        double? live)
    {
        if (saved != live)
        {
            diffs.Add(new(
                label,
                GradeValues.FormatAverage(saved).Text,
                GradeValues.FormatAverage(live).Text));
        }
    }

    private static ClassCouncilSectionSummaryDto BuildSummary(List<ClassCouncilStudentRowDto> rows)
    {
        int approved = 0;
        int draft = 0;
        int pending = 0;
        int incomplete = 0;
        int eligible = 0;
        int classTies = 0;
        int levelTies = 0;
        var categories = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (ClassCouncilStudentRowDto row in rows)
        {
            switch (row.DecisionState)
            {
                case ClassCouncilDecisionStatus.Approved:
                    approved++;
                    break;
                case ClassCouncilDecisionStatus.Draft:
                    draft++;
                    break;
                default:
                    pending++;
                    break;
            }

            if (row.IsIncomplete)
            {
                incomplete++;
            }

            if (row.IsEligibleForOfficialDecision)
            {
                eligible++;
            }

            if (row.IsClassTie)
            {
                classTies++;
            }

            if (row.IsLevelTie)
            {
                levelTies++;
            }

            if (!string.IsNullOrWhiteSpace(row.DecisionLabel))
            {
                categories.TryGetValue(row.DecisionLabel, out int count);
                categories[row.DecisionLabel] = count + 1;
            }
        }

        List<ClassCouncilDecisionCategoryCount> categoryCounts = categories
            .OrderByDescending(kv => kv.Value)
            .ThenBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => new ClassCouncilDecisionCategoryCount(kv.Key, kv.Value))
            .ToList();

        return new ClassCouncilSectionSummaryDto(
            rows.Count,
            approved,
            draft,
            pending,
            incomplete,
            eligible,
            classTies,
            levelTies,
            categoryCounts);
    }

    private static ClassCouncilSectionSummaryDto EmptySummary() =>
        new(0, 0, 0, 0, 0, 0, 0, 0, []);

    private DateTime UtcNow()
    {
        DateTime raw = _clock.GetUtcNow().UtcDateTime;
        return new DateTime(raw.Ticks - (raw.Ticks % TimeSpan.TicksPerMillisecond), DateTimeKind.Utc);
    }
}

file sealed class PermissiveCalendarSnapshot : Calendar.ISchoolYearCalendarSnapshot
{
    public bool IsClosed(string schoolYear) => false;
}
