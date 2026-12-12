using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Councils;
using Pencil2.Application.Grades;
using Pencil2.Application.StageRules;
using Pencil2.Application.Students;
using Pencil2.Application.Tests.Auth;
using Pencil2.Domain.Common;
using Pencil2.Domain.Councils;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.Application.Tests.Councils;

public sealed class ClassCouncilServiceTests
{
    private const string SchoolYear = "2026/2027";
    private const string Cycle = CycleCodes.Qualifiant;

    [Fact]
    public async Task ApprovalDetectsStaleCalculationInputsAndReturnsDiffWithoutWriting()
    {
        var actor = PrincipalActor();
        var repo = new InMemoryCouncilRepository();
        var grades = new MutableGradeList([Grade("S1", 12.0), Grade("S2", 14.0)]);
        var service = CreateService(actor, repo, grades);

        ClassCouncilLoadResult preview = await service.LoadSectionCouncilAsync(SchoolYear, "1", "2BACSPF-1");
        ClassCouncilStudentRowDto s1 = preview.Rows.Single(r => r.StudentCode == "S1");

        // Save draft at 12.0
        await service.SaveDraftReviewAsync(new SaveClassCouncilReviewRequest(
            SchoolYear, "1", "2BACSPF-1", "S1", null, "تنويه", null, null));

        // Grade changes after preview/review!
        grades.Rows[0] = Grade("S1", 16.5);

        ApproveClassCouncilResult approval = await service.ApproveDecisionsAsync(new ApproveClassCouncilRequest(
            SchoolYear,
            "1",
            "2BACSPF-1",
            [new ApproveClassCouncilStudentInput("S1", s1.LiveInputSnapshotHash, DecisionLabel: "تنويه")]));

        Assert.False(approval.Succeeded);
        ClassCouncilApprovalConflict conflict = Assert.Single(approval.Conflicts);
        Assert.Equal("S1", conflict.StudentCode);
        Assert.Contains(conflict.Diffs, d => d.FieldLabel.Contains("الدورة 1") && d.SavedValue == "12.00" && d.CurrentValue == "16.50");
        Assert.Equal(ClassCouncilDecisionStatus.Draft, repo.Decisions.Single().Status);

        // Refresh preview and confirm updated inputs -> draft recovery approval succeeds cleanly
        ClassCouncilLoadResult refreshed = await service.LoadSectionCouncilAsync(SchoolYear, "1", "2BACSPF-1");
        ClassCouncilStudentRowDto refreshedS1 = refreshed.Rows.Single(r => r.StudentCode == "S1");
        ApproveClassCouncilResult recovered = await service.ApproveDecisionsAsync(new ApproveClassCouncilRequest(
            SchoolYear,
            "1",
            "2BACSPF-1",
            [new ApproveClassCouncilStudentInput("S1", refreshedS1.LiveInputSnapshotHash, DecisionLabel: "لوحة الشرف")]));

        Assert.True(recovered.Succeeded);
        ClassCouncilDecision approved = repo.Decisions.Single(d => d.StudentCode == "S1");
        Assert.Equal(ClassCouncilDecisionStatus.Approved, approved.Status);
        Assert.Equal(16.5, approved.Term1Average);
        Assert.Equal("لوحة الشرف", approved.DecisionLabel);
        Assert.Equal(refreshedS1.LiveInputSnapshotHash, approved.InputSnapshotHash);
    }

    [Fact]
    public async Task ApprovalRejectsHigherPrecisionGradeChangesWhenDisplayedRankIsStable()
    {
        var actor = PrincipalActor();
        var repo = new InMemoryCouncilRepository();
        var grades = new MutableGradeList(
        [
            Grade("S1", 10.001, "الرياضيات (فرض 1)", 11),
            Grade("S1", 10.006, "الرياضيات (فرض 2)", 12),
            Grade("S2", 9.0, id: 21),
        ]);
        ClassCouncilService service = CreateService(actor, repo, grades);

        ClassCouncilStudentRowDto preview = (await service.LoadSectionCouncilAsync(
            SchoolYear, "1", "2BACSPF-1")).Rows.Single(r => r.StudentCode == "S1");
        Assert.Equal("10.00", preview.Term1Text);
        Assert.Equal(1, preview.ClassRank);

        grades.Rows[0] = Grade("S1", 10.004, "الرياضيات (فرض 1)", 11);
        grades.Rows[1] = Grade("S1", 10.014, "الرياضيات (فرض 2)", 12);

        ApproveClassCouncilResult stale = await service.ApproveDecisionsAsync(
            new ApproveClassCouncilRequest(
                SchoolYear,
                "1",
                "2BACSPF-1",
                [new ApproveClassCouncilStudentInput(
                    "S1",
                    preview.LiveInputSnapshotHash,
                    DecisionLabel: "تشجيع")]));

        Assert.False(stale.Succeeded);
        Assert.Single(stale.Conflicts);
        Assert.Empty(repo.Decisions);

        ClassCouncilStudentRowDto refreshed = (await service.LoadSectionCouncilAsync(
            SchoolYear, "1", "2BACSPF-1")).Rows.Single(r => r.StudentCode == "S1");
        Assert.Equal("10.01", refreshed.Term1Text);
        Assert.Equal(1, refreshed.ClassRank);
        Assert.NotEqual(preview.LiveInputSnapshotHash, refreshed.LiveInputSnapshotHash);

        ApproveClassCouncilResult approved = await service.ApproveDecisionsAsync(
            new ApproveClassCouncilRequest(
                SchoolYear,
                "1",
                "2BACSPF-1",
                [new ApproveClassCouncilStudentInput(
                    "S1",
                    refreshed.LiveInputSnapshotHash,
                    DecisionLabel: "تشجيع")]));

        Assert.True(approved.Succeeded);
        ClassCouncilDecision decision = Assert.Single(repo.Decisions);
        Assert.Equal(10.01, decision.Term1Average);
        Assert.Equal(refreshed.LiveInputSnapshotHash, decision.InputSnapshotHash);
    }

