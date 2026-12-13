using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Teachers;
using Xunit;

namespace Pencil2.Application.Tests.Timetable;

public sealed class TimetableSaveServiceTests
{
    private const string Year = "2025/2026";
    private const string Cycle = CycleCodes.Qualifiant;

    private static SubjectIdentity MathSubject => new("MATH", "الرياضيات");

    [Fact]
    public async Task MalformedStoredBaselineCannotBeReplacedByAnEditorSave()
    {
        var fixture = new TestHarness(Roles.Directeur, Cycle);
        await fixture.DataStore.UpsertAsync(Year, Cycle, "{broken");
        var result = await fixture.Service.SaveAsync(new TimetableSaveRequest(Year, Cycle, CreateValidDocument()));
        Assert.Equal(TimetableSaveStatus.ValidationFailed, result.Status);
        Assert.Equal("{broken", (await fixture.DataStore.GetAsync(Year, Cycle))!.DataJson);
        Assert.Empty(fixture.AuditSink.RecordedEntries);
    }

    [Theory]
    [InlineData("T3", 3, 1)]
    [InlineData("T2", 2, 99)]
    public async Task StaleTargetOrUnrelatedOldTeacherCannotAuthorizeGradeChanges(string finalKey, int finalId, int claimedOldId)
    {
        var factory = new RecordingGradeFactory();
        var fixture = new TestHarness(Roles.Directeur, Cycle, gradeFactory: factory);
        TimetableDocument baseline = CreateValidDocument();
        var source = baseline.Activities[0].WithTeacher("T1", new TeacherIdentity("T1", 1, "Old", "Old"));
        baseline.Activities = [source];
        await fixture.DataStore.UpsertAsync(Year, Cycle, TimetableDocumentCodec.Encode(baseline));
        var candidate = baseline.Clone();
        candidate.Activities = [source.WithTeacher(finalKey, new TeacherIdentity(finalKey, finalId, "New", "New"))];
        var intent = TimetableGradeSyncIntent.Create("TCSF-1", "MATH", "T1", "T2", [1], 1,
            oldTeacherId: claimedOldId, newTeacherId: 2, oldTeacherName: "Old", newTeacherName: "New", previewedGradeIds: [10]);

        var result = await fixture.Service.SaveAsync(new TimetableSaveRequest(Year, Cycle, candidate, GradeSyncIntents: [intent]));

        Assert.Equal(TimetableSaveStatus.GradeReassignmentFailed, result.Status);
        Assert.False(factory.Created);
        Assert.Equal(1, (await fixture.DataStore.GetAsync(Year, Cycle))!.Revision);
    }

    [Fact]
    public async Task ExpectedActorAuthorizationFailureMapsToUnauthorized()
    {
        var fixture = new TestHarness(Roles.Directeur, Cycle,
            actorProvider: new ThrowingActorProvider(
                new AuthorizationException(AuthorizationErrorCodes.AuthRequired, string.Empty)));

        TimetableSaveResult result = await fixture.Service.SaveAsync(
            new TimetableSaveRequest(Year, Cycle, CreateValidDocument()));

        Assert.Equal(TimetableSaveStatus.Unauthorized, result.Status);
        Assert.False(result.Success);
        Assert.Null(await fixture.DataStore.GetAsync(Year, Cycle));
        Assert.Empty(fixture.AuditSink.RecordedEntries);
    }

    [Fact]
    public async Task UnexpectedActorProviderFailurePropagatesInsteadOfReportingUnauthorized()
    {
        var fixture = new TestHarness(Roles.Directeur, Cycle,
            actorProvider: new ThrowingActorProvider(new InvalidOperationException("session store unavailable")));

        InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => fixture.Service.SaveAsync(new TimetableSaveRequest(Year, Cycle, CreateValidDocument())));

