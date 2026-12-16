using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Councils;
using Pencil2.Application.Profile;
using Pencil2.Application.Tests.Auth;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Profile;
using Xunit;

namespace Pencil2.Application.Tests.Profile;

public sealed class OrientationWorkflowTests
{
    private const string OpenYear = "2026/2027";
    private const string ClosedYear = "2025/2026";
    private const string Collegial = CycleCodes.Collegial;
    private const string CurrentSchool = "إعدادية ابن سيناء";

    [Fact]
    public async Task SaveChoicesAndApproveRespectPermissionsAndClosedYear()
    {
        var repo = new InMemoryOrientationRepo();
        // Surveillant saves choices (OrientationWrite) but cannot approve (no OrientationApprove).
        var specialistActor = new ActorContext(2, Collegial, new HashSet<string> { Roles.Surveillant }, "surveillant");
        var principalActor = new ActorContext(1, Collegial, new HashSet<string> { Roles.Directeur }, "principal");
        var viewerActor = new ActorContext(3, Collegial, new HashSet<string> { Roles.Specialiste }, "viewer");

        var clock = new FixedClock(new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero));
        var openSnapshot = new ClosedYearSnapshot();
        var closedSnapshot = new ClosedYearSnapshot(OpenYear);

        // Viewer cannot save choices.
        var viewerSvc = new OrientationService(repo, new StubActorProvider(viewerActor), new AcademicWriteGuard(new StubActorProvider(viewerActor), openSnapshot, clock), clock: clock);
        await Assert.ThrowsAsync<AuthorizationException>(() => viewerSvc.SaveChoicesAsync(
            new SaveOrientationChoicesRequest("S1", OpenYear, "3APIC", [new OrientationChoiceEntry(1, "TCS", CurrentSchool)])));

        // Surveillant can save choices in open year, but cannot approve decisions.
        var specialistSvc = new OrientationService(repo, new StubActorProvider(specialistActor), new AcademicWriteGuard(new StubActorProvider(specialistActor), openSnapshot, clock), clock: clock);
        OrientationOperationOutcome saved = await specialistSvc.SaveChoicesAsync(
            new SaveOrientationChoicesRequest("S1", OpenYear, "3APIC", [new OrientationChoiceEntry(1, "TCS", "ثانوية النهضة")]));
        Assert.True(saved.Ok);

        await Assert.ThrowsAsync<AuthorizationException>(() => specialistSvc.ApproveDecisionAsync(
            new ApproveOrientationDecisionRequest("S1", OpenYear, "TCS", "ثانوية النهضة")));

        // Closed year blocks both SaveChoices and ApproveDecision with YEAR_CLOSED.
        var principalProvider = new StubActorProvider(principalActor);
        var closedPrincipalSvc = new OrientationService(repo, principalProvider, new AcademicWriteGuard(principalProvider, closedSnapshot, clock), clock: clock);