    [Fact]
    public async Task ApprovedDecisionIsImmutableOnRecalculationAndReproducesFrozenSnapshot()
    {
        var actor = PrincipalActor();
        var repo = new InMemoryCouncilRepository();
        var grades = new MutableGradeList([Grade("S1", 15.0)]);
        var service = CreateService(actor, repo, grades);

        ClassCouncilLoadResult preview = await service.LoadSectionCouncilAsync(SchoolYear, "1", "2BACSPF-1");
        ClassCouncilStudentRowDto s1 = preview.Rows.Single(r => r.StudentCode == "S1");

        ApproveClassCouncilResult approval = await service.ApproveDecisionsAsync(new ApproveClassCouncilRequest(
            SchoolYear,
            "1",
            "2BACSPF-1",
            [new ApproveClassCouncilStudentInput("S1", s1.LiveInputSnapshotHash, DecisionLabel: "لوحة الشرف")]));

        Assert.True(approval.Succeeded);

        // Grades later change in DB!
        grades.Rows[0] = Grade("S1", 8.0);

        // Recalculation flags stale inputs, does NOT overwrite approved decision
        ClassCouncilLoadResult reloaded = await service.LoadSectionCouncilAsync(SchoolYear, "1", "2BACSPF-1");
        ClassCouncilStudentRowDto reloadedS1 = reloaded.Rows.Single(r => r.StudentCode == "S1");
        Assert.True(reloadedS1.HasStaleInputs);
        Assert.Equal(ClassCouncilDecisionStatus.Approved, reloadedS1.DecisionState);
        Assert.Equal("لوحة الشرف", reloadedS1.DecisionLabel);

        // Draft save cannot overwrite approved decision
        await Assert.ThrowsAsync<BusinessRuleException>(() => service.SaveDraftReviewAsync(
            new SaveClassCouncilReviewRequest(SchoolYear, "1", "2BACSPF-1", "S1", null, "إنذار", null, null)));

        // Reprints reproduce the frozen approved snapshot (15.00, NOT 8.00)
        IReadOnlyList<ClassCouncilStudentRowDto> printable =
            await service.GetPrintableRowsAsync(SchoolYear, "1", "2BACSPF-1", reloaded.Rows);
        ClassCouncilStudentRowDto printed = printable.Single(r => r.StudentCode == "S1");
        Assert.Equal("15.00", printed.Term1Text);
        Assert.Equal("لوحة الشرف", printed.DecisionLabel);
    }

    [Fact]
    public async Task AuthorizedRevisionSupersedesApprovedDecisionAndTracksRevisionHistory()
    {
        var actor = PrincipalActor();
        var repo = new InMemoryCouncilRepository();
        var grades = new MutableGradeList([Grade("S1", 15.0)]);
        var service = CreateService(actor, repo, grades);

        ClassCouncilLoadResult preview = await service.LoadSectionCouncilAsync(SchoolYear, "1", "2BACSPF-1");
        await service.ApproveDecisionsAsync(new ApproveClassCouncilRequest(
            SchoolYear,
            "1",
            "2BACSPF-1",
            [new ApproveClassCouncilStudentInput("S1", preview.Rows.Single(r => r.StudentCode == "S1").LiveInputSnapshotHash, DecisionLabel: "تشجيع")]));

        ClassCouncilDecision revised = await service.CreateRevisionAsync(new ReviseClassCouncilDecisionRequest(
            SchoolYear,
            "1",
            "2BACSPF-1",
            "S1",
            null,
            "لوحة الشرف",
            null,
            null,
            "تصحيح قرار المجلس بعد المداولة التكميلية",
            preview.Rows.Single(r => r.StudentCode == "S1").LiveInputSnapshotHash));

        Assert.Equal(2, revised.Revision);
        Assert.Equal(ClassCouncilDecisionStatus.Approved, revised.Status);
        Assert.True(revised.IsCurrent);
        Assert.Equal(2, repo.Decisions.Count);
        Assert.Equal(ClassCouncilDecisionStatus.Superseded, repo.Decisions[0].Status);
        Assert.False(repo.Decisions[0].IsCurrent);
    }

