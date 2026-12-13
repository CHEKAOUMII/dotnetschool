using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Timetable;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Identity;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Endpoints;
using Pencil2.Server.Persistence;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class TimetableRedistributionEndpointsTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task WorkspaceEndpointLoadsScopedDocumentOtherCycleOccupancyAndEligibleCandidates()
    {
        await using RedistributionTestHost host = await RedistributionTestHost.CreateAsync();
        SeedResult seed = await host.SeedDefaultScenarioAsync();

        using HttpClient http = host.CreateClient();
        LoginResponse principal = await RedistributionTestHost.LoginAsync(
            http,
            RedistributionTestHost.PrincipalUserName,
            RedistributionTestHost.TestPassword);

        TimetableRedistributionClient client = new(http);

        // 1. Unauthenticated -> 401
        Pencil2ApiException unauth = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.GetWorkspaceAsync(
                host.CurrentSchoolYear,
                new TimetableRedistributionCallScope(null, CycleCodes.Qualifiant, host.CurrentSchoolYear, "0.1.0")));
        Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);

        // 2. Missing X-Cycle-Code -> 403 CYCLE_REQUIRED
        Pencil2ApiException missingCycle = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.GetWorkspaceAsync(
                host.CurrentSchoolYear,
                new TimetableRedistributionCallScope(principal.SessionToken, null, host.CurrentSchoolYear, "0.1.0")));
        Assert.Equal(HttpStatusCode.Forbidden, missingCycle.StatusCode);
        Assert.Equal(AuthorizationErrorCodes.CycleRequired, missingCycle.ErrorCode);

        // 3. Missing X-School-Year -> 400 SCHOOL_YEAR_REQUIRED
        Pencil2ApiException missingYear = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.GetWorkspaceAsync(
                host.CurrentSchoolYear,
                new TimetableRedistributionCallScope(principal.SessionToken, CycleCodes.Qualifiant, null, "0.1.0")));
        Assert.Equal(HttpStatusCode.BadRequest, missingYear.StatusCode);
        Assert.Equal("SCHOOL_YEAR_REQUIRED", missingYear.ErrorCode);

        // 4. School year mismatch -> 400 SESSION_SCHOOL_YEAR_MISMATCH
        Pencil2ApiException mismatch = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.GetWorkspaceAsync(
                host.HistoricalSchoolYear,
                new TimetableRedistributionCallScope(principal.SessionToken, CycleCodes.Qualifiant, host.CurrentSchoolYear, "0.1.0")));
        Assert.Equal(HttpStatusCode.BadRequest, mismatch.StatusCode);
        Assert.Equal("SESSION_SCHOOL_YEAR_MISMATCH", mismatch.ErrorCode);

        // 5. Valid Qualifiant workspace load
        TimetableRedistributionWorkspaceResponse workspace = await client.GetWorkspaceAsync(
            host.CurrentSchoolYear,
            new TimetableRedistributionCallScope(principal.SessionToken, CycleCodes.Qualifiant, host.CurrentSchoolYear, "0.1.0"));

        Assert.Equal(CycleCodes.Qualifiant, workspace.CycleCode);
        Assert.Equal(host.CurrentSchoolYear, workspace.SchoolYear);
        Assert.True(workspace.HasTimetable);
        Assert.Equal(2, workspace.Revision);
        Assert.Equal("gen-qual-1", workspace.GenerationId);
        Assert.False(string.IsNullOrWhiteSpace(workspace.DataJson));
        Assert.False(workspace.IsReadOnly);
        Assert.Null(workspace.ReadOnlyReason);
        Assert.True(workspace.CanSyncGrades);

        // Candidate teachers must include active Qualifiant-affiliated teachers only (never Collegial-only or inactive).
        Assert.Contains(workspace.CandidateTeachers, t => t.TeacherId == seed.OldTeacherId);
        Assert.Contains(workspace.CandidateTeachers, t => t.TeacherId == seed.NewTeacherId);
        Assert.Contains(workspace.CandidateTeachers, t => t.TeacherId == seed.CrossCycleBusyTeacherId);
        Assert.DoesNotContain(workspace.CandidateTeachers, t => t.TeacherId == seed.InactiveTeacherId);
        Assert.DoesNotContain(workspace.CandidateTeachers, t => t.TeacherId == seed.CollegialOnlyTeacherId);

        // Other-cycle occupancy must contain Collegial slots for shared cross-cycle teacher.
        Assert.Contains(workspace.OtherCycleOccupancy.ActiveCycleCodes, c => c == CycleCodes.Collegial);
        Assert.Contains(workspace.OtherCycleOccupancy.TeacherSlots, s =>
            s.CycleCode == CycleCodes.Collegial
            && s.TeacherId == seed.CrossCycleBusyTeacherId
            && s.SlotKey == "H2");

        // 6. Closed historical year returns IsReadOnly = true and CanSyncGrades = false.
        TimetableRedistributionWorkspaceResponse historical = await client.GetWorkspaceAsync(
            host.HistoricalSchoolYear,
            new TimetableRedistributionCallScope(principal.SessionToken, CycleCodes.Qualifiant, host.HistoricalSchoolYear, "0.1.0"));
        Assert.True(historical.IsReadOnly);
        Assert.False(string.IsNullOrWhiteSpace(historical.ReadOnlyReason));
        Assert.False(historical.CanSyncGrades);
    }

    [Fact]
    public async Task EndpointsEnforcePagePermissionsAndCapabilitiesAndOverrides()
    {
        await using RedistributionTestHost host = await RedistributionTestHost.CreateAsync();
        SeedResult seed = await host.SeedDefaultScenarioAsync();

        string teacherUser = $"teacher-{Guid.NewGuid():N}";
        string assistantUser = $"assistant-{Guid.NewGuid():N}";
        // Both former limited accounts now hold Surveillant, which keeps the
        // timetable pages but not timetable-redistribution.
        await host.CreateUserAsync(teacherUser, Roles.Surveillant);
        await host.CreateUserAsync(assistantUser, Roles.Surveillant);

        using HttpClient http = host.CreateClient();
        LoginResponse teacherLogin = await RedistributionTestHost.LoginAsync(http, teacherUser, RedistributionTestHost.TestPassword);
        LoginResponse assistantLogin = await RedistributionTestHost.LoginAsync(http, assistantUser, RedistributionTestHost.TestPassword);
        LoginResponse supervisorLogin = await RedistributionTestHost.LoginAsync(http, RedistributionTestHost.SupervisorUserName, RedistributionTestHost.TestPassword);

        TimetableRedistributionClient client = new(http);
        TimetableRedistributionCallScope teacherScope = new(teacherLogin.SessionToken, CycleCodes.Qualifiant, host.CurrentSchoolYear, "0.1.0");
        TimetableRedistributionCallScope assistantScope = new(assistantLogin.SessionToken, CycleCodes.Qualifiant, host.CurrentSchoolYear, "0.1.0");
        TimetableRedistributionCallScope supervisorScope = new(supervisorLogin.SessionToken, CycleCodes.Qualifiant, host.CurrentSchoolYear, "0.1.0");

        // 1. Surveillant lacks the "timetable-redistribution" page right -> 403 Forbidden
        Pencil2ApiException teacherWorkspaceDenied = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.GetWorkspaceAsync(host.CurrentSchoolYear, teacherScope));
        Assert.Equal(HttpStatusCode.Forbidden, teacherWorkspaceDenied.StatusCode);

        Pencil2ApiException teacherSaveDenied = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.SaveAsync(
                new TimetableRedistributionSaveRequest(
                    host.CurrentSchoolYear,
                    CycleCodes.Qualifiant,
                    TimetableDocumentCodec.Encode(seed.BaselineQualifiantDoc),
                    ExpectedRevision: 2,
                    ExpectedGenerationId: "gen-qual-1"),
                Guid.NewGuid().ToString("N"),
                teacherScope));
        Assert.Equal(HttpStatusCode.Forbidden, teacherSaveDenied.StatusCode);

        // 2. The second Surveillant account is likewise denied the workspace,
        //    grade-impact evaluation and any save carrying grade-sync intents.
        //    (The former assistant split — redistribution without GradesWrite —
        //    does not exist in the fixed matrix; Censeur/Directeur hold both.)
        Pencil2ApiException assistantWorkspaceDenied = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.GetWorkspaceAsync(host.CurrentSchoolYear, assistantScope));
        Assert.Equal(HttpStatusCode.Forbidden, assistantWorkspaceDenied.StatusCode);

        Pencil2ApiException assistantGradeImpactDenied = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.EvaluateGradeImpactAsync(
                new TimetableGradeImpactRequest(host.CurrentSchoolYear, CycleCodes.Qualifiant, []),
                assistantScope));
        Assert.Equal(HttpStatusCode.Forbidden, assistantGradeImpactDenied.StatusCode);

        TimetableDocument assistantDoc = ReassignActivities(
            seed.BaselineQualifiantDoc,
            new TeacherIdentity(seed.NewTeacherKey, seed.NewTeacherId, seed.NewTeacherName, seed.NewTeacherName),
            "q-h1",
            "q-h2");
        Pencil2ApiException assistantSaveWithGradesDenied = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.SaveAsync(
                new TimetableRedistributionSaveRequest(
                    host.CurrentSchoolYear,
                    CycleCodes.Qualifiant,
                    TimetableDocumentCodec.Encode(assistantDoc),
                    ExpectedRevision: 2,
                    ExpectedGenerationId: "gen-qual-1",
                    GradeSyncIntents:
                    [
                        new TimetableGradeSyncIntentDto(
                            Guid.NewGuid().ToString("N"),
                            "2BAC-1",
                            "MATH",
                            seed.OldTeacherKey,
                            seed.NewTeacherKey,
                            [1],
                            1,
                            DateTimeOffset.UtcNow,
                            OldTeacherId: seed.OldTeacherId,
                            NewTeacherId: seed.NewTeacherId,
                            PreviewedGradeIds: [seed.WholeClassGradeIds[0]])
                    ]),
                Guid.NewGuid().ToString("N"),
                assistantScope));
        Assert.Equal(HttpStatusCode.Forbidden, assistantSaveWithGradesDenied.StatusCode);

        // 3. Legacy page_role_access rows are inert: denying
        //    "timetable-redistribution" for the Censeur must not block access.
        await using (Pencil2DbContext db = host.CreateUnguardedDbContext())
        {
            db.PageRoleAccess.Add(new PageRoleAccessRow
            {
                PageKey = "timetable-redistribution",
                Role = Roles.Censeur,
                Allowed = false,
            });
            await db.SaveChangesAsync();
        }

        TimetableRedistributionWorkspaceResponse supervisorWorkspace = await client.GetWorkspaceAsync(
            host.CurrentSchoolYear, supervisorScope);
        Assert.Equal(CycleCodes.Qualifiant, supervisorWorkspace.CycleCode);
        Assert.True(supervisorWorkspace.HasTimetable);

        await using (Pencil2DbContext cleanup = host.CreateUnguardedDbContext())
        {
            List<PageRoleAccessRow> rows = await cleanup.PageRoleAccess
                .Where(r => r.PageKey == "timetable-redistribution" && r.Role == Roles.Censeur)
                .ToListAsync();
            cleanup.PageRoleAccess.RemoveRange(rows);
            await cleanup.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task GradeImpactEndpointEvaluatesMatchedRecordsAndExcludesAmbiguousSubgroups()
    {
        await using RedistributionTestHost host = await RedistributionTestHost.CreateAsync();
        SeedResult seed = await host.SeedDefaultScenarioAsync();

        using HttpClient http = host.CreateClient();
        LoginResponse principal = await RedistributionTestHost.LoginAsync(
            http,
            RedistributionTestHost.PrincipalUserName,
            RedistributionTestHost.TestPassword);

        TimetableRedistributionClient client = new(http);
        TimetableRedistributionCallScope scope = new(principal.SessionToken, CycleCodes.Qualifiant, host.CurrentSchoolYear, "0.1.0");

        TimetableGradeImpactResponse response = await client.EvaluateGradeImpactAsync(
            new TimetableGradeImpactRequest(
                host.CurrentSchoolYear,
                CycleCodes.Qualifiant,
                [
                    // Whole class: 2 matching grade rows
                    new GradeImpactCandidateDto(
                        ClassName: "2BAC-1",
                        SubjectCode: "MATH",
                        SubjectName: "الرياضيات",
                        OldTeacherKey: seed.OldTeacherKey,
                        OldTeacherId: seed.OldTeacherId,
                        OldTeacherName: seed.OldTeacherName,
                        NewTeacherKey: seed.NewTeacherKey,
                        NewTeacherId: seed.NewTeacherId,
                        NewTeacherName: seed.NewTeacherName,
                        StudentGroups: [new TimetableStudentGroupDto("2BAC-1", null, "2BAC-1")],
                        AttributableStudentCodes: null,
                        SelectedSemesters: [1]),
                    // Subgroup without student attribution: excluded
                    new GradeImpactCandidateDto(
                        ClassName: "2BAC-1",
                        SubjectCode: "PC",
                        SubjectName: "الفيزياء",
                        OldTeacherKey: seed.OldTeacherKey,
                        OldTeacherId: seed.OldTeacherId,
                        OldTeacherName: seed.OldTeacherName,
                        NewTeacherKey: seed.NewTeacherKey,
                        NewTeacherId: seed.NewTeacherId,
                        NewTeacherName: seed.NewTeacherName,
                        StudentGroups: [new TimetableStudentGroupDto("2BAC-1", "G1", "2BAC-1:G1")],
                        AttributableStudentCodes: null,
                        SelectedSemesters: [1]),
                    // Subgroup WITH student attribution: allowed for attributed student only
                    new GradeImpactCandidateDto(
                        ClassName: "2BAC-1",
                        SubjectCode: "MATH",
                        SubjectName: "الرياضيات",
                        OldTeacherKey: seed.OldTeacherKey,
                        OldTeacherId: seed.OldTeacherId,
                        OldTeacherName: seed.OldTeacherName,
                        NewTeacherKey: seed.NewTeacherKey,
                        NewTeacherId: seed.NewTeacherId,
                        NewTeacherName: seed.NewTeacherName,
                        StudentGroups: [new TimetableStudentGroupDto("2BAC-1", "G1", "2BAC-1:G1")],
                        AttributableStudentCodes: [seed.Student1Code],
                        SelectedSemesters: [1]),
                    // Ineligible target teacher (Collegial-only)
                    new GradeImpactCandidateDto(
                        ClassName: "2BAC-1",
                        SubjectCode: "MATH",
                        SubjectName: "الرياضيات",
                        OldTeacherKey: seed.OldTeacherKey,
                        OldTeacherId: seed.OldTeacherId,
                        OldTeacherName: seed.OldTeacherName,
                        NewTeacherKey: seed.CollegialOnlyTeacherKey,
                        NewTeacherId: seed.CollegialOnlyTeacherId,
                        NewTeacherName: "أستاذ إعدادي",
                        StudentGroups: [new TimetableStudentGroupDto("2BAC-1", null, "2BAC-1")],
                        AttributableStudentCodes: null,
                        SelectedSemesters: [1]),
                ]),
            scope);

        Assert.Equal(CycleCodes.Qualifiant, response.CycleCode);
        Assert.Equal(host.CurrentSchoolYear, response.SchoolYear);
        Assert.Equal(4, response.Items.Count);

        GradeSyncReviewItemDto wholeClass = response.Items[0];
        Assert.True(wholeClass.CanSync);
        Assert.False(wholeClass.IsSubgroupAmbiguous);
        Assert.Equal(2, wholeClass.MatchedRecordsCount);
        Assert.Equal(seed.WholeClassGradeIds.OrderBy(id => id), wholeClass.PreviewedGradeIds.OrderBy(id => id));

        GradeSyncReviewItemDto ambiguousSubgroup = response.Items[1];
        Assert.False(ambiguousSubgroup.CanSync);
        Assert.True(ambiguousSubgroup.IsSubgroupAmbiguous);
        Assert.Empty(ambiguousSubgroup.PreviewedGradeIds);

        GradeSyncReviewItemDto attributedSubgroup = response.Items[2];
        Assert.True(attributedSubgroup.CanSync);
        Assert.False(attributedSubgroup.IsSubgroupAmbiguous);
        Assert.Equal(1, attributedSubgroup.MatchedRecordsCount);
        Assert.Single(attributedSubgroup.PreviewedGradeIds);

        GradeSyncReviewItemDto ineligibleTeacher = response.Items[3];
        Assert.False(ineligibleTeacher.CanSync);
        Assert.Empty(ineligibleTeacher.PreviewedGradeIds);
    }

    [Fact]
    public async Task SaveEndpointEnforcesConcurrencyCrossCycleValidationAtomicGradeSyncAndIdempotency()
    {
        await using RedistributionTestHost host = await RedistributionTestHost.CreateAsync();
        SeedResult seed = await host.SeedDefaultScenarioAsync();

        using HttpClient http = host.CreateClient();
        LoginResponse principal = await RedistributionTestHost.LoginAsync(
            http,
            RedistributionTestHost.PrincipalUserName,
            RedistributionTestHost.TestPassword);

        TimetableRedistributionClient client = new(http);
        TimetableRedistributionCallScope scope = new(principal.SessionToken, CycleCodes.Qualifiant, host.CurrentSchoolYear, "0.1.0");

        // 1. Evaluate grade impact first
        TimetableGradeImpactResponse impact = await client.EvaluateGradeImpactAsync(
            new TimetableGradeImpactRequest(
                host.CurrentSchoolYear,
                CycleCodes.Qualifiant,
                [
                    new GradeImpactCandidateDto(
                        "2BAC-1", "MATH", "الرياضيات",
                        seed.OldTeacherKey, seed.OldTeacherId, seed.OldTeacherName,
                        seed.NewTeacherKey, seed.NewTeacherId, seed.NewTeacherName,
                        [new TimetableStudentGroupDto("2BAC-1", null, "2BAC-1")],
                        null, [1]),
                ]),
            scope);
        GradeSyncReviewItemDto reviewItem = Assert.Single(impact.Items);
        Assert.True(reviewItem.CanSync);

        // 2. Cross-cycle validation failure: reassigning Monday H2 to CrossCycleBusyTeacherId (occupied in Collegial Monday H2) -> 422
        TimetableDocument crossCycleConflictDoc = ReassignActivities(
            seed.BaselineQualifiantDoc,
            new TeacherIdentity(seed.CrossCycleBusyTeacherKey, seed.CrossCycleBusyTeacherId, "أستاذ مشترك", "أستاذ مشترك"),
            "q-h2");

        Pencil2ApiException crossCycleEx = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.SaveAsync(
                new TimetableRedistributionSaveRequest(
                    host.CurrentSchoolYear,
                    CycleCodes.Qualifiant,
                    TimetableDocumentCodec.Encode(crossCycleConflictDoc),
                    ExpectedRevision: 2,
                    ExpectedGenerationId: "gen-qual-1"),
                Guid.NewGuid().ToString("N"),
                scope));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, crossCycleEx.StatusCode);
        Assert.Equal("TIMETABLE_VALIDATION_FAILED", crossCycleEx.ErrorCode);

        // 3. Stale revision -> 409 TIMETABLE_STALE_REVISION
        TimetableDocument validCandidateDoc = ReassignActivities(
            seed.BaselineQualifiantDoc,
            new TeacherIdentity(seed.NewTeacherKey, seed.NewTeacherId, seed.NewTeacherName, seed.NewTeacherName),
            "q-h1",
            "q-h2");

        Pencil2ApiException staleRevEx = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.SaveAsync(
                new TimetableRedistributionSaveRequest(
                    host.CurrentSchoolYear,
                    CycleCodes.Qualifiant,
                    TimetableDocumentCodec.Encode(validCandidateDoc),
                    ExpectedRevision: 1,
                    ExpectedGenerationId: "gen-qual-1"),
                Guid.NewGuid().ToString("N"),
                scope));
        Assert.Equal(HttpStatusCode.Conflict, staleRevEx.StatusCode);
        Assert.Equal("TIMETABLE_STALE_REVISION", staleRevEx.ErrorCode);

        // 4. Stale generationId -> 409 TIMETABLE_STALE_REVISION
        Pencil2ApiException staleGenEx = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.SaveAsync(
                new TimetableRedistributionSaveRequest(
                    host.CurrentSchoolYear,
                    CycleCodes.Qualifiant,
                    TimetableDocumentCodec.Encode(validCandidateDoc),
                    ExpectedRevision: 2,
                    ExpectedGenerationId: "gen-wrong"),
                Guid.NewGuid().ToString("N"),
                scope));
        Assert.Equal(HttpStatusCode.Conflict, staleGenEx.StatusCode);
        Assert.Equal("TIMETABLE_STALE_REVISION", staleGenEx.ErrorCode);

        // 5. Valid save with atomic grade sync + idempotency key
        string saveOperationId = Guid.NewGuid().ToString("N");
        TimetableRedistributionSaveRequest saveRequest = new(
            SchoolYear: host.CurrentSchoolYear,
            CycleCode: CycleCodes.Qualifiant,
            DataJson: TimetableDocumentCodec.Encode(validCandidateDoc),
            ExpectedRevision: 2,
            ExpectedGenerationId: "gen-qual-1",
            IsRedistribution: true,
            ChangeSummary: "Redistribution save",
            GradeSyncIntents:
            [
                new TimetableGradeSyncIntentDto(
                    Id: Guid.NewGuid().ToString("N"),
                    ClassName: reviewItem.ClassName,
                    SubjectCode: reviewItem.SubjectCode,
                    OldTeacherKey: reviewItem.OldTeacherKey,
                    NewTeacherKey: reviewItem.NewTeacherKey,
                    Semesters: reviewItem.SelectedSemesters,
                    RecordsCount: reviewItem.MatchedRecordsCount,
                    Timestamp: DateTimeOffset.UtcNow,
                    SubjectName: reviewItem.SubjectName,
                    OldTeacherName: reviewItem.OldTeacherName,
                    NewTeacherName: reviewItem.NewTeacherName,
                    Details: reviewItem.Reason,
                    OldTeacherId: reviewItem.OldTeacherId,
                    NewTeacherId: reviewItem.NewTeacherId,
                    PreviewedGradeIds: reviewItem.PreviewedGradeIds,
                    AttributableStudentCodes: reviewItem.AttributableStudentCodes)
            ]);

        TimetableRedistributionSaveResponse saveResponse = await client.SaveAsync(saveRequest, saveOperationId, scope);
        Assert.Equal(3, saveResponse.NewRevision);
        Assert.Equal("gen-qual-1", saveResponse.NewGenerationId);
        Assert.Equal(saveOperationId, saveResponse.OperationId);

        // Verify timetable + grades + audit persisted atomically
        await using (Pencil2DbContext db = host.CreateUnguardedDbContext())
        {
            TimetableDataRow row = await db.TimetableData.AsNoTracking()
                .SingleAsync(r => r.SchoolYear == host.CurrentSchoolYear && r.CycleCode == CycleCodes.Qualifiant);
            Assert.Equal(3, row.Revision);
            TimetableDocument savedDoc = TimetableDocumentCodec.Decode(row.DataJson);
            Assert.Equal(seed.NewTeacherKey, savedDoc.Activities.Single(a => a.Id == "q-h1").TeacherKey);

            List<GradeRecord> grades = await db.Grades.AsNoTracking()
                .Where(g => seed.WholeClassGradeIds.Contains(g.Id))
                .ToListAsync();
            Assert.Equal(2, grades.Count);
            Assert.All(grades, g =>
            {
                Assert.Equal(seed.NewTeacherId, g.TeacherId);
                Assert.Equal(seed.NewTeacherName, g.TeacherName);
                Assert.Equal(16.5, g.Grade); // Marks preserved untouched
            });

            bool hasAudit = await db.AuditLog.AsNoTracking()
                .AnyAsync(a => a.EntityType == "Timetable" && a.CycleCode == CycleCodes.Qualifiant);
            Assert.True(hasAudit);
        }

        // 6. Idempotent replay with same X-Operation-Id + same payload returns cached 200 (revision 3), not 409
        TimetableRedistributionSaveResponse replayResponse = await client.SaveAsync(saveRequest, saveOperationId, scope);
        Assert.Equal(3, replayResponse.NewRevision);
        Assert.Equal("gen-qual-1", replayResponse.NewGenerationId);

        // 7. Reusing same X-Operation-Id with different payload returns 409 OPERATION_ID_PAYLOAD_MISMATCH
        Pencil2ApiException payloadMismatchEx = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.SaveAsync(
                saveRequest with { ChangeSummary = "Tampered summary" },
                saveOperationId,
                scope));
        Assert.Equal(HttpStatusCode.Conflict, payloadMismatchEx.StatusCode);
        Assert.Equal("OPERATION_ID_PAYLOAD_MISMATCH", payloadMismatchEx.ErrorCode);

        // 8. Atomic rollback when grade reassignment fails (stale PreviewedGradeIds)
        TimetableDocument secondMoveDoc = ReassignActivities(
            validCandidateDoc,
            new TeacherIdentity(seed.OldTeacherKey, seed.OldTeacherId, seed.OldTeacherName, seed.OldTeacherName),
            "q-h1",
            "q-h2");
        Pencil2ApiException staleGradeEx = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.SaveAsync(
                new TimetableRedistributionSaveRequest(
                    SchoolYear: host.CurrentSchoolYear,
                    CycleCode: CycleCodes.Qualifiant,
                    DataJson: TimetableDocumentCodec.Encode(secondMoveDoc),
                    ExpectedRevision: 3,
                    ExpectedGenerationId: "gen-qual-1",
                    IsRedistribution: true,
                    GradeSyncIntents:
                    [
                        new TimetableGradeSyncIntentDto(
                            Id: Guid.NewGuid().ToString("N"),
                            ClassName: "2BAC-1",
                            SubjectCode: "MATH",
                            OldTeacherKey: seed.NewTeacherKey,
                            NewTeacherKey: seed.OldTeacherKey,
                            Semesters: [1],
                            RecordsCount: 1,
                            Timestamp: DateTimeOffset.UtcNow,
                            OldTeacherId: seed.NewTeacherId,
                            NewTeacherId: seed.OldTeacherId,
                            PreviewedGradeIds: [999999])
                    ]),
                Guid.NewGuid().ToString("N"),
                scope));
        Assert.Equal(HttpStatusCode.Conflict, staleGradeEx.StatusCode);
        Assert.Equal("TIMETABLE_CONCURRENCY_CONFLICT", staleGradeEx.ErrorCode);

        // Confirm rollback preserved Revision 3 and NewTeacherKey
        await using (Pencil2DbContext db = host.CreateUnguardedDbContext())
        {
            TimetableDataRow row = await db.TimetableData.AsNoTracking()
                .SingleAsync(r => r.SchoolYear == host.CurrentSchoolYear && r.CycleCode == CycleCodes.Qualifiant);
            Assert.Equal(3, row.Revision);
            TimetableDocument savedDoc = TimetableDocumentCodec.Decode(row.DataJson);
            Assert.Equal(seed.NewTeacherKey, savedDoc.Activities.Single(a => a.Id == "q-h1").TeacherKey);
        }

        // 9. Closed historical school year rejects save with 409 YEAR_CLOSED
        TimetableRedistributionCallScope historicalScope = new(
            principal.SessionToken, CycleCodes.Qualifiant, host.HistoricalSchoolYear, "0.1.0");
        Pencil2ApiException closedYearEx = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.SaveAsync(
                new TimetableRedistributionSaveRequest(
                    host.HistoricalSchoolYear,
                    CycleCodes.Qualifiant,
                    TimetableDocumentCodec.Encode(seed.BaselineQualifiantDoc),
                    ExpectedRevision: 0,
                    ExpectedGenerationId: null),
                Guid.NewGuid().ToString("N"),
                historicalScope));
        Assert.Equal(HttpStatusCode.Conflict, closedYearEx.StatusCode);
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, closedYearEx.ErrorCode);
    }

    private static TimetableDocument ReassignActivities(
        TimetableDocument source,
        TeacherIdentity target,
        params string[] activityIds)
    {
        HashSet<string> ids = new(activityIds, StringComparer.Ordinal);
        TimetableDocument clone = source.Clone();
        clone.Activities = clone.Activities
            .Select(a => ids.Contains(a.Id) ? a.WithTeacher(target.TeacherKey, target) : a)
            .ToList();
        var updatedMeta = new Dictionary<string, TimetableTeacherMeta>(clone.TeacherMetaByKey, StringComparer.Ordinal)
        {
            [target.TeacherKey] = new TimetableTeacherMeta
            {
                Key = target.TeacherKey,
                TeacherId = target.TeacherId,
                DisplayName = target.DisplayName,
                TeacherName = target.TeacherName,
            },
        };
        clone.TeacherMetaByKey = updatedMeta;
        clone.Timetables = TimetableDocumentCodec.BuildTimetablesProjection(clone);
        return clone;
    }

    private sealed record SeedResult(
        int OldTeacherId,
        string OldTeacherKey,
        string OldTeacherName,
        int NewTeacherId,
        string NewTeacherKey,
        string NewTeacherName,
        int CrossCycleBusyTeacherId,
        string CrossCycleBusyTeacherKey,
        int InactiveTeacherId,
        int CollegialOnlyTeacherId,
        string CollegialOnlyTeacherKey,
        string Student1Code,
        int[] WholeClassGradeIds,
        TimetableDocument BaselineQualifiantDoc);

    private sealed class RedistributionTestHost : IAsyncDisposable
    {
        public const string PrincipalUserName = "principal";
        public const string SupervisorUserName = "supervisor";
        public const string TestPassword = "TestPassword#2026";

        private readonly WebApplication _app;
        private readonly string _dbPath;

        public string CurrentSchoolYear { get; } = SchoolYearCalendar.FromDateTime(DateTimeOffset.UtcNow);
        public string HistoricalSchoolYear { get; } = SchoolYearCalendar.GetPreviousYear(
            SchoolYearCalendar.GetPreviousYear(SchoolYearCalendar.FromDateTime(DateTimeOffset.UtcNow)));

        private RedistributionTestHost(WebApplication app, string dbPath)
        {
            _app = app;
            _dbPath = dbPath;
        }

        public static async Task<RedistributionTestHost> CreateAsync()
        {
            string dbPath = Path.Combine(Path.GetTempPath(), $"pencil2-redistribution-tests-{Guid.NewGuid():N}.db");
            WebApplicationBuilder builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();

            StructuredDatabaseOptions dbOptions = new()
            {
                Provider = DatabaseProvider.Sqlite,
                ConnectionString = dbPath,
            };

            builder.Services.Configure<ServerOptions>(opts => opts.MinClientVersion = "0.1.0");
            builder.Services.AddSingleton(dbOptions);
            builder.Services.AddSingleton<AmbientCurrentUser>();
            builder.Services.AddSingleton<ICurrentUser>(sp => sp.GetRequiredService<AmbientCurrentUser>());
            builder.Services.AddPencil2Data(dbPath, static () => null, encryptionEnabled: false);
            builder.Services.AddPencil2ServerOperationalPersistence(dbOptions);

            builder.Services.AddSingleton<ServerRequestContextAccessor>();
            builder.Services.AddSingleton<ServerActorProvider>();
            builder.Services.AddSingleton<IActorProvider>(sp => sp.GetRequiredService<ServerActorProvider>());
            builder.Services.AddSingleton<ICorrectionSession>(sp => sp.GetRequiredService<ServerActorProvider>());
            builder.Services.AddTransient<IAcademicWriteGuard>(sp => new AcademicWriteGuard(
                sp.GetRequiredService<IActorProvider>(),
                sp.GetRequiredService<ISchoolCalendar>(),
                sp.GetService<TimeProvider>()));
            builder.Services.AddTransient<AcademicWriteGuard>(sp => new AcademicWriteGuard(
                sp.GetRequiredService<IActorProvider>(),
                sp.GetRequiredService<ISchoolCalendar>(),
                sp.GetService<TimeProvider>()));
            builder.Services.AddSingleton<IServerCorrectionTokenService, ServerCorrectionTokenService>();
            builder.Services.AddTransient<IdempotencyEndpointFilter>();
            builder.Services.AddTimetableRedistributionServerServices();

            builder.Services.AddExceptionHandler<ApiExceptionHandler>();
            builder.Services.AddProblemDetails();

            WebApplication app = builder.Build();

            IDbContextFactory<Pencil2DbContext> dbFactory = app.Services.GetRequiredService<IDbContextFactory<Pencil2DbContext>>();
            await using (Pencil2DbContext db = await dbFactory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
            }

            IDbContextFactory<ServerOperationalDbContext> opFactory = app.Services.GetRequiredService<IDbContextFactory<ServerOperationalDbContext>>();
            await using (ServerOperationalDbContext opDb = await opFactory.CreateDbContextAsync())
            {
                await opDb.EnsureOperationalSchemaAsync();
            }

            app.UseExceptionHandler();
            app.UseMiddleware<ServerContextMiddleware>();
            app.MapAuthEndpoints();
            app.MapTimetableRedistributionEndpoints();

            await app.StartAsync();
            return new RedistributionTestHost(app, dbPath);
        }

        public HttpClient CreateClient() => _app.GetTestClient();

        public Pencil2DbContext CreateUnguardedDbContext()
        {
            DbContextOptions<Pencil2DbContext> options = new DbContextOptionsBuilder<Pencil2DbContext>()
                .UseSqlite($"Data Source={_dbPath}")
                .Options;
            return new Pencil2DbContext(options, TimeProvider.System, SystemCurrentUser.Instance);
        }

        public static async Task<LoginResponse> LoginAsync(HttpClient http, string userName, string password)
        {
            using HttpResponseMessage response = await http.PostAsJsonAsync(
                "/api/v1/auth/login",
                new LoginRequest(userName, password));
            response.EnsureSuccessStatusCode();
            LoginResponse? payload = await response.Content.ReadFromJsonAsync<LoginResponse>(JsonOptions);
            Assert.NotNull(payload);
            return payload;
        }

        // ADR 0004: accounts hold one fixed role and every role may select every
        // supported cycle, so no per-user cycle rows are seeded any more.
        public async Task CreateUserAsync(string userName, string role)
        {
            await using Pencil2DbContext db = CreateUnguardedDbContext();
            IPasswordHasher hasher = _app.Services.GetRequiredService<IPasswordHasher>();
            UserAccount account = new()
            {
                Name = userName,
                FullName = userName,
                Email = $"{userName}@pencil2.test",
                Role = role,
                PasswordHash = hasher.Hash(TestPassword),
                Disabled = false,
                MustChangePassword = false,
                CreatedAt = DateTime.UtcNow,
            };
            db.Users.Add(account);
            await db.SaveChangesAsync();
        }

        public async Task<SeedResult> SeedDefaultScenarioAsync()
        {
            await using Pencil2DbContext db = CreateUnguardedDbContext();

            db.Cycles.AddRange(
                new Cycle { Code = CycleCodes.Collegial, LabelAr = "الثانوي الإعدادي", SortOrder = 1, IsActive = true },
                new Cycle { Code = CycleCodes.Qualifiant, LabelAr = "الثانوي التأهيلي", SortOrder = 2, IsActive = true });

            db.EducationSubjects.Add(new EducationSubject
            {
                SubjectCode = "MATH",
                LabelAr = "الرياضيات",
                SortOrder = 1,
                IsActive = true,
            });

            db.EducationLevels.AddRange(
                new EducationLevel { LevelCode = "1AC", CycleCode = CycleCodes.Collegial, LabelAr = "الأولى إعدادي", SortOrder = 1, IsActive = true },
                new EducationLevel { LevelCode = "2BAC", CycleCode = CycleCodes.Qualifiant, LabelAr = "الثانية بكالوريا", SortOrder = 1, IsActive = true });

            SchoolYearCalendar currentCal = SchoolYearCalendar.CreateDefault(CurrentSchoolYear);
            SchoolYearCalendar histCal = SchoolYearCalendar.CreateDefault(HistoricalSchoolYear);
            db.SchoolYears.AddRange(
                new SchoolYearRow { SchoolYear = currentCal.SchoolYear, State = SchoolYearState.Active, StartDate = currentCal.StartDate, EndDate = currentCal.EndDate },
                new SchoolYearRow { SchoolYear = histCal.SchoolYear, State = SchoolYearState.Closed, StartDate = histCal.StartDate, EndDate = histCal.EndDate, ClosedAt = DateTime.UtcNow.AddYears(-2) });

            await db.SaveChangesAsync();
            await _app.Services.GetRequiredService<ISchoolCalendar>().RefreshAsync();

            db.Sections.AddRange(
                new Section
                {
                    SectionCode = "1AC-1",
                    RawName = "1AC-1",
                    NormalizedName = "1ac-1",
                    CycleCode = CycleCodes.Collegial,
                    LevelCode = "1AC",
                    SchoolYear = CurrentSchoolYear,
                    IsActive = true,
                },
                new Section
                {
                    SectionCode = "2BAC-1",
                    RawName = "2BAC-1",
                    NormalizedName = "2bac-1",
                    CycleCode = CycleCodes.Qualifiant,
                    LevelCode = "2BAC",
                    SchoolYear = CurrentSchoolYear,
                    IsActive = true,
                });
            await db.SaveChangesAsync();

            await CreateUserAsync(PrincipalUserName, Roles.Directeur);
            await CreateUserAsync(SupervisorUserName, Roles.Censeur);

            Teacher oldTeacher = new() { FullName = "أستاذ الرياضيات القديم", SpecialtySubject = "الرياضيات", Subject = "الرياضيات", Active = true, SchoolYear = CurrentSchoolYear };
            Teacher newTeacher = new() { FullName = "أستاذ الرياضيات الجديد", SpecialtySubject = "الرياضيات", Subject = "الرياضيات", Active = true, SchoolYear = CurrentSchoolYear };
            Teacher busyTeacher = new() { FullName = "أستاذ مشترك بين السلكين", SpecialtySubject = "الرياضيات", Subject = "الرياضيات", Active = true, SchoolYear = CurrentSchoolYear };
            Teacher inactiveTeacher = new() { FullName = "أستاذ غير نشط", SpecialtySubject = "الرياضيات", Subject = "الرياضيات", Active = false, SchoolYear = CurrentSchoolYear };
            Teacher collegialTeacher = new() { FullName = "أستاذ إعدادي فقط", SpecialtySubject = "الرياضيات", Subject = "الرياضيات", Active = true, SchoolYear = CurrentSchoolYear };
            db.Teachers.AddRange(oldTeacher, newTeacher, busyTeacher, inactiveTeacher, collegialTeacher);
            await db.SaveChangesAsync();

            db.TeacherCycleAffiliations.AddRange(
                new TeacherCycleAffiliation { TeacherId = oldTeacher.Id, SchoolYear = CurrentSchoolYear, CycleCode = CycleCodes.Qualifiant, IsActive = true },
                new TeacherCycleAffiliation { TeacherId = newTeacher.Id, SchoolYear = CurrentSchoolYear, CycleCode = CycleCodes.Qualifiant, IsActive = true },
                new TeacherCycleAffiliation { TeacherId = busyTeacher.Id, SchoolYear = CurrentSchoolYear, CycleCode = CycleCodes.Qualifiant, IsActive = true },
                new TeacherCycleAffiliation { TeacherId = busyTeacher.Id, SchoolYear = CurrentSchoolYear, CycleCode = CycleCodes.Collegial, IsActive = true },
                new TeacherCycleAffiliation { TeacherId = inactiveTeacher.Id, SchoolYear = CurrentSchoolYear, CycleCode = CycleCodes.Qualifiant, IsActive = true },
                new TeacherCycleAffiliation { TeacherId = collegialTeacher.Id, SchoolYear = CurrentSchoolYear, CycleCode = CycleCodes.Collegial, IsActive = true });

            Student s1 = new()
            {
                Code = "STU-2BAC-01",
                FullName = "تلميذ أول",
                FamilyName = "الأول",
                Section = "2BAC-1",
                Level = "2BAC",
                SchoolName = "Test School",
                SchoolYear = CurrentSchoolYear,
                Status = StudentStatus.Active,
                RegistrationType = "new",
                CycleCode = CycleCodes.Qualifiant,
            };
            Student s2 = new()
            {
                Code = "STU-2BAC-02",
                FullName = "تلميذ ثان",
                FamilyName = "الثاني",
                Section = "2BAC-1",
                Level = "2BAC",
                SchoolName = "Test School",
                SchoolYear = CurrentSchoolYear,
                Status = StudentStatus.Active,
                RegistrationType = "new",
                CycleCode = CycleCodes.Qualifiant,
            };
            db.Students.AddRange(s1, s2);
            await db.SaveChangesAsync();

            GradeRecord g1 = new()
            {
                StudentId = s1.Id,
                StudentCode = s1.Code,
                SchoolYear = CurrentSchoolYear,
                CycleCode = CycleCodes.Qualifiant,
                Section = "2BAC-1",
                Subject = "MATH",
                SubjectCode = "MATH",
                Semester = "1",
                Assessment = "Exam 1",
                Grade = 16.5,
                TeacherId = oldTeacher.Id,
                TeacherName = oldTeacher.FullName,
                TeacherResolution = "resolved",
            };
            GradeRecord g2 = new()
            {
                StudentId = s2.Id,
                StudentCode = s2.Code,
                SchoolYear = CurrentSchoolYear,
                CycleCode = CycleCodes.Qualifiant,
                Section = "2BAC-1",
                Subject = "MATH",
                SubjectCode = "MATH",
                Semester = "1",
                Assessment = "Exam 1",
                Grade = 16.5,
                TeacherId = oldTeacher.Id,
                TeacherName = oldTeacher.FullName,
                TeacherResolution = "resolved",
            };
            db.Grades.AddRange(g1, g2);

            string oldKey = $"dbteacher:{oldTeacher.Id}";
            string newKey = $"dbteacher:{newTeacher.Id}";
            string busyKey = $"dbteacher:{busyTeacher.Id}";
            string collegialKey = $"dbteacher:{collegialTeacher.Id}";

            TeacherIdentity oldIdentity = new(oldKey, oldTeacher.Id, oldTeacher.FullName, oldTeacher.FullName);
            TeacherIdentity newIdentity = new(newKey, newTeacher.Id, newTeacher.FullName, newTeacher.FullName);
            TeacherIdentity busyIdentity = new(busyKey, busyTeacher.Id, busyTeacher.FullName, busyTeacher.FullName);

            TimetableDocument qualDoc = new()
            {
                Subjects = ["الرياضيات"],
                Classes = ["2BAC-1"],
                Teachers =
                [
                    new TimetableTeacherMeta { Key = oldKey, TeacherId = oldTeacher.Id, DisplayName = oldTeacher.FullName, TeacherName = oldTeacher.FullName },
                    new TimetableTeacherMeta { Key = newKey, TeacherId = newTeacher.Id, DisplayName = newTeacher.FullName, TeacherName = newTeacher.FullName },
                ],
                Activities =
                [
                    new TimetableActivity(
                        "q-h1",
                        oldKey,
                        new SubjectIdentity("MATH", "الرياضيات"),
                        "2BAC-1",
                        RoomIdentity.Create("S1"),
                        TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 1),
                        oldIdentity,
                        [new StudentGroupReference("2BAC-1", null, "2BAC-1")]),
                    new TimetableActivity(
                        "q-h2",
                        oldKey,
                        new SubjectIdentity("MATH", "الرياضيات"),
                        "2BAC-1",
                        RoomIdentity.Create("S1"),
                        TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H2", 1),
                        oldIdentity,
                        [new StudentGroupReference("2BAC-1", null, "2BAC-1")]),
                ],
            };

            TimetableDocument colDoc = new()
            {
                Subjects = ["الرياضيات"],
                Classes = ["1AC-1"],
                Teachers =
                [
                    new TimetableTeacherMeta { Key = busyKey, TeacherId = busyTeacher.Id, DisplayName = busyTeacher.FullName, TeacherName = busyTeacher.FullName },
                ],
                Activities =
                [
                    new TimetableActivity(
                        "c-h2",
                        busyKey,
                        new SubjectIdentity("MATH", "الرياضيات"),
                        "1AC-1",
                        RoomIdentity.Create("C1"),
                        TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H2", 1),
                        busyIdentity,
                        [new StudentGroupReference("1AC-1", null, "1AC-1")]),
                ],
            };

            db.TimetableData.AddRange(
                new TimetableDataRow
                {
                    SchoolYear = CurrentSchoolYear,
                    CycleCode = CycleCodes.Qualifiant,
                    Revision = 2,
                    GenerationId = "gen-qual-1",
                    DataJson = TimetableDocumentCodec.Encode(qualDoc),
                    PolicyJson = TimetableValidationPolicy.Default.ToJson(),
                    UpdatedAt = DateTime.UtcNow,
                },
                new TimetableDataRow
                {
                    SchoolYear = CurrentSchoolYear,
                    CycleCode = CycleCodes.Collegial,
                    Revision = 1,
                    GenerationId = "gen-col-1",
                    DataJson = TimetableDocumentCodec.Encode(colDoc),
                    PolicyJson = TimetableValidationPolicy.Default.ToJson(),
                    UpdatedAt = DateTime.UtcNow,
                });

            await db.SaveChangesAsync();

            return new SeedResult(
                oldTeacher.Id,
                oldKey,
                oldTeacher.FullName,
                newTeacher.Id,
                newKey,
                newTeacher.FullName,
                busyTeacher.Id,
                busyKey,
                inactiveTeacher.Id,
                collegialTeacher.Id,
                collegialKey,
                s1.Code,
                [g1.Id, g2.Id],
                qualDoc);
        }

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
            SqliteConnection.ClearAllPools();
            DeleteFileIfExists(_dbPath);
            DeleteFileIfExists(_dbPath + "-wal");
            DeleteFileIfExists(_dbPath + "-shm");
        }

        private static void DeleteFileIfExists(string path)
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }
}