        BusinessRuleException closedEx = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            closedPrincipalSvc.ApproveDecisionAsync(new ApproveOrientationDecisionRequest("S1", OpenYear, "TCS", CurrentSchool)));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, closedEx.Code);

        // Approving in open year works and attaches council summary when reader is provided.
        var councilReader = new StubCouncilSummaryReader(new Dictionary<string, StudentCouncilDecisionSummary>
        {
            ["S1"] = new("S1", "2", "PASS", "ينتقل", "approved", new DateTime(2027, 6, 10, 0, 0, 0, DateTimeKind.Utc)),
        });
        var svcWithCouncil = new OrientationService(repo, principalProvider, new AcademicWriteGuard(principalProvider, openSnapshot, clock), councilReader, clock);

        OrientationOperationOutcome approved = await svcWithCouncil.ApproveDecisionAsync(
            new ApproveOrientationDecisionRequest("S1", OpenYear, "TCS", "ثانوية النهضة"));
        Assert.True(approved.Ok);

        // Direct re-approval over already-Approved record is refused until reopened.
        OrientationOperationOutcome blockedReapprove = await svcWithCouncil.ApproveDecisionAsync(
            new ApproveOrientationDecisionRequest("S1", OpenYear, "TCLSH", "ثانوية النهضة", DeviationReason: "تعديل"));
        Assert.False(blockedReapprove.Ok);
        Assert.Equal(OrientationWorkflowErrorCodes.ApprovedProtected, blockedReapprove.ErrorCode);

        // Reopening with reason transitions back to UnderReview and allows subsequent approval.
        OrientationOperationOutcome reopened = await svcWithCouncil.ReopenDecisionAsync(
            new ReopenOrientationDecisionRequest("S1", OpenYear, "تصحيح الشعبة"));
        Assert.True(reopened.Ok);

        OrientationOperationOutcome reapproved = await svcWithCouncil.ApproveDecisionAsync(
            new ApproveOrientationDecisionRequest("S1", OpenYear, "TCLSH", "ثانوية النهضة", DeviationReason: "تصحيح الشعبة"));
        Assert.True(reapproved.Ok);

        OrientationWorkspaceSnapshot ws = await svcWithCouncil.LoadWorkspaceAsync(OpenYear);
        OrientationCaseDto s1 = Assert.Single(ws.Cases, c => c.StudentCode == "S1");
        Assert.Equal("ينتقل", s1.CouncilDecisionLabel);
        Assert.True(s1.IsTransferred);
    }

    [Fact]
    public async Task PreviewAndApplyProtectApprovedAndDetectConflicts()
    {
        var repo = new InMemoryOrientationRepo();
        var principalActor = new ActorContext(1, Collegial, new HashSet<string> { Roles.Directeur }, "principal");
        var provider = new StubActorProvider(principalActor);
        var service = new OrientationService(repo, provider, new AcademicWriteGuard(provider, new ClosedYearSnapshot()));

        // Seed S1 as approved.
        await service.SaveChoicesAsync(new SaveOrientationChoicesRequest(
            "S1", OpenYear, "3APIC", [new OrientationChoiceEntry(1, "TCS", CurrentSchool)]));
        await service.ApproveDecisionAsync(new ApproveOrientationDecisionRequest(
            "S1", OpenYear, "TCS", CurrentSchool));

        // Seed S2 as under review with same choice as incoming row 4.
        await service.SaveChoicesAsync(new SaveOrientationChoicesRequest(
            "S2", OpenYear, "3APIC", [new OrientationChoiceEntry(1, "TCLSH", CurrentSchool)]));

        OrientationChoiceImportRow[] batch =
        [
            new(1, "S1", OpenYear, "3APIC", [new OrientationChoiceEntry(1, "TCLSH", CurrentSchool)]), // protected approved
            new(2, "S2", OpenYear, "3APIC", [new OrientationChoiceEntry(1, "TCLSH", CurrentSchool)]), // unchanged
            new(3, "S3", OpenYear, "3APIC", [new OrientationChoiceEntry(1, "TCS", "ثانوية النهضة")]), // new request
            new(4, "S3", OpenYear, "3APIC", [new OrientationChoiceEntry(1, "TCLSH", CurrentSchool)]), // duplicate in batch
            new(5, "UNKNOWN", OpenYear, "3APIC", [new OrientationChoiceEntry(1, "TCS", CurrentSchool)]), // unknown
            new(6, "Q1", OpenYear, "TC", [new OrientationChoiceEntry(1, "1BACSM", CurrentSchool)]), // foreign cycle
            new(7, "S4", "2024/2025", "3APIC", [new OrientationChoiceEntry(1, "TCS", CurrentSchool)]), // year mismatch
        ];

        OrientationBatchPreview preview = await service.PreviewChoicesBatchAsync(OpenYear, batch);
        Assert.Equal(1, preview.NewCount);
        Assert.Equal(1, preview.UnchangedCount);
        Assert.Equal(1, preview.ProtectedApprovedCount);
        Assert.Equal(4, preview.ConflictOrErrorCount);
        Assert.True(preview.CanApply);

        OrientationBatchApplyResult applied = await service.ApplyChoicesBatchAsync(OpenYear, batch);
        Assert.True(applied.Ok);
        Assert.Equal(1, applied.InsertedCount);
        Assert.Equal(0, applied.UpdatedCount);
        Assert.Equal(1, applied.UnchangedCount);
        Assert.Equal(1, applied.ProtectedApprovedSkippedCount);
        Assert.Equal(4, applied.RejectedCount);

        // Verify S1 approved decision stayed intact.
        OrientationWorkspaceSnapshot ws = await service.LoadWorkspaceAsync(OpenYear);
        OrientationCaseDto s1 = ws.Cases.Single(c => c.StudentCode == "S1");
        Assert.Equal(OrientationDecisionStatus.Approved, s1.DecisionStatus);
        Assert.Equal("TCS", s1.Choice1);
    }

    [Fact]
    public async Task FiltersAndSummaryStayConsistent()
    {
        var repo = new InMemoryOrientationRepo();
        var principalActor = new ActorContext(1, Collegial, new HashSet<string> { Roles.Directeur }, "principal");
        var provider = new StubActorProvider(principalActor);
        var service = new OrientationService(repo, provider, new AcademicWriteGuard(provider, new ClosedYearSnapshot()));

        await service.SaveChoicesAsync(new SaveOrientationChoicesRequest(
            "S1", OpenYear, "3APIC", [new OrientationChoiceEntry(1, "TCS", "ثانوية خارجية")]));
        await service.ApproveDecisionAsync(new ApproveOrientationDecisionRequest(
            "S1", OpenYear, "TCS", "ثانوية خارجية"));

        await service.SaveChoicesAsync(new SaveOrientationChoicesRequest(
            "S2", OpenYear, "3APIC", [new OrientationChoiceEntry(1, "TCLSH", CurrentSchool)]));

        OrientationWorkspaceSnapshot transferredOnly = await service.LoadWorkspaceAsync(
            OpenYear,
            new OrientationCaseFilter(TransferredOnly: true));

        Assert.Single(transferredOnly.Cases);
        Assert.Equal("S1", transferredOnly.Cases[0].StudentCode);
        Assert.Equal(1, transferredOnly.Summary.TotalStudents);
        Assert.Equal(1, transferredOnly.Summary.ApprovedCount);
        Assert.Equal(1, transferredOnly.Summary.TransferredCount);
        Assert.Equal(0, transferredOnly.Summary.NoRequestCount);
    }

    private sealed class FixedClock(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class ClosedYearSnapshot(params string[] closed) : ISchoolYearCalendarSnapshot
    {
        private readonly HashSet<string> _closed = new(closed, StringComparer.Ordinal);
        public bool IsClosed(string schoolYear) => _closed.Contains(schoolYear);
    }

    private sealed class StubCouncilSummaryReader(
        IReadOnlyDictionary<string, StudentCouncilDecisionSummary> data) : IClassCouncilDecisionSummaryReader
    {
        public Task<IReadOnlyDictionary<string, StudentCouncilDecisionSummary>> ListApprovedByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(data);
    }

    private sealed class InMemoryOrientationRepo : IOrientationRepository
    {
        private readonly List<(int Id, string Code, string Name, string Section, string Level, string Cycle)> _students =
        [
            (1, "S1", "تلميذ 1", "3APIC-1", "3APIC", Collegial),
            (2, "S2", "تلميذ 2", "3APIC-1", "3APIC", Collegial),
            (3, "S3", "تلميذ 3", "3APIC-2", "3APIC", Collegial),
            (4, "S4", "تلميذ 4", "3APIC-2", "3APIC", Collegial),
            (5, "Q1", "تلميذ تأهيلي", "TCS-1", "TC", CycleCodes.Qualifiant),
        ];

        private readonly Dictionary<string, StudentOrientation> _rows = new(StringComparer.OrdinalIgnoreCase);

        public IReadOnlyList<OrientationRecord> List(string schoolYear, string cycleCode, CancellationToken ct = default) => [];
        public Task<OrientationImportResult> BulkUpsertAsync(string schoolYear, string cycleCode, IReadOnlyList<OrientationRecord> records, CancellationToken ct = default) =>
            Task.FromResult(new OrientationImportResult(true, null, 0, 0, 0, 0, []));
        public Task<int> ClearYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult(0);
        public Task<bool> DeleteAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult(false);

        public Task<OrientationRepositorySnapshot> LoadWorkspaceAsync(string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            var index = _students.ToDictionary(
                s => s.Code,
                s => new OrientationStudentIndexEntry(s.Id, s.Code, s.Name, s.Section, s.Level, s.Cycle),
                StringComparer.OrdinalIgnoreCase);

            List<OrientationCaseDto> cases = [];
            foreach (var s in _students.Where(x => x.Cycle == cycleCode))
            {
                _rows.TryGetValue(s.Code, out StudentOrientation? row);
                IReadOnlyList<OrientationChoiceEntry> ranked = row?.GetRankedChoices() ?? [];
                OrientationDecisionStatus status = row?.DecisionStatus ?? OrientationDecisionStatus.NoRequest;
                bool differs = row?.DiffersFromChoice1() ?? false;
                bool transferred = OrientationService.IsExternalTransfer(status, row?.ReceivingInstitution, CurrentSchool);

                cases.Add(new OrientationCaseDto(
                    s.Id, s.Code, s.Name, null, s.Section, s.Level, CurrentSchool,
                    row?.Id, schoolYear, cycleCode, row?.OriginStream ?? s.Level,
                    ranked, row?.Choice1, row?.Choice1Institution, row?.Choice2, row?.Choice2Institution,
                    row?.Choice3, row?.Choice3Institution, row?.AssignedStream, row?.ReceivingInstitution,
                    status, row?.DeviationReason, differs, transferred, row?.Average, row?.RankNum,
                    row?.Notes, row?.ApprovedByUserId, row?.ApprovedByName, row?.ApprovedAtUtc, row?.UpdatedAt));
            }

            return Task.FromResult(new OrientationRepositorySnapshot(
                schoolYear,
                cycleCode,
                CurrentSchool,
                cases,
                [new OrientationStreamOption("TCS", "الجذع المشترك العلمي", CycleCodes.Qualifiant),
                 new OrientationStreamOption("TCLSH", "الجذع المشترك للآداب", CycleCodes.Qualifiant)],
                ["3APIC-1", "3APIC-2"],
                [CurrentSchool, "ثانوية النهضة"],
                index));
        }

        public Task<OrientationOperationOutcome> SaveChoicesAsync(
            string schoolYear, string cycleCode, SaveOrientationChoicesRequest request, string actorName, CancellationToken ct = default)
        {
            if (_rows.TryGetValue(request.StudentCode, out StudentOrientation? existing)
                && existing.DecisionStatus == OrientationDecisionStatus.Approved)
            {
                return Task.FromResult(new OrientationOperationOutcome(
                    false, OrientationWorkflowErrorCodes.ApprovedProtected, "protected"));
            }

            if (existing is null)
            {
                existing = new StudentOrientation
                {
                    Id = _rows.Count + 1,
                    StudentId = _students.First(s => s.Code == request.StudentCode).Id,
                    StudentCode = request.StudentCode,
                    SchoolYear = schoolYear,
                    CycleCode = cycleCode,
                };
                _rows[request.StudentCode] = existing;
            }

            existing.OriginStream = request.OriginStream ?? "3APIC";
            existing.SetRankedChoices(request.Choices);
            existing.DecisionStatus = OrientationDecisionStatus.UnderReview;
            existing.UpdatedAt = new DateTime(2027, 6, 15, 8, 0, 0, DateTimeKind.Utc);
            return Task.FromResult(new OrientationOperationOutcome(true, null, "ok"));
        }

        public Task<OrientationOperationOutcome> ApproveDecisionAsync(
            string schoolYear, string cycleCode, ApproveOrientationDecisionRequest request,
            long actorUserId, string actorName, DateTime approvedAtUtc, CancellationToken ct = default)
        {
            _rows.TryGetValue(request.StudentCode, out StudentOrientation? existing);
            if (existing is not null && existing.DecisionStatus == OrientationDecisionStatus.Approved)
            {
                return Task.FromResult(new OrientationOperationOutcome(
                    false, OrientationWorkflowErrorCodes.ApprovedProtected, "approved protected"));
            }

            bool differs = StudentOrientation.DiffersFromChoice1(
                existing?.Choice1, existing?.Choice1Institution, request.AssignedStream, request.ReceivingInstitution);
            if (differs && string.IsNullOrWhiteSpace(request.DeviationReason))
            {
                return Task.FromResult(new OrientationOperationOutcome(
                    false, OrientationWorkflowErrorCodes.DeviationReasonRequired, "reason required"));
            }

            if (existing is null)
            {
                existing = new StudentOrientation
                {
                    Id = _rows.Count + 1,
                    StudentId = _students.First(s => s.Code == request.StudentCode).Id,
                    StudentCode = request.StudentCode,
                    SchoolYear = schoolYear,
                    CycleCode = cycleCode,
                    OriginStream = "3APIC",
                };
                _rows[request.StudentCode] = existing;
            }

            existing.AssignedStream = request.AssignedStream;
            existing.ReceivingInstitution = request.ReceivingInstitution;
            existing.DeviationReason = request.DeviationReason;
            existing.DecisionStatus = OrientationDecisionStatus.Approved;
            existing.ApprovedByUserId = actorUserId;
            existing.ApprovedByName = actorName;
            existing.ApprovedAtUtc = approvedAtUtc;
            existing.UpdatedAt = approvedAtUtc;
            return Task.FromResult(new OrientationOperationOutcome(true, null, "approved"));
        }

        public Task<OrientationOperationOutcome> ReopenDecisionAsync(
            string schoolYear, string cycleCode, ReopenOrientationDecisionRequest request,
            long actorUserId, string actorName, CancellationToken ct = default)
        {
            if (!_rows.TryGetValue(request.StudentCode, out StudentOrientation? existing)
                || existing.DecisionStatus != OrientationDecisionStatus.Approved)
            {
                return Task.FromResult(new OrientationOperationOutcome(
                    false, OrientationWorkflowErrorCodes.NotApproved, "not approved"));
            }

            existing.DecisionStatus = OrientationDecisionStatus.UnderReview;
            existing.ApprovedByUserId = null;
            existing.ApprovedByName = null;
            existing.ApprovedAtUtc = null;
            return Task.FromResult(new OrientationOperationOutcome(true, null, "reopened"));
        }

        public async Task<OrientationBatchApplyResult> ApplyChoicesBatchAsync(
            string schoolYear, string cycleCode, IReadOnlyList<OrientationChoiceImportRow> rows, string actorName, CancellationToken ct = default)
        {
            int inserted = 0;
            int updated = 0;
            int protectedSkipped = 0;
            foreach (OrientationChoiceImportRow row in rows)
            {
                bool existed = _rows.ContainsKey(row.StudentCode);
                OrientationOperationOutcome res = await SaveChoicesAsync(
                    schoolYear,
                    cycleCode,
                    new SaveOrientationChoicesRequest(row.StudentCode, schoolYear, row.OriginStream, row.Choices),
                    actorName,
                    ct);
                if (!res.Ok)
                {
                    if (res.ErrorCode == OrientationWorkflowErrorCodes.ApprovedProtected)
                    {
                        protectedSkipped++;
                    }
                }
                else if (existed)
                {
                    updated++;
                }
                else
                {
                    inserted++;
                }
            }

            return new OrientationBatchApplyResult(true, null, inserted, updated, 0, protectedSkipped, 0, []);
        }
    }
}