    [Fact]
    public async Task DirectApprovalWithoutDraftDetectsPeerGradeChangeAlteringSectionRankAndWritesNothing()
    {
        var actor = PrincipalActor();
        var repo = new InMemoryCouncilRepository();
        var grades = new MutableGradeList([Grade("S1", 15.0), Grade("S2", 12.0)]);
        ClassCouncilService service = CreateService(actor, repo, grades);

        ClassCouncilLoadResult preview = await service.LoadSectionCouncilAsync(
            SchoolYear, "1", "2BACSPF-1");
        ClassCouncilStudentRowDto s1 = preview.Rows.Single(r => r.StudentCode == "S1");
        Assert.Equal(1, s1.ClassRank);

        grades.Rows[1] = Grade("S2", 18.0);

        ApproveClassCouncilResult approval = await service.ApproveDecisionsAsync(
            new ApproveClassCouncilRequest(
                SchoolYear,
                "1",
                "2BACSPF-1",
                [new ApproveClassCouncilStudentInput(
                    "S1",
                    s1.LiveInputSnapshotHash,
                    DecisionLabel: "لوحة الشرف")]));

        Assert.False(approval.Succeeded);
        Assert.Equal(0, approval.ApprovedCount);
        ClassCouncilApprovalConflict conflict = Assert.Single(approval.Conflicts);
        Assert.Equal("S1", conflict.StudentCode);
        Assert.NotEmpty(conflict.Diffs);
        Assert.Empty(repo.Decisions);

        ClassCouncilLoadResult refreshed = await service.LoadSectionCouncilAsync(
            SchoolYear, "1", "2BACSPF-1");
        ClassCouncilStudentRowDto refreshedS1 =
            refreshed.Rows.Single(r => r.StudentCode == "S1");
        ApproveClassCouncilResult recovered = await service.ApproveDecisionsAsync(
            new ApproveClassCouncilRequest(
                SchoolYear,
                "1",
                "2BACSPF-1",
                [new ApproveClassCouncilStudentInput(
                    "S1",
                    refreshedS1.LiveInputSnapshotHash,
                    DecisionLabel: "لوحة الشرف")]));

        Assert.True(recovered.Succeeded);
        Assert.Equal(2, Assert.Single(repo.Decisions).ClassRank);
    }

    [Fact]
    public async Task DraftBackedApprovalDetectsPeerSectionRankTieAndCohortSizeChangesWithExplicitDiffs()
    {
        var actor = PrincipalActor();

        var rankRepo = new InMemoryCouncilRepository();
        var rankGrades = new MutableGradeList([Grade("S1", 15.0), Grade("S2", 12.0)]);
        ClassCouncilService rankService = CreateService(actor, rankRepo, rankGrades);
        ClassCouncilStudentRowDto rankPreview = (await rankService.LoadSectionCouncilAsync(
            SchoolYear, "1", "2BACSPF-1")).Rows.Single(r => r.StudentCode == "S1");
        await rankService.SaveDraftReviewAsync(new SaveClassCouncilReviewRequest(
            SchoolYear, "1", "2BACSPF-1", "S1", null, "تشجيع", null, null));
        rankGrades.Rows[1] = Grade("S2", 18.0);

        ApproveClassCouncilResult rankApproval = await rankService.ApproveDecisionsAsync(
            new ApproveClassCouncilRequest(
                SchoolYear,
                "1",
                "2BACSPF-1",
                [new ApproveClassCouncilStudentInput("S1", rankPreview.LiveInputSnapshotHash)]));

        Assert.False(rankApproval.Succeeded);
        Assert.Contains(
            Assert.Single(rankApproval.Conflicts).Diffs,
            d => d.FieldLabel == "رتبة القسم"
                && d.SavedValue == "1 / 2"
                && d.CurrentValue == "2 / 2");
        Assert.Equal(ClassCouncilDecisionStatus.Draft, Assert.Single(rankRepo.Decisions).Status);

        var tieRepo = new InMemoryCouncilRepository();
        var tieGrades = new MutableGradeList([Grade("S1", 15.0), Grade("S2", 12.0)]);
        ClassCouncilService tieService = CreateService(actor, tieRepo, tieGrades);
        ClassCouncilStudentRowDto tiePreview = (await tieService.LoadSectionCouncilAsync(
            SchoolYear, "1", "2BACSPF-1")).Rows.Single(r => r.StudentCode == "S1");
        await tieService.SaveDraftReviewAsync(new SaveClassCouncilReviewRequest(
            SchoolYear, "1", "2BACSPF-1", "S1", null, "تشجيع", null, null));
        tieGrades.Rows[1] = Grade("S2", 15.0);

        ApproveClassCouncilResult tieApproval = await tieService.ApproveDecisionsAsync(
            new ApproveClassCouncilRequest(
                SchoolYear,
                "1",
                "2BACSPF-1",
                [new ApproveClassCouncilStudentInput("S1", tiePreview.LiveInputSnapshotHash)]));

        Assert.False(tieApproval.Succeeded);
        Assert.Contains(
            Assert.Single(tieApproval.Conflicts).Diffs,
            d => d.FieldLabel == "رتبة القسم"
                && d.SavedValue == "1 / 2"
                && d.CurrentValue == "1 / 2 (تعادل)");
        Assert.Equal(ClassCouncilDecisionStatus.Draft, Assert.Single(tieRepo.Decisions).Status);

        Student[] threeStudents =
        [
            Student("S1", "أحمد", "2BACSPF-1", "2BAC"),
            Student("S2", "سلمى", "2BACSPF-1", "2BAC"),
            Student("S3", "كريم", "2BACSPF-1", "2BAC"),
        ];
        var sizeRepo = new InMemoryCouncilRepository();
        var sizeGrades = new MutableGradeList([Grade("S1", 15.0), Grade("S2", 12.0)]);
        ClassCouncilService sizeService = CreateService(
            actor,
            sizeRepo,
            sizeGrades,
            students: threeStudents);
        ClassCouncilStudentRowDto sizePreview = (await sizeService.LoadSectionCouncilAsync(
            SchoolYear, "1", "2BACSPF-1")).Rows.Single(r => r.StudentCode == "S1");
        await sizeService.SaveDraftReviewAsync(new SaveClassCouncilReviewRequest(
            SchoolYear, "1", "2BACSPF-1", "S1", null, "تشجيع", null, null));
        sizeGrades.Rows.Add(Grade("S3", 10.0));

        ApproveClassCouncilResult sizeApproval = await sizeService.ApproveDecisionsAsync(
            new ApproveClassCouncilRequest(
                SchoolYear,
                "1",
                "2BACSPF-1",
                [new ApproveClassCouncilStudentInput("S1", sizePreview.LiveInputSnapshotHash)]));

        Assert.False(sizeApproval.Succeeded);
        Assert.Contains(
            Assert.Single(sizeApproval.Conflicts).Diffs,
            d => d.FieldLabel == "رتبة القسم"
                && d.SavedValue == "1 / 2"
                && d.CurrentValue == "1 / 3");
        Assert.Equal(ClassCouncilDecisionStatus.Draft, Assert.Single(sizeRepo.Decisions).Status);
    }