        Assert.Equal("session store unavailable", ex.Message);
        Assert.Null(await fixture.DataStore.GetAsync(Year, Cycle));
        Assert.Empty(fixture.AuditSink.RecordedEntries);
    }

    [Fact]
    public async Task UnauthorizedWhenActorLacksTimetableWriteCapability()
    {
        var fixture = new TestHarness(Roles.Specialiste, Cycle);
        var doc = CreateValidDocument();
        var request = new TimetableSaveRequest(Year, Cycle, doc);

        var result = await fixture.Service.SaveAsync(request);

        Assert.Equal(TimetableSaveStatus.Unauthorized, result.Status);
        Assert.False(result.Success);
        Assert.Contains("صلاحية", result.ErrorMessage);
    }

    [Fact]
    public async Task UnauthorizedWhenActorCycleMismatchesRequestCycle()
    {
        // Directeur holds TimetableWrite, so the refusal comes from the cycle check.
        var fixture = new TestHarness(Roles.Directeur, CycleCodes.Primary);
        var doc = CreateValidDocument();
        var request = new TimetableSaveRequest(Year, CycleCodes.Collegial, doc);

        var result = await fixture.Service.SaveAsync(request);

        Assert.Equal(TimetableSaveStatus.Unauthorized, result.Status);
        Assert.False(result.Success);
        Assert.Contains("لا يطابق", result.ErrorMessage);
    }

    [Fact]
    public async Task DirecteurStillCannotSaveADifferentCycleWithoutSelectingIt()
    {
        // ADR 0004: no role bypasses the selected cycle, Directeur included.
        var fixture = new TestHarness(Roles.Directeur, CycleCodes.Primary);
        var doc = CreateValidDocument();
        var request = new TimetableSaveRequest(Year, CycleCodes.Collegial, doc);

        var result = await fixture.Service.SaveAsync(request);

        Assert.Equal(TimetableSaveStatus.Unauthorized, result.Status);
        Assert.False(result.Success);
    }

    [Fact]
    public async Task UnauthorizedWhenRedistributionRequestedBySurveillant()
    {
        // Surveillant holds TimetableWrite but not the redistribution page.
        var fixture = new TestHarness(Roles.Surveillant, Cycle);
        var doc = CreateValidDocument();
        var request = new TimetableSaveRequest(Year, Cycle, doc, IsRedistribution: true);

        var result = await fixture.Service.SaveAsync(request);

        Assert.Equal(TimetableSaveStatus.Unauthorized, result.Status);
        Assert.Contains("إعادة توزيع", result.ErrorMessage);
    }

    [Theory]
    [InlineData(Roles.Directeur)]
    [InlineData(Roles.Censeur)]
    public async Task AuthorizedWhenRedistributionRequestedByAuthorizedStaff(string role)
    {
        var fixture = new TestHarness(role, Cycle);
        var doc = CreateValidDocument();
        var request = new TimetableSaveRequest(Year, Cycle, doc, IsRedistribution: true);

        var result = await fixture.Service.SaveAsync(request);

        Assert.Equal(TimetableSaveStatus.Saved, result.Status);
        Assert.True(result.Success);
    }

    [Fact]
    public async Task ClosedYearWhenAcademicYearIsClosed()
    {
        var fixture = new TestHarness(Roles.Directeur, Cycle, isYearClosed: true);
        var doc = CreateValidDocument();
        var request = new TimetableSaveRequest(Year, Cycle, doc);

        var result = await fixture.Service.SaveAsync(request);

        Assert.Equal(TimetableSaveStatus.ClosedYear, result.Status);
        Assert.False(result.Success);
    }

    [Fact]
    public async Task StaleRevisionWhenExpectedRevisionMismatchesCurrent()
    {
        var fixture = new TestHarness(Roles.Directeur, Cycle);
        var initialDoc = CreateValidDocument();
        await fixture.DataStore.UpsertAsync(Year, Cycle, TimetableDocumentCodec.Encode(initialDoc));
        var currentRow = await fixture.DataStore.GetAsync(Year, Cycle);
        Assert.NotNull(currentRow);
        Assert.Equal(1, currentRow.Revision);

        // Advance to revision 2
        await fixture.DataStore.UpsertAsync(Year, Cycle, TimetableDocumentCodec.Encode(initialDoc), expectedRevision: 1);
        currentRow = await fixture.DataStore.GetAsync(Year, Cycle);
        Assert.Equal(2, currentRow!.Revision);

        // Try saving with stale expected revision 1
        var candidateDoc = CreateValidDocument();
        var request = new TimetableSaveRequest(Year, Cycle, candidateDoc, ExpectedRevision: 1, ExpectedGenerationId: currentRow.GenerationId);

        var result = await fixture.Service.SaveAsync(request);

        Assert.Equal(TimetableSaveStatus.StaleRevision, result.Status);
        Assert.Contains("المتوقعة 1، الحالية 2", result.ErrorMessage);
    }

    [Fact]
    public async Task StaleRevisionWhenExpectedGenerationIdMismatchesAfterDeleteRecreate()
    {
        var fixture = new TestHarness(Roles.Directeur, Cycle);
        var doc = CreateValidDocument();

        // 1. Initial save
        var initialResult = await fixture.Service.SaveAsync(new TimetableSaveRequest(Year, Cycle, doc));
        Assert.Equal(TimetableSaveStatus.Saved, initialResult.Status);
        string oldGenId = initialResult.CommittedGenerationId!;

        // 2. Row deleted and recreated
        await fixture.DataStore.DeleteAsync(Year, Cycle);
        var recreateResult = await fixture.Service.SaveAsync(new TimetableSaveRequest(Year, Cycle, doc));
        Assert.Equal(TimetableSaveStatus.Saved, recreateResult.Status);
        Assert.NotEqual(oldGenId, recreateResult.CommittedGenerationId);

        // 3. Stale draft trying to save with oldGenId and revision 1
        var staleRequest = new TimetableSaveRequest(Year, Cycle, doc, ExpectedRevision: 1, ExpectedGenerationId: oldGenId);
        var staleResult = await fixture.Service.SaveAsync(staleRequest);

        Assert.Equal(TimetableSaveStatus.StaleRevision, staleResult.Status);
        Assert.Contains("استبدال جدول الحصص", staleResult.ErrorMessage);
    }

    [Fact]
    public async Task ValidationFailedWhenCandidateDocumentHasBlockingViolations()
    {
        var fixture = new TestHarness(Roles.Directeur, Cycle);
        var doc = new TimetableDocument();
        var span = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 2);
        // Double-book teacher T1 at the same span
        doc.Activities =
        [
            new TimetableActivity("act-1", "T1", MathSubject, "TCSF-1", RoomIdentity.Create("R1"), span),
            new TimetableActivity("act-2", "T1", MathSubject, "TCSF-2", RoomIdentity.Create("R2"), span),
        ];

        var request = new TimetableSaveRequest(Year, Cycle, doc);
        var result = await fixture.Service.SaveAsync(request);

        Assert.Equal(TimetableSaveStatus.ValidationFailed, result.Status);
        Assert.NotNull(result.ValidationResult);
        Assert.False(result.ValidationResult.IsValid);
        Assert.True(result.ValidationResult.HasBlockingViolations);
    }

    [Fact]
    public async Task SavedAdvancesRevisionAndPreservesGenerationId()
    {
        var fixture = new TestHarness(Roles.Directeur, Cycle);
        var doc1 = CreateValidDocument("TCSF-1");

        // First save -> revision 1
        var result1 = await fixture.Service.SaveAsync(new TimetableSaveRequest(Year, Cycle, doc1));
        Assert.Equal(TimetableSaveStatus.Saved, result1.Status);
        Assert.Equal(1, result1.CommittedRevision);
        string generationId = result1.CommittedGenerationId!;

        // Second save -> revision 2, same generation ID
        var doc2 = CreateValidDocument("TCSF-2");
        var result2 = await fixture.Service.SaveAsync(new TimetableSaveRequest(
            Year, Cycle, doc2,
            ExpectedRevision: 1,
            ExpectedGenerationId: generationId));

        Assert.Equal(TimetableSaveStatus.Saved, result2.Status);
        Assert.Equal(2, result2.CommittedRevision);
        Assert.Equal(generationId, result2.CommittedGenerationId);
    }

    [Fact]
    public async Task AuditFailedWhenAuditSinkThrows()
    {
        var fixture = new TestHarness(Roles.Directeur, Cycle, failAudit: true);
        var doc = CreateValidDocument();
        var request = new TimetableSaveRequest(Year, Cycle, doc);

        var result = await fixture.Service.SaveAsync(request);

        Assert.Equal(TimetableSaveStatus.AuditFailed, result.Status);
        Assert.False(result.Success);
        Assert.Equal("تعذر تسجيل أثر التدقيق لحفظ جدول الحصص. لم يتم حفظ التعديلات.", result.ErrorMessage);
        Assert.DoesNotContain("Simulated audit disk failure", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(result.FailureException);
    }

    [Fact]
    public async Task GradeRollbackAndEmptyAuthorizationMessagesReturnCleanArabicWithoutRawLeaks()
    {
        List<Exception> captured = [];
        var actor = new ActorContext(1, Cycle, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Directeur });
        var store = new MemoryTimetableStore();
        var service = new TimetableSaveService(
            new FakeUnitOfWork(),
            store,
            new TimetableValidator(),
            new StubWriteGuard(isClosed: false),
            new StubActorProvider(actor),
            new FakeAuditSink(),
            onUnexpectedFailure: captured.Add);

        var rollbackParticipant = new ThrowingParticipant(
            new GradeReassignmentRollbackException("SQLITE_ERROR: raw internal grade failure"));
        TimetableSaveResult gradeResult = await service.SaveAsync(
            new TimetableSaveRequest(Year, Cycle, CreateValidDocument(), Participant: rollbackParticipant));

        Assert.Equal(TimetableSaveStatus.GradeReassignmentFailed, gradeResult.Status);
        Assert.Equal("تعذر تحديث إسناد الأساتذة في مسك النقط المرتبط بجدول الحصص.", gradeResult.ErrorMessage);
        Assert.DoesNotContain("SQLITE_ERROR", gradeResult.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Single(captured);
        Assert.NotNull(gradeResult.FailureException);

        var forbiddenParticipant = new ThrowingParticipant(
            new AuthorizationException(AuthorizationErrorCodes.Forbidden, string.Empty));
        TimetableSaveResult authResult = await service.SaveAsync(
            new TimetableSaveRequest(Year, Cycle, CreateValidDocument(), Participant: forbiddenParticipant));

        Assert.Equal(TimetableSaveStatus.Unauthorized, authResult.Status);
        Assert.Equal("ليست لديك صلاحية لحفظ جدول الحصص أو مزامنة النقط.", authResult.ErrorMessage);
    }

    [Fact]
    public async Task ParticipantHookExecutesWithinSaveWorkflow()
    {
        var fixture = new TestHarness(Roles.Directeur, Cycle);
        var doc = CreateValidDocument();
        var participant = new RecordingParticipant();

        var request = new TimetableSaveRequest(Year, Cycle, doc, Participant: participant);
        var result = await fixture.Service.SaveAsync(request);

        Assert.Equal(TimetableSaveStatus.Saved, result.Status);
        Assert.True(participant.WasExecuted);
        Assert.Equal(Year, participant.ExecutedContext?.SchoolYear);
        Assert.Equal(Cycle, participant.ExecutedContext?.CycleCode);
        Assert.Equal(1, participant.ExecutedContext?.NewRevision);
    }

    [Fact]
    public async Task PendingGradeSyncWithoutConfiguredParticipantCannotBeSilentlySaved()
    {
        var fixture = new TestHarness(Roles.Directeur, Cycle);
        TimetableGradeSyncIntent intent = TimetableGradeSyncIntent.Create(
            "TCSF-1", "MATH", "T1", "T2", [1], recordsCount: 1);
        var workspace = new TimetableWorkspace(new TimetableValidator(), Year, Cycle);
        workspace.Initialize(CreateValidDocument(), 1, "baseline-generation");
        workspace.RecordGradeSyncIntent(intent);

        TimetableSaveResult result = await workspace.SaveAsync(fixture.Service);

        Assert.Equal(TimetableSaveStatus.GradeReassignmentFailed, result.Status);
        Assert.True(workspace.IsDirty);
        Assert.Equal(intent, Assert.Single(workspace.GradeSyncIntents));
        Assert.Null(await fixture.DataStore.GetAsync(Year, Cycle));
    }

    [Fact]
    public async Task CallerCannotWeakenPersistedSchoolRulesThroughOrdinarySave()
    {
        // Surveillant holds TimetableWrite but not RuleEdit.
        var fixture = new TestHarness(Roles.Surveillant, Cycle);
        TimetableValidationPolicy schoolPolicy = new(maxDailyPeriodsPerClass: 5);
        await fixture.DataStore.UpsertAsync(Year, Cycle, TimetableDocumentCodec.Encode(new TimetableDocument()),
            expectedRevision: null, policyJson: schoolPolicy.ToJson());
        var request = new TimetableSaveRequest(Year, Cycle, CreateDailyDocument(6),
            Policy: new TimetableValidationPolicy(maxDailyPeriodsPerClass: 8));

        TimetableSaveResult result = await fixture.Service.SaveAsync(request);

        Assert.Equal(TimetableSaveStatus.ValidationFailed, result.Status);
        Assert.Contains(result.ValidationResult!.Violations, v => v.Kind == TimetableViolationKind.MaxDailyWorkloadExceeded);
        TimetableDataRow saved = Assert.IsType<TimetableDataRow>(await fixture.DataStore.GetAsync(Year, Cycle));
        Assert.Equal(1, saved.Revision);
        Assert.Equal(5, TimetableValidationPolicy.FromJson(saved.PolicyJson).MaxDailyPeriodsPerClass);
    }

    [Theory]
    [InlineData(Roles.Specialiste, TimetableSaveStatus.Unauthorized)]
    [InlineData(Roles.Directeur, TimetableSaveStatus.Saved)]
    public async Task ExplicitSchoolRuleChangeRequiresRuleEdit(string role, TimetableSaveStatus expected)
    {
        var fixture = new TestHarness(role, Cycle);
        var request = new TimetableSaveRequest(Year, Cycle, CreateDailyDocument(8),
            Policy: new TimetableValidationPolicy(maxDailyPeriodsPerClass: 8), UpdateSchoolPolicy: true);

        TimetableSaveResult result = await fixture.Service.SaveAsync(request);

        Assert.Equal(expected, result.Status);
        TimetableDataRow? saved = await fixture.DataStore.GetAsync(Year, Cycle);
        if (expected == TimetableSaveStatus.Saved)
        {
            Assert.Equal(8, TimetableValidationPolicy.FromJson(Assert.IsType<TimetableDataRow>(saved).PolicyJson).MaxDailyPeriodsPerClass);
        }
        else
        {
            Assert.Null(saved);
        }
    }

    [Fact]
    public async Task UnreadableSchoolRulesCannotFallBackToPermissiveDefaults()
    {
        var fixture = new TestHarness(Roles.Directeur, Cycle);
        await fixture.DataStore.UpsertAsync(Year, Cycle, TimetableDocumentCodec.Encode(new TimetableDocument()),
            expectedRevision: null, policyJson: "{broken");

        TimetableSaveResult result = await fixture.Service.SaveAsync(new TimetableSaveRequest(Year, Cycle, CreateValidDocument()));

        Assert.Equal(TimetableSaveStatus.ValidationFailed, result.Status);
        Assert.Equal(1, Assert.IsType<TimetableDataRow>(await fixture.DataStore.GetAsync(Year, Cycle)).Revision);
    }

    [Fact]
    public async Task LegacyBaselineConflictDoesNotPreventUnrelatedRepairAndSave()
    {
        const string legacy = """
        {"version":3,"timetables":{
          "T1":{"الاثنين":{"morning":{"H1":{"subject":"Math","students":"C1","room":"R1"}}}},
          "T2":{"الاثنين":{"morning":{"H1":{"subject":"Math","students":"C1","room":"R2"}}}},
          "T3":{"الثلاثاء":{"morning":{"H1":{"subject":"Math","students":"C2","room":"R3","custom":{"keep":true}}}}}
        }}
        """;
        var fixture = new TestHarness(Roles.Directeur, Cycle);
        await fixture.DataStore.UpsertAsync(Year, Cycle, legacy);
        TimetableDataRow stored = Assert.IsType<TimetableDataRow>(await fixture.DataStore.GetAsync(Year, Cycle));
        var workspace = new TimetableWorkspace(new TimetableValidator(), Year, Cycle);
        workspace.Initialize(TimetableDocumentCodec.Decode(legacy), stored.Revision, stored.GenerationId);
        TimetableActivity lesson = Assert.Single(workspace.GetTeacherLessons("T3"));

        Assert.True(workspace.MoveActivity(lesson, TimetableDays.Tuesday, DayPeriod.Morning, "H2").Success);
        TimetableSaveResult result = await workspace.SaveAsync(fixture.Service);

        Assert.Equal(TimetableSaveStatus.Saved, result.Status);
        TimetableDataRow saved = Assert.IsType<TimetableDataRow>(await fixture.DataStore.GetAsync(Year, Cycle));
        TimetableActivity repaired = Assert.Single(TimetableDocumentCodec.Decode(saved.DataJson).Activities, a => a.TeacherKey == "T3");
        Assert.Equal("H2", repaired.Span.StartSlot);
        Assert.True(repaired.LegacyLessonExtensionData!["custom"].GetProperty("keep").GetBoolean());
    }

    [Fact]
    public async Task EmptyWorkspaceCanCreateItsFirstSavedTimetableThroughTheExitGuard()
    {
        var fixture = new TestHarness(Roles.Directeur, Cycle);
        var session = new TimetableWorkspaceSession(new TimetableValidator(), fixture.Service, fixture.DataStore);
        ITimetableWorkspace workspace = await session.GetOrLoadWorkspaceAsync(Year, Cycle);
        Assert.Equal(0, workspace.CurrentRevision);
        Assert.True(workspace.AddLesson(CreateValidDocument().Activities[0]).Success);

        Assert.True(await session.HandleExitAsync(WorkspaceExitChoice.Save));

        TimetableDataRow saved = Assert.IsType<TimetableDataRow>(await fixture.DataStore.GetAsync(Year, Cycle));
        Assert.Equal(1, saved.Revision);
        Assert.Equal(saved.GenerationId, workspace.CurrentGenerationId);
        Assert.False(workspace.IsDirty);
        Assert.Single(TimetableDocumentCodec.Decode(saved.DataJson).Activities);
    }

    [Fact]
    public async Task NewlyIntroducedOtherCycleConflictCannotBeGrandfatheredAtSave()
    {
        var fixture = new TestHarness(Roles.Directeur, Cycle);
        await fixture.DataStore.UpsertAsync(Year, Cycle, TimetableDocumentCodec.Encode(CreateValidDocument()));
        var session = new TimetableWorkspaceSession(new TimetableValidator(), fixture.Service, fixture.DataStore);
        ITimetableWorkspace workspace = await session.GetOrLoadWorkspaceAsync(Year, Cycle);
        TimetableActivity existing = Assert.Single(workspace.DraftDocument.Activities);
        Assert.True(workspace.EditLesson(existing, existing.WithRoom(RoomIdentity.Create("R3"))).Success);
        await fixture.DataStore.UpsertAsync(Year, CycleCodes.Collegial, TimetableDocumentCodec.Encode(CreateValidDocument("OtherCycleClass")));

        TimetableSaveResult result = await workspace.SaveAsync(fixture.Service);

        Assert.Equal(TimetableSaveStatus.ValidationFailed, result.Status);
        Assert.Contains(result.ValidationResult!.Violations, v => v.Kind == TimetableViolationKind.TeacherOverlap && !v.IsBaseline);
        Assert.True(workspace.IsDirty);
        Assert.Equal(1, Assert.IsType<TimetableDataRow>(await fixture.DataStore.GetAsync(Year, Cycle)).Revision);
    }

    [Fact]
    public async Task ActualPreexistingExternalConflictAllowsUnrelatedNonWorseningEdit()
    {
        var fixture = new TestHarness(Roles.Directeur, Cycle);
        await fixture.DataStore.UpsertAsync(Year, Cycle, TimetableDocumentCodec.Encode(CreateValidDocument()));
        await fixture.DataStore.UpsertAsync(Year, CycleCodes.Collegial, TimetableDocumentCodec.Encode(CreateValidDocument("OtherCycleClass")));
        var session = new TimetableWorkspaceSession(new TimetableValidator(), fixture.Service, fixture.DataStore);
        ITimetableWorkspace workspace = await session.GetOrLoadWorkspaceAsync(Year, Cycle);
        var added = new TimetableActivity("unrelated", "T2", MathSubject, "C2", RoomIdentity.Unassigned,
            TimetableSpan.Create(TimetableDays.Tuesday, DayPeriod.Morning, "H1", 1));
        Assert.True(workspace.AddLesson(added).Success);

        TimetableSaveResult result = await workspace.SaveAsync(fixture.Service);

        Assert.Equal(TimetableSaveStatus.Saved, result.Status);
        Assert.Equal(2, Assert.IsType<TimetableDataRow>(await fixture.DataStore.GetAsync(Year, Cycle)).Revision);
    }

    [Fact]
    public async Task UnreadableOtherCycleBlocksNewBookingButPermitsDeletingAnExistingLesson()
    {
        var fixture = new TestHarness(Roles.Directeur, Cycle);
        await fixture.DataStore.UpsertAsync(Year, CycleCodes.Collegial, "{broken");
        TimetableSaveResult newBooking = await fixture.Service.SaveAsync(new TimetableSaveRequest(Year, Cycle, CreateValidDocument()));
        Assert.Equal(TimetableSaveStatus.ValidationFailed, newBooking.Status);
        Assert.True(newBooking.ValidationResult!.HasIncompleteChecks);
        Assert.Null(await fixture.DataStore.GetAsync(Year, Cycle));

        TimetableDocument baseline = CreateDailyDocument(2);
        await fixture.DataStore.UpsertAsync(Year, Cycle, TimetableDocumentCodec.Encode(baseline));
        var session = new TimetableWorkspaceSession(new TimetableValidator(), fixture.Service, fixture.DataStore);
        ITimetableWorkspace workspace = await session.GetOrLoadWorkspaceAsync(Year, Cycle);
        Assert.True(workspace.DeleteLesson(workspace.DraftDocument.Activities[0]).Success);

        TimetableSaveResult deletion = await workspace.SaveAsync(fixture.Service);

        Assert.Equal(TimetableSaveStatus.Saved, deletion.Status);
        Assert.Single(TimetableDocumentCodec.Decode(Assert.IsType<TimetableDataRow>(await fixture.DataStore.GetAsync(Year, Cycle)).DataJson).Activities);
    }

    [Theory]
    [InlineData("different-file", false)]
    [InlineData("same-file", true)]
    public void CrossCycleJointActivityExemptionRequiresMatchingSourceDocument(string otherHash, bool valid)
    {
        TimetableActivity activity = new("lesson", "T1", MathSubject, "C1", RoomIdentity.Unassigned,
            TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 1),
            teacher: new TeacherIdentity("T1", 1, "Teacher One"), sourceMetadata: ActivitySourceMetadata.FromFet("1"));
        TimetableDocument current = new() { Activities = [activity], Source = new TimetableSourceMetadata { Sha256 = "same-file" } };
        TimetableDocument other = new() { Activities = [activity], Source = new TimetableSourceMetadata { Sha256 = otherHash } };
        OtherCycleOccupancy occupancy = OtherCycleOccupancy.FromDocuments([(CycleCodes.Collegial, other)]);

        TimetableValidationResult result = new TimetableValidator().Validate(current, otherCycles: occupancy);

        Assert.Equal(valid, result.IsValid);
        if (!valid)
        {
            Assert.Contains(result.Violations, v => v.Kind == TimetableViolationKind.TeacherOverlap);
        }
    }

    private static TimetableDocument CreateDailyDocument(int count)
    {
        return new TimetableDocument
        {
            Activities = Enumerable.Range(0, count).Select(i => new TimetableActivity(
                $"period-{i}", "T1", MathSubject, "C1", RoomIdentity.Create("R1"),
                TimetableSpan.Create(TimetableDays.Monday, i < 4 ? DayPeriod.Morning : DayPeriod.Afternoon, $"H{i % 4 + 1}", 1))).ToArray(),
        };
    }

    private static TimetableDocument CreateValidDocument(string className = "TCSF-1")
    {
        var doc = new TimetableDocument();
        var span = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 2);
        doc.Activities =
        [
            new TimetableActivity("act-1", "T1", MathSubject, className, RoomIdentity.Create("R1"), span),
        ];
        return doc;
    }

    private sealed class RecordingParticipant : ITimetableSaveParticipant
    {
        public bool WasExecuted { get; private set; }
        public TimetableSaveParticipantContext? ExecutedContext { get; private set; }

        public Task ExecuteAsync(TimetableSaveParticipantContext context, CancellationToken ct = default)
        {
            WasExecuted = true;
            ExecutedContext = context;
            return Task.CompletedTask;
        }
    }

    private sealed class ThrowingParticipant(Exception exception) : ITimetableSaveParticipant
    {
        public Task ExecuteAsync(TimetableSaveParticipantContext context, CancellationToken ct = default) =>
            throw exception;
    }

    private sealed class TestHarness
    {
        public MemoryTimetableStore DataStore { get; } = new();
        public TimetableSaveService Service { get; }
        public FakeAuditSink AuditSink { get; }

        public TestHarness(string role, string cycle, bool isYearClosed = false, bool failAudit = false,
            ITimetableGradeSyncParticipantFactory? gradeFactory = null, IActorProvider? actorProvider = null)
        {
            var actor = new ActorContext(1, cycle, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { role });
            var resolvedProvider = actorProvider ?? new StubActorProvider(actor);
            var writeGuard = new StubWriteGuard(isYearClosed);
            var validator = new TimetableValidator();
            var unitOfWork = new FakeUnitOfWork();
            AuditSink = new FakeAuditSink { ShouldFail = failAudit };

            Service = new TimetableSaveService(
                unitOfWork,
                DataStore,
                validator,
                writeGuard,
                resolvedProvider,
                AuditSink, gradeFactory);
        }
    }

    private sealed class RecordingGradeFactory : ITimetableGradeSyncParticipantFactory
    {
        public bool Created { get; private set; }
        public ITimetableSaveParticipant Create(string schoolYear, string cycleCode, IReadOnlyList<TimetableGradeSyncIntent> intents)
        {
            Created = true;
            return new RecordingParticipant();
        }
    }

    private sealed class StubActorProvider : IActorProvider
    {
        public ActorContext Current { get; }

        public StubActorProvider(ActorContext actor)
        {
            Current = actor;
        }
    }

    private sealed class ThrowingActorProvider : IActorProvider
    {
        private readonly Exception _failure;

        public ThrowingActorProvider(Exception failure)
        {
            _failure = failure;
        }

        public ActorContext Current => throw _failure;
    }

    private sealed class StubWriteGuard : IAcademicWriteGuard
    {
        private readonly bool _isClosed;

        public StubWriteGuard(bool isClosed)
        {
            _isClosed = isClosed;
        }

        public AcademicWriteDecision Evaluate(AcademicWriteIntent intent) =>
            _isClosed
                ? AcademicWriteDecision.Refused(AcademicWriteGuardErrorCodes.YearClosed, "Closed")
                : AcademicWriteDecision.Allowed;

        public string Require(AcademicWriteIntent intent)
        {
            if (_isClosed)
            {
                throw new BusinessRuleException("Closed", AcademicWriteGuardErrorCodes.YearClosed);
            }

            return CycleCodes.Qualifiant;
        }

        public Task EnsureWritableAsync(string schoolYear, Capability? capability = null, CancellationToken ct = default)
        {
            if (_isClosed)
            {
                throw new BusinessRuleException("Closed", AcademicWriteGuardErrorCodes.YearClosed);
            }

            return Task.CompletedTask;
        }
    }

    private sealed class FakeUnitOfWork : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) =>
            work(ct);

        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default) =>
            work(ct);
    }

    private sealed class FakeAuditSink : ITimetableAuditSink
    {
        public bool ShouldFail { get; set; }
        public List<string> RecordedEntries { get; } = [];

        public Task RecordAsync(
            ActorContext actor,
            string schoolYear,
            string cycleCode,
            int? previousRevision,
            int newRevision,
            string generationId,
            string? changedLessonsSummary,
            TimetableDocument document,
            bool isNew,
            CancellationToken ct = default)
        {
            if (ShouldFail)
            {
                throw new InvalidOperationException("Simulated audit disk failure.");
            }

            RecordedEntries.Add($"{schoolYear}:{cycleCode}:{newRevision}:{generationId}");
            return Task.CompletedTask;
        }
    }

    private sealed class MemoryTimetableStore : ITimetableDataStore
    {
        private readonly Dictionary<(string Year, string Cycle), TimetableDataRow> _rows = new();

        public Task<TimetableDataRow?> GetAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(_rows.GetValueOrDefault((schoolYear, cycleCode)));

        public Task<IReadOnlyList<TimetableDataRow>> ListByYearAsync(string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TimetableDataRow>>(_rows.Where(kvp => kvp.Key.Year == schoolYear).Select(kvp => kvp.Value).ToList());

        public Task UpsertAsync(
            string schoolYear,
            string cycleCode,
            string json,
            int? expectedRevision,
            string? expectedGenerationId = null,
            string? policyJson = null,
            string? newGenerationId = null,
            CancellationToken ct = default)
        {
            if (_rows.TryGetValue((schoolYear, cycleCode), out var existing))
            {
                if (expectedRevision.HasValue && existing.Revision != expectedRevision.Value)
                {
                    throw new TimetableConcurrencyException($"Expected {expectedRevision.Value}, actual {existing.Revision}");
                }

                if (!string.IsNullOrWhiteSpace(expectedGenerationId) && existing.GenerationId != expectedGenerationId)
                {
                    throw new TimetableConcurrencyException($"Expected {expectedGenerationId}, actual {existing.GenerationId}");
                }

                existing.Revision++;
                if (!string.IsNullOrWhiteSpace(newGenerationId))
                {
                    existing.GenerationId = newGenerationId;
                }
                else if (string.IsNullOrWhiteSpace(existing.GenerationId))
                {
                    existing.GenerationId = Guid.NewGuid().ToString();
                }

                existing.DataJson = json;
                existing.PolicyJson = policyJson ?? existing.PolicyJson;
                existing.UpdatedAt = DateTime.UtcNow;
            }
            else
            {
                if (expectedRevision.HasValue && expectedRevision.Value > 0)
                {
                    throw new TimetableConcurrencyException("Row not found");
                }

                if (!string.IsNullOrWhiteSpace(expectedGenerationId))
                {
                    throw new TimetableConcurrencyException("Row not found");
                }

                _rows[(schoolYear, cycleCode)] = new TimetableDataRow
                {
                    SchoolYear = schoolYear,
                    CycleCode = cycleCode,
                    Revision = 1,
                    GenerationId = !string.IsNullOrWhiteSpace(newGenerationId) ? newGenerationId : Guid.NewGuid().ToString(),
                    DataJson = json,
                    PolicyJson = policyJson,
                    UpdatedAt = DateTime.UtcNow,
                };
            }

            return Task.CompletedTask;
        }

        public Task UpsertAsync(string schoolYear, string cycleCode, string json, CancellationToken ct = default) =>
            UpsertAsync(schoolYear, cycleCode, json, null, null, null, null, ct);

        public Task DeleteAsync(string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            _rows.Remove((schoolYear, cycleCode));
            return Task.CompletedTask;
        }
    }
}