    [Fact]
    public async Task DraftBackedApprovalDetectsEducationLevelRankChangeFromPeerInAnotherSection()
    {
        var actor = PrincipalActor();
        var repo = new InMemoryCouncilRepository();
        Student[] students =
        [
            Student("S1", "أحمد", "2BACSPF-1", "2BAC"),
            Student("S2", "سلمى", "2BACSPF-1", "2BAC"),
            Student("S3", "كريم", "2BACSMA-1", "2BAC"),
        ];
        var grades = new MutableGradeList(
            [Grade("S1", 15.0), Grade("S2", 10.0), Grade("S3", 12.0)]);
        ClassCouncilService service = CreateService(actor, repo, grades, students: students);

        ClassCouncilStudentRowDto s1 = (await service.LoadSectionCouncilAsync(
            SchoolYear, "1", "2BACSPF-1")).Rows.Single(r => r.StudentCode == "S1");
        Assert.Equal(1, s1.LevelRank);
        Assert.Equal(3, s1.LevelCohortSize);
        await service.SaveDraftReviewAsync(new SaveClassCouncilReviewRequest(
            SchoolYear, "1", "2BACSPF-1", "S1", null, "تشجيع", null, null));
        grades.Rows[2] = Grade("S3", 18.0);

        ApproveClassCouncilResult approval = await service.ApproveDecisionsAsync(
            new ApproveClassCouncilRequest(
                SchoolYear,
                "1",
                "2BACSPF-1",
                [new ApproveClassCouncilStudentInput("S1", s1.LiveInputSnapshotHash)]));

        Assert.False(approval.Succeeded);
        Assert.Contains(
            Assert.Single(approval.Conflicts).Diffs,
            d => d.FieldLabel == "رتبة المستوى"
                && d.SavedValue == "1 / 3"
                && d.CurrentValue == "2 / 3");
        Assert.Equal(ClassCouncilDecisionStatus.Draft, Assert.Single(repo.Decisions).Status);
    }

    [Fact]
    public async Task CreateRevisionRejectsStaleCohortFingerprintAndSucceedsAfterPreviewRefresh()
    {
        var actor = PrincipalActor();
        var repo = new InMemoryCouncilRepository();
        var grades = new MutableGradeList([Grade("S1", 15.0), Grade("S2", 12.0)]);
        ClassCouncilService service = CreateService(actor, repo, grades);

        ClassCouncilStudentRowDto initial = (await service.LoadSectionCouncilAsync(
            SchoolYear, "1", "2BACSPF-1")).Rows.Single(r => r.StudentCode == "S1");
        ApproveClassCouncilResult approval = await service.ApproveDecisionsAsync(
            new ApproveClassCouncilRequest(
                SchoolYear,
                "1",
                "2BACSPF-1",
                [new ApproveClassCouncilStudentInput(
                    "S1",
                    initial.LiveInputSnapshotHash,
                    DecisionLabel: "تشجيع")]));
        Assert.True(approval.Succeeded);

        ClassCouncilStudentRowDto reviewed = (await service.LoadSectionCouncilAsync(
            SchoolYear, "1", "2BACSPF-1")).Rows.Single(r => r.StudentCode == "S1");
        grades.Rows[1] = Grade("S2", 18.0);

        BusinessRuleException stale = await Assert.ThrowsAsync<BusinessRuleException>(
            () => service.CreateRevisionAsync(new ReviseClassCouncilDecisionRequest(
                SchoolYear,
                "1",
                "2BACSPF-1",
                "S1",
                null,
                "لوحة الشرف",
                null,
                null,
                "مراجعة بعد تغير ترتيب الزملاء",
                reviewed.LiveInputSnapshotHash)));
        Assert.Equal(ClassCouncilService.RevisionStaleInputsErrorCode, stale.Code);
        Assert.Contains("أحمد", stale.Message);
        Assert.Contains("رتبة القسم", stale.Message);
        ClassCouncilDecision revision1 = Assert.Single(repo.Decisions);
        Assert.Equal(1, revision1.Revision);
        Assert.Equal(ClassCouncilDecisionStatus.Approved, revision1.Status);
        Assert.True(revision1.IsCurrent);

        ClassCouncilStudentRowDto refreshed = (await service.LoadSectionCouncilAsync(
            SchoolYear, "1", "2BACSPF-1")).Rows.Single(r => r.StudentCode == "S1");
        ClassCouncilDecision revision2 = await service.CreateRevisionAsync(
            new ReviseClassCouncilDecisionRequest(
                SchoolYear,
                "1",
                "2BACSPF-1",
                "S1",
                null,
                "لوحة الشرف",
                null,
                null,
                "مراجعة بعد تغير ترتيب الزملاء",
                refreshed.LiveInputSnapshotHash));

        Assert.Equal(2, revision2.Revision);
        Assert.Equal(2, revision2.ClassRank);
        Assert.Equal(2, repo.Decisions.Count);
        Assert.Equal(ClassCouncilDecisionStatus.Superseded, repo.Decisions[0].Status);
        Assert.False(repo.Decisions[0].IsCurrent);
    }

    [Theory]
    [InlineData(false, "معدل الدورة 1", "15.00", "16.00")]
    [InlineData(true, "رتبة القسم", "1 / 2", "2 / 2")]
    public async Task LegacyUnprefixedV1PersistedDecisionRemainsNotStaleUntilOwnInputOrRankChanges(
        bool peerGradeChanged, string changedField, string savedValue, string currentValue)
    {
        var actor = PrincipalActor();
        var repo = new InMemoryCouncilRepository();
        var grades = new MutableGradeList([Grade("S1", 15.0), Grade("S2", 12.0)]);
        ClassCouncilService service = CreateService(
            actor,
            repo,
            grades,
            out ClassResultsCalculationService calculation);

        ClassCohortResultsOutput computed = await calculation.ComputeCohortCouncilResultsAsync(
            new ClassCohortResultsQuery(SchoolYear, Cycle, "1", "2BACSPF-1"));
        ComputedCohortStudentResult computedS1 =
            computed.Rows.Single(r => r.Student.StudentCode == "S1");
        ClassCouncilLoadResult preview = await service.LoadSectionCouncilAsync(
            SchoolYear, "1", "2BACSPF-1");
        ClassCouncilStudentRowDto previewS1 = preview.Rows.Single(r => r.StudentCode == "S1");
        ApproveClassCouncilResult approval = await service.ApproveDecisionsAsync(
            new ApproveClassCouncilRequest(
                SchoolYear,
                "1",
                "2BACSPF-1",
                [new ApproveClassCouncilStudentInput(
                    "S1",
                    previewS1.LiveInputSnapshotHash,
                    DecisionLabel: "تشجيع")]));
        Assert.True(approval.Succeeded);
        ClassCouncilDecision approved = Assert.Single(repo.Decisions);
        ClassCouncilSnapshotPayload snapshot = Assert.IsType<ClassCouncilSnapshotPayload>(
            ClassCouncilSnapshotPayload.Deserialize(approved.SnapshotJson));
        // Model a pre-upgrade row with the v1 digest in both persisted locations.
        approved.InputSnapshotHash = computedS1.Student.InputSnapshotHash;
        (string legacyJson, string legacyHash) = ClassCouncilSnapshotPayload.SerializeAndHash(
            snapshot with { InputSnapshotHash = approved.InputSnapshotHash });
        approved.SnapshotJson = legacyJson;
        approved.SnapshotHash = legacyHash;

        ClassCouncilLoadResult legacyPreview = await service.LoadSectionCouncilAsync(
            SchoolYear, "1", "2BACSPF-1");
        ClassCouncilStudentRowDto legacyS1 =
            legacyPreview.Rows.Single(r => r.StudentCode == "S1");
        Assert.False(legacyS1.HasStaleInputs);
        Assert.Empty(legacyS1.InputDiffs);

        grades.Rows[peerGradeChanged ? 1 : 0] =
            peerGradeChanged ? Grade("S2", 18.0) : Grade("S1", 16.0);
        ClassCouncilLoadResult changedPreview = await service.LoadSectionCouncilAsync(
            SchoolYear, "1", "2BACSPF-1");
        ClassCouncilStudentRowDto changedS1 = changedPreview.Rows.Single(r => r.StudentCode == "S1");
        Assert.True(changedS1.HasStaleInputs);
        Assert.Contains(
            changedS1.InputDiffs,
            d => d.FieldLabel == changedField
                && d.SavedValue == savedValue
                && d.CurrentValue == currentValue);

        IReadOnlyList<ClassCouncilStudentRowDto> printable =
            await service.GetPrintableRowsAsync(SchoolYear, "1", "2BACSPF-1", changedPreview.Rows);
        ClassCouncilStudentRowDto printed = printable.Single(r => r.StudentCode == "S1");
        Assert.Equal("15.00", printed.Term1Text);
        Assert.Equal(1, printed.ClassRank);
        Assert.Equal(legacyJson, approved.SnapshotJson);
        Assert.Equal(legacyHash, approved.SnapshotHash);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HistoricalHigherPrecisionFingerprintIsSurfacedAsStaleWithoutChangingFrozenSnapshot(
        bool unprefixed)
    {
        var actor = PrincipalActor();
        var legacyGrades = new MutableGradeList([Grade("S1", 10.0), Grade("S2", 9.0)]);
        ClassCouncilService legacyService = CreateService(
            actor,
            new InMemoryCouncilRepository(),
            legacyGrades,
            out ClassResultsCalculationService legacyCalculation);
        ComputedCohortStudentResult historical = (await legacyCalculation
                .ComputeCohortCouncilResultsAsync(
                    new ClassCohortResultsQuery(SchoolYear, Cycle, "1", "2BACSPF-1")))
            .Rows.Single(r => r.Student.StudentCode == "S1");
        string historicalHash = unprefixed
            ? historical.Student.InputSnapshotHash
            : historical.TermInputSnapshotHash;

        var repo = new InMemoryCouncilRepository();
        var grades = new MutableGradeList([Grade("S1", 10.001), Grade("S2", 9.0)]);
        ClassCouncilService service = CreateService(actor, repo, grades);
        ClassCouncilStudentRowDto preview = (await service.LoadSectionCouncilAsync(
            SchoolYear, "1", "2BACSPF-1")).Rows.Single(r => r.StudentCode == "S1");
        Assert.Equal("10.00", preview.Term1Text);
        Assert.True((await service.ApproveDecisionsAsync(
            new ApproveClassCouncilRequest(
                SchoolYear,
                "1",
                "2BACSPF-1",
                [new ApproveClassCouncilStudentInput(
                    "S1",
                    preview.LiveInputSnapshotHash,
                    DecisionLabel: "تشجيع")]))).Succeeded);

        ClassCouncilDecision approved = Assert.Single(repo.Decisions);
        ClassCouncilSnapshotPayload snapshot = Assert.IsType<ClassCouncilSnapshotPayload>(
            ClassCouncilSnapshotPayload.Deserialize(approved.SnapshotJson));
        approved.InputSnapshotHash = historicalHash;
        (approved.SnapshotJson, approved.SnapshotHash) =
            ClassCouncilSnapshotPayload.SerializeAndHash(
                snapshot with { InputSnapshotHash = historicalHash });
        string frozenJson = approved.SnapshotJson;
        string frozenHash = approved.SnapshotHash;

        ClassCouncilLoadResult reloaded = await service.LoadSectionCouncilAsync(
            SchoolYear, "1", "2BACSPF-1");
        ClassCouncilStudentRowDto live = reloaded.Rows.Single(r => r.StudentCode == "S1");
        Assert.True(live.HasStaleInputs);
        Assert.Contains(
            live.InputDiffs,
            d => d.FieldLabel == "مدخلات النقط التفصيلية"
                && d.SavedValue != d.CurrentValue);

        ClassCouncilStudentRowDto printed = (await service.GetPrintableRowsAsync(
            SchoolYear, "1", "2BACSPF-1", reloaded.Rows))
            .Single(r => r.StudentCode == "S1");
        Assert.Equal("10.00", printed.Term1Text);
        Assert.Equal(frozenJson, approved.SnapshotJson);
        Assert.Equal(frozenHash, approved.SnapshotHash);
    }

    [Fact]
    public async Task BlankOrNullExpectedFingerprintReturnsConflictWithoutThrowing()
    {
        var actor = PrincipalActor();
        var repo = new InMemoryCouncilRepository();
        var grades = new MutableGradeList([Grade("S1", 15.0), Grade("S2", 12.0)]);
        ClassCouncilService service = CreateService(actor, repo, grades);

        foreach (string? expected in new string?[] { "", "   ", null })
        {
            ApproveClassCouncilResult approval = await service.ApproveDecisionsAsync(
                new ApproveClassCouncilRequest(
                    SchoolYear,
                    "1",
                    "2BACSPF-1",
                    [new ApproveClassCouncilStudentInput(
                        "S1",
                        expected!,
                        DecisionLabel: "تشجيع")]));

            Assert.False(approval.Succeeded);
            Assert.Equal("S1", Assert.Single(approval.Conflicts).StudentCode);
            Assert.Contains(
                Assert.Single(approval.Conflicts).Diffs,
                d => d.SavedValue == "—");
        }

        Assert.Empty(repo.Decisions);

        ClassCouncilStudentRowDto validPreview = (await service.LoadSectionCouncilAsync(
            SchoolYear, "1", "2BACSPF-1")).Rows.Single(r => r.StudentCode == "S1");
        ApproveClassCouncilResult seedApproval = await service.ApproveDecisionsAsync(
            new ApproveClassCouncilRequest(
                SchoolYear,
                "1",
                "2BACSPF-1",
                [new ApproveClassCouncilStudentInput(
                    "S1",
                    validPreview.LiveInputSnapshotHash,
                    DecisionLabel: "تشجيع")]));
        Assert.True(seedApproval.Succeeded);

        foreach (string? expected in new string?[] { "", "   ", null })
        {
            BusinessRuleException stale = await Assert.ThrowsAsync<BusinessRuleException>(
                () => service.CreateRevisionAsync(new ReviseClassCouncilDecisionRequest(
                    SchoolYear,
                    "1",
                    "2BACSPF-1",
                    "S1",
                    null,
                    "لوحة الشرف",
                    "تحديث",
                    null,
                    "مراجعة مع بصمة فارغة",
                    expected!)));
            Assert.Equal(ClassCouncilService.RevisionStaleInputsErrorCode, stale.Code);
            Assert.Contains("أحمد", stale.Message);
            Assert.Contains("—", stale.Message);
        }

        Assert.Single(repo.Decisions);
    }

    [Fact]
    public async Task ClosedYearBlocksReviewAndApprovalViaAcademicWriteGuard()
    {
        var actor = PrincipalActor();
        var repo = new InMemoryCouncilRepository();
        var grades = new MutableGradeList([Grade("S1", 15.0)]);
        var closedSnapshot = new ClosedCalendarSnapshot();
        var guard = new AcademicWriteGuard(actor, closedSnapshot, new FixedClock());
        var service = CreateService(actor, repo, grades, guard);

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() => service.SaveDraftReviewAsync(
            new SaveClassCouncilReviewRequest(SchoolYear, "1", "2BACSPF-1", "S1", null, "تشجيع", null, null)));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);
    }

    [Fact]
    public async Task TeacherRoleCannotReviewOrApproveClassCouncil()
    {
        var teacherActor = new StubActorProvider(new ActorContext(5, Cycle, new HashSet<string> { Roles.Specialiste }));
        var repo = new InMemoryCouncilRepository();
        var grades = new MutableGradeList([Grade("S1", 15.0)]);
        var service = CreateService(teacherActor, repo, grades);

        await Assert.ThrowsAsync<AuthorizationException>(() => service.SaveDraftReviewAsync(
            new SaveClassCouncilReviewRequest(SchoolYear, "1", "2BACSPF-1", "S1", null, "تشجيع", null, null)));
        await Assert.ThrowsAsync<AuthorizationException>(() => service.ApproveDecisionsAsync(
            new ApproveClassCouncilRequest(SchoolYear, "1", "2BACSPF-1", [new ApproveClassCouncilStudentInput("S1", "abc", DecisionLabel: "تشجيع")])));
    }

    private static StubActorProvider PrincipalActor() =>
        new(new ActorContext(1, Cycle, new HashSet<string> { Roles.Directeur }, Username: "principal"));

    private static ClassCouncilService CreateService(
        IActorProvider actor,
        InMemoryCouncilRepository repo,
        MutableGradeList grades,
        IAcademicWriteGuard? guard = null,
        IReadOnlyList<Student>? students = null) =>
        CreateService(actor, repo, grades, out _, guard, students);

    private static ClassCouncilService CreateService(
        IActorProvider actor,
        InMemoryCouncilRepository repo,
        MutableGradeList grades,
        out ClassResultsCalculationService calculation,
        IAcademicWriteGuard? guard = null,
        IReadOnlyList<Student>? students = null)
    {
        var clock = new FixedClock();
        students ??=
        [
            Student("S1", "أحمد", "2BACSPF-1", "2BAC"),
            Student("S2", "سلمى", "2BACSPF-1", "2BAC"),
        ];
        repo.Enrollments.AddRange(students);

        calculation = new ClassResultsCalculationService(
            grades,
            new ActiveRuleStore(),
            new FakeStudentRepository(students),
            new FakeSectionLevels(students),
            clock);

        return new ClassCouncilService(calculation, repo, actor, guard, clock);
    }

    private static Student Student(string code, string name, string section, string level) => new()
    {
        Id = int.Parse(code[1..], System.Globalization.CultureInfo.InvariantCulture),
        Code = code,
        FullName = name,
        Section = section,
        Level = level,
        SchoolYear = SchoolYear,
        CycleCode = Cycle,
        Status = StudentStatus.Active,
    };

    private static GradeRecord Grade(
        string studentCode,
        double grade,
        string subject = "الرياضيات",
        int? id = null) => new()
    {
        Id = id ?? int.Parse(studentCode[1..], System.Globalization.CultureInfo.InvariantCulture),
        SchoolYear = SchoolYear,
        CycleCode = Cycle,
        StudentCode = studentCode,
        Subject = subject,
        Semester = "1",
        Grade = grade,
    };

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class ClosedCalendarSnapshot : ISchoolYearCalendarSnapshot
    {
        public bool IsClosed(string schoolYear) => true;
    }

    private sealed class MutableGradeList(IEnumerable<GradeRecord> initial) : IGradeStore
    {
        public List<GradeRecord> Rows { get; } = [.. initial];
        public Task<GradePage> ListAsync(GradeFilter filter, CancellationToken ct = default) => Task.FromResult(new GradePage { Total = Rows.Count, Rows = Rows });
        public Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>(Rows.Where(r => r.StudentCode == studentCode).ToList());
        public Task<IReadOnlyList<GradeRecord>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>(Rows);
        public Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(GradeFilter filter, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>([]);
        public Task SaveAsync(GradeRecord record, string? actor, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SaveManyAsync(IReadOnlyList<GradeRecord> records, string? actor, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteAsync(int id, string? actor, string? reason, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class ActiveRuleStore : IStageRuleSetStore
    {
        private static readonly RuleSetPayload Payload = new()
        {
            RuleSet = new StageRuleSet { Id = 1, Revision = 1, SchoolYear = SchoolYear, Status = RuleSetStatuses.Active },
            CalculationPolicy = CalculationPolicy.Legacy(1, 1, Cycle),
            Coefficients =
            [
                new CoefficientRuleRow { RuleSetId = 1, CycleCode = Cycle, LevelCode = "*", StreamCode = "*", SubjectCode = "MATH", Coefficient = 3 },
            ],
        };

        public Task<RuleSetPayload?> GetActiveAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult<RuleSetPayload?>(Payload);
        public Task<RuleSetPayload?> GetForCalculationAsync(string schoolYear, string cycleCode, DateOnly referenceDate, CancellationToken ct = default) => Task.FromResult<RuleSetPayload?>(Payload);
    }

    private sealed class FakeSectionLevels(IReadOnlyList<Student> students) : ISectionLevelProvider
    {
        public Task<IReadOnlyDictionary<string, string>> GetLevelsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<string, string>>(students
                .Where(s => !string.IsNullOrWhiteSpace(s.Section) && !string.IsNullOrWhiteSpace(s.Level))
                .GroupBy(s => s.Section!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    g => g.Key,
                    g => g.First().Level!,
                    StringComparer.OrdinalIgnoreCase));
    }

    private sealed class FakeStudentRepository(IReadOnlyList<Student> students) : IStudentRepository
    {
        public Task<IReadOnlyList<Student>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult(students);
        public Task<(IReadOnlyList<Student> Rows, int Total)> ListPagedAsync(string schoolYear, string cycleCode, int pageSize, int offset, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<Student>> GetActiveCodesAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Student?> GetByCodeAsync(string code, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Student?> GetByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<Student>> SearchAsync(string schoolYear, string cycleCode, string name, string className, string code, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<long> InsertAsync(Student student, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<BulkUpsertResult> UpsertBulkAsync(IReadOnlyList<StudentBulkUpsert> items, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> UpdateFieldsAsync(long id, string cycleCode, IReadOnlyDictionary<string, object?> fields, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> SoftDeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> SoftDeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<StudentsByStatusResult> GetByStatusAsync(string schoolYear, string cycleCode, string status, string section, string searchTerm, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> UpdateStatusBulkAsync(IReadOnlyList<(long StudentId, string Status)> items, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<CodeIndexEntry>> ListCodeIndexAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<string, string>> ListCodeCyclesAsync(string schoolYear, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> ExistsInAnyCycleAsync(string studentCode, string schoolYear, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<StudentMovementRow>> ListMovementsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<MovementStats> GetMovementStatsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task InsertMovementAsync(StudentMovement movement, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> UpdateSectionAsync(long id, string cycleCode, string section, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> UpdateStatusAsync(long id, string cycleCode, StudentStatus status, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<StudentFileRow>> ListFilesByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SetDocumentStatusAsync(string studentCode, string schoolYear, string cycleCode, string docKey, bool isPresent, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<FilesBulkResult> UpsertFilesBulkAsync(IReadOnlyList<FileUpsertItem> items, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> CountTotalAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<(string? Gender, int Count)>> CountByGenderAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<(string? Section, int Count)>> CountBySectionAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<(string Section, string? Level)>> ListSectionLevelsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<string>> ListSchoolYearsAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class InMemoryCouncilRepository : IClassCouncilRepository
    {
        private int _nextId = 1;
        public List<ClassCouncilDecision> Decisions { get; } = [];
        public List<Student> Enrollments { get; } = [];

        public Task<IReadOnlyList<ClassCouncilDecision>> ListByScopeAsync(
            string schoolYear, string cycleCode, string termCode, string? sectionCode = null, bool includeSuperseded = false, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ClassCouncilDecision>>(Decisions.Where(d =>
                d.SchoolYear == schoolYear
                && d.CycleCode == cycleCode
                && d.TermCode == termCode
                && (sectionCode is null || d.SectionCode == sectionCode)
                && (includeSuperseded || d.IsCurrent)).ToList());

        public Task<ClassCouncilDecision?> GetCurrentAsync(
            string schoolYear, string cycleCode, string termCode, string studentCode, CancellationToken ct = default) =>
            Task.FromResult(Decisions.FirstOrDefault(d =>
                d.SchoolYear == schoolYear && d.CycleCode == cycleCode && d.TermCode == termCode
                && d.StudentCode == studentCode && d.IsCurrent));

        public Task<IReadOnlyList<ClassCouncilDecision>> ListHistoryForStudentsAsync(
            IReadOnlyCollection<string> studentCodes, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ClassCouncilDecision>>(Decisions.Where(d => d.CycleCode == cycleCode && studentCodes.Contains(d.StudentCode)).ToList());

        public Task<IReadOnlyList<Student>> ListEnrollmentsForStudentsAsync(
            IReadOnlyCollection<string> studentCodes, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Student>>(Enrollments.Where(s => s.CycleCode == cycleCode && studentCodes.Contains(s.Code)).ToList());

        public Task<ClassCouncilDecision> UpsertDraftAsync(ClassCouncilDecision draft, CancellationToken ct = default)
        {
            if (draft.Id == 0)
            {
                draft.Id = _nextId++;
                Decisions.Add(draft);
            }
            return Task.FromResult(draft);
        }

        public Task ApproveBatchAsync(IReadOnlyList<ClassCouncilDecision> decisionsToApprove, CancellationToken ct = default)
        {
            foreach (ClassCouncilDecision item in decisionsToApprove)
            {
                if (item.Id == 0)
                {
                    item.Id = _nextId++;
                    Decisions.Add(item);
                }
            }
            return Task.CompletedTask;
        }

        public Task<ClassCouncilDecision> SupersedeAndCreateRevisionAsync(
            int approvedDecisionId, ClassCouncilDecision newRevision, CancellationToken ct = default)
        {
            ClassCouncilDecision current = Decisions.Single(d => d.Id == approvedDecisionId);
            current.Status = ClassCouncilDecisionStatus.Superseded;
            current.IsCurrent = false;
            newRevision.Id = _nextId++;
            newRevision.SupersedesDecisionId = approvedDecisionId;
            Decisions.Add(newRevision);
            return Task.FromResult(newRevision);
        }
    }
}
