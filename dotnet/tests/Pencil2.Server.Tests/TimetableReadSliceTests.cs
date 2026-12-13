using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Auth;
using Pencil2.Application.Timetable;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Identity;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class TimetableReadSliceTests(Pencil2ServerTestFactory factory)
    : IClassFixture<Pencil2ServerTestFactory>
{
    private readonly Pencil2ServerTestFactory _factory = factory;

    [Fact]
    public async Task SectionQueryReturnsScopedActivitiesPreservingSubgroupsAndJointSections()
    {
        await SeedTimetableDataAsync(_factory.CurrentSchoolYear);

        using HttpClient http = _factory.CreateClient();
        LoginResponse login = await LoginAsync(
            http,
            Pencil2ServerTestFactory.PrincipalUserName,
            Pencil2ServerTestFactory.TestPassword);

        TimetableReadSliceHttpClient sliceClient = new(http);
        TimetableReadSliceCallScope scope = new(
            login.SessionToken,
            CycleCodes.Qualifiant,
            _factory.CurrentSchoolYear,
            "0.1.0");

        TimetableReadScreenResponse response = await sliceClient.GetScreenAsync(
            _factory.CurrentSchoolYear,
            TimetableReadScopeKinds.Section,
            "2BAC-1",
            scope);

        Assert.Equal(CycleCodes.Qualifiant, response.CycleCode);
        Assert.Equal(_factory.CurrentSchoolYear, response.SchoolYear);
        Assert.Equal(TimetableReadScopeKinds.Section, response.ViewKind);
        Assert.Equal("2BAC-1", response.ResolvedKey);
        Assert.True(response.HasTimetable);
        Assert.Contains(response.AvailableSections, s => s.Code == "2BAC-1");
        Assert.Contains(response.AvailableSections, s => s.Code == "2BAC-2");

        // Must return ONLY activities involving 2BAC-1 (G1, G2, and joint 2BAC-1+2BAC-2), never 2BAC-2's solo lesson.
        Assert.Equal(3, response.Activities.Count);
        Assert.DoesNotContain(response.Activities, a => a.ActivityId == "q-solo-2bac2");

        ScopedTimetableActivityDto g1 = Assert.Single(response.Activities, a => a.ActivityId == "q-g1");
        Assert.Equal("G1", Assert.Single(g1.MatchedStudentGroups).Subgroup);
        Assert.Equal("FET_2BAC1:G1", Assert.Single(g1.MatchedStudentGroups).OriginalLabel);

        ScopedTimetableActivityDto g2 = Assert.Single(response.Activities, a => a.ActivityId == "q-g2");
        Assert.Equal("G2", Assert.Single(g2.MatchedStudentGroups).Subgroup);

        ScopedTimetableActivityDto joint = Assert.Single(response.Activities, a => a.ActivityId == "q-joint");
        Assert.NotNull(joint.JointSections);
        Assert.Equal(["2BAC-1", "2BAC-2"], joint.JointSections);
        Assert.Single(joint.MatchedStudentGroups);
        Assert.Equal("2BAC-1", joint.MatchedStudentGroups[0].ClassName);
        Assert.Equal("joint-src-1", joint.SourceActivityId);
    }

    [Fact]
    public async Task TeacherQueryEnforcesCycleIsolationAndAmbiguousNameGuard()
    {
        await SeedTimetableDataAsync(_factory.CurrentSchoolYear);

        using HttpClient http = _factory.CreateClient();
        LoginResponse login = await LoginAsync(
            http,
            Pencil2ServerTestFactory.PrincipalUserName,
            Pencil2ServerTestFactory.TestPassword);

        TimetableReadSliceHttpClient sliceClient = new(http);
        TimetableReadSliceCallScope qualifiantScope = new(
            login.SessionToken,
            CycleCodes.Qualifiant,
            _factory.CurrentSchoolYear,
            "0.1.0");

        // Query by SourceName alias resolves uniquely inside Qualifiant.
        TimetableReadScreenResponse bySource = await sliceClient.GetScreenAsync(
            _factory.CurrentSchoolYear,
            TimetableReadScopeKinds.Teacher,
            "TEACHER_Q1",
            qualifiantScope);
        Assert.Equal(2, bySource.Activities.Count);
        Assert.All(bySource.Activities, a => Assert.Equal("tafwij:Q1", a.TeacherKey));

        // Ambiguous shared display name matching two distinct positive TeacherIds must return empty activities.
        TimetableReadScreenResponse ambiguous = await sliceClient.GetScreenAsync(
            _factory.CurrentSchoolYear,
            TimetableReadScopeKinds.Teacher,
            "Shared Display Name",
            qualifiantScope);
        Assert.Empty(ambiguous.Activities);

        // Querying by distinct TeacherId resolves only that teacher.
        TimetableReadScreenResponse byId = await sliceClient.GetScreenAsync(
            _factory.CurrentSchoolYear,
            TimetableReadScopeKinds.Teacher,
            "202",
            qualifiantScope);
        ScopedTimetableActivityDto solo = Assert.Single(byId.Activities);
        Assert.Equal("q-solo-2bac2", solo.ActivityId);

        // Collegial scope MUST NOT see Qualifiant activities even for the same teacher key.
        TimetableReadSliceCallScope collegialScope = new(
            login.SessionToken,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear,
            "0.1.0");
        TimetableReadScreenResponse collegial = await sliceClient.GetScreenAsync(
            _factory.CurrentSchoolYear,
            TimetableReadScopeKinds.Teacher,
            "tafwij:Q1",
            collegialScope);
        Assert.Empty(collegial.Activities);
        Assert.Contains(collegial.AvailableSections, s => s.Code == "1AC-1");
        Assert.DoesNotContain(collegial.AvailableSections, s => s.Code == "2BAC-1");
    }

    [Fact]
    public async Task HistoricalSchoolYearReadsHistoricalTimetableAndRejectsMismatchedHeader()
    {
        await SeedTimetableDataAsync(_factory.CurrentSchoolYear);
        await SeedHistoricalTimetableAsync(_factory.HistoricalSchoolYear);

        using HttpClient http = _factory.CreateClient();
        LoginResponse login = await LoginAsync(
            http,
            Pencil2ServerTestFactory.PrincipalUserName,
            Pencil2ServerTestFactory.TestPassword);

        TimetableReadSliceHttpClient sliceClient = new(http);

        // Explicit historical session school year reads ONLY historical timetable data.
        TimetableReadSliceCallScope historicalScope = new(
            login.SessionToken,
            CycleCodes.Collegial,
            _factory.HistoricalSchoolYear,
            "0.1.0");
        TimetableReadScreenResponse historical = await sliceClient.GetScreenAsync(
            _factory.HistoricalSchoolYear,
            TimetableReadScopeKinds.Section,
            "1AC-1",
            historicalScope);
        ScopedTimetableActivityDto histAct = Assert.Single(historical.Activities);
        Assert.Equal("hist-act-1", histAct.ActivityId);

        // Mismatch between X-School-Year header and schoolYear query param must be rejected.
        TimetableReadSliceCallScope mismatchedScope = new(
            login.SessionToken,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear,
            "0.1.0");
        Pencil2ApiException mismatchEx = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            sliceClient.GetScreenAsync(
                _factory.HistoricalSchoolYear,
                TimetableReadScopeKinds.Section,
                "1AC-1",
                mismatchedScope));
        Assert.Equal(HttpStatusCode.BadRequest, mismatchEx.StatusCode);
        Assert.Equal("SESSION_SCHOOL_YEAR_MISMATCH", mismatchEx.ErrorCode);
    }

    [Fact]
    public async Task EnforcesExplicitCycleSessionYearAndPagePermissions()
    {
        await SeedTimetableDataAsync(_factory.CurrentSchoolYear);

        string teacherUserName = $"teacher-perm-{Guid.NewGuid():N}";
        await using (Pencil2DbContext db = _factory.CreateUnguardedDbContext())
        {
            IPasswordHasher hasher = _factory.Services.GetRequiredService<IPasswordHasher>();
            // Former teacher account now holds Spécialiste, which has no timetable pages.
            UserAccount teacherAccount = new()
            {
                Name = teacherUserName,
                FullName = teacherUserName,
                Email = $"{teacherUserName}@pencil2.test",
                PasswordHash = hasher.Hash(Pencil2ServerTestFactory.TestPassword),
                Role = Roles.Specialiste,
                Disabled = false,
            };
            db.Users.Add(teacherAccount);
            await db.SaveChangesAsync();
        }

        using HttpClient http = _factory.CreateClient();
        LoginResponse teacherLogin = await LoginAsync(http, teacherUserName, Pencil2ServerTestFactory.TestPassword);
        TimetableReadSliceHttpClient sliceClient = new(http);

        // 1. Missing X-Cycle-Code (even for a single-cycle user) is rejected.
        Pencil2ApiException missingCycle = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            sliceClient.GetScreenAsync(
                _factory.CurrentSchoolYear,
                TimetableReadScopeKinds.Section,
                "1AC-1",
                new TimetableReadSliceCallScope(teacherLogin.SessionToken, CycleCode: null, _factory.CurrentSchoolYear, "0.1.0")));
        Assert.Equal(HttpStatusCode.Forbidden, missingCycle.StatusCode);
        Assert.Equal(AuthorizationErrorCodes.CycleRequired, missingCycle.ErrorCode);

        // 2. Missing X-School-Year is rejected.
        Pencil2ApiException missingYear = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            sliceClient.GetScreenAsync(
                _factory.CurrentSchoolYear,
                TimetableReadScopeKinds.Section,
                "1AC-1",
                new TimetableReadSliceCallScope(teacherLogin.SessionToken, CycleCodes.Collegial, SchoolYear: null, "0.1.0")));
        Assert.Equal(HttpStatusCode.BadRequest, missingYear.StatusCode);
        Assert.Equal("SCHOOL_YEAR_REQUIRED", missingYear.ErrorCode);

        // 3. Spécialiste CANNOT view the section timetable (no timetable pages in
        //    the fixed matrix), while the Censeur can.
        TimetableReadSliceCallScope teacherScope = new(
            teacherLogin.SessionToken,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear,
            "0.1.0");
        Pencil2ApiException specialistSectionForbidden = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            sliceClient.GetScreenAsync(
                _factory.CurrentSchoolYear,
                TimetableReadScopeKinds.Section,
                "1AC-1",
                teacherScope));
        Assert.Equal(HttpStatusCode.Forbidden, specialistSectionForbidden.StatusCode);

        LoginResponse supervisorLoginForSection = await LoginAsync(
            http, Pencil2ServerTestFactory.SupervisorUserName, Pencil2ServerTestFactory.TestPassword);
        TimetableReadScreenResponse sectionAllowed = await sliceClient.GetScreenAsync(
            _factory.CurrentSchoolYear,
            TimetableReadScopeKinds.Section,
            "1AC-1",
            new TimetableReadSliceCallScope(
                supervisorLoginForSection.SessionToken,
                CycleCodes.Collegial,
                _factory.CurrentSchoolYear,
                "0.1.0"));
        Assert.Single(sectionAllowed.Activities);

        // 4. ...and Spécialiste CANNOT view the teacher timetable either.
        Pencil2ApiException teacherTabForbidden = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            sliceClient.GetScreenAsync(
                _factory.CurrentSchoolYear,
                TimetableReadScopeKinds.Teacher,
                "tafwij:C1",
                teacherScope));
        Assert.Equal(HttpStatusCode.Forbidden, teacherTabForbidden.StatusCode);

        // 5. Legacy page_role_access rows are inert: denying the Censeur and
        //    granting the Spécialiste on "timetable" changes neither outcome.
        await using (Pencil2DbContext db = _factory.CreateUnguardedDbContext())
        {
            db.PageRoleAccess.AddRange(
                new PageRoleAccessRow
                {
                    PageKey = "timetable",
                    Role = Roles.Censeur,
                    Allowed = false,
                },
                new PageRoleAccessRow
                {
                    PageKey = "timetable",
                    Role = Roles.Specialiste,
                    Allowed = true,
                });
            await db.SaveChangesAsync();
        }

        try
        {
            Pencil2ApiException overrideDenied = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
                sliceClient.GetScreenAsync(
                    _factory.CurrentSchoolYear,
                    TimetableReadScopeKinds.Section,
                    "1AC-1",
                    teacherScope));
            Assert.Equal(HttpStatusCode.Forbidden, overrideDenied.StatusCode);

            TimetableReadScreenResponse stillAllowed = await sliceClient.GetScreenAsync(
                _factory.CurrentSchoolYear,
                TimetableReadScopeKinds.Section,
                "1AC-1",
                new TimetableReadSliceCallScope(
                    supervisorLoginForSection.SessionToken,
                    CycleCodes.Collegial,
                    _factory.CurrentSchoolYear,
                    "0.1.0"));
            Assert.Single(stillAllowed.Activities);
        }
        finally
        {
            await using Pencil2DbContext cleanup = _factory.CreateUnguardedDbContext();
            List<PageRoleAccessRow> rows = await cleanup.PageRoleAccess
                .Where(r => r.PageKey == "timetable" && (r.Role == Roles.Censeur || r.Role == Roles.Specialiste))
                .ToListAsync();
            cleanup.PageRoleAccess.RemoveRange(rows);
            await cleanup.SaveChangesAsync();
        }

        // 6. Invalid viewKind is rejected with 400.
        Pencil2ApiException invalidView = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            sliceClient.GetScreenAsync(
                _factory.CurrentSchoolYear,
                "invalid-kind",
                "R1",
                teacherScope));
        Assert.Equal(HttpStatusCode.BadRequest, invalidView.StatusCode);
        Assert.Equal("INVALID_VIEW_KIND", invalidView.ErrorCode);
    }

    [Fact]
    public async Task RoomQuerySupportsCatalogAutoSelectNormalizationUnassignedExclusionAndJointEvidence()
    {
        await SeedTimetableDataAsync(_factory.CurrentSchoolYear);

        TeacherIdentity q1 = new("tafwij:Q1", 201, "Shared Display Name", "Shared Display Name", "TEACHER_Q1", "TEACHER_Q1", "matched");
        TeacherIdentity q2 = new("tafwij:Q2", 202, "Shared Display Name", "Shared Display Name", "TEACHER_Q2", "TEACHER_Q2", "matched");
        TeacherIdentity q3 = new("tafwij:Q3", 203, "Nadia Alami", "Nadia Alami", "TEACHER_Q3", "TEACHER_Q3", "matched");

        TimetableDocument roomDoc = new()
        {
            Subjects = ["الفيزياء", "الفلسفة", "المعلوميات"],
            Classes = ["2BAC-1", "2BAC-2"],
            Teachers =
            [
                new TimetableTeacherMeta { Key = q1.TeacherKey, TeacherId = q1.TeacherId, DisplayName = q1.DisplayName, TeacherName = q1.TeacherName, SourceName = q1.SourceName },
                new TimetableTeacherMeta { Key = q2.TeacherKey, TeacherId = q2.TeacherId, DisplayName = q2.DisplayName, TeacherName = q2.TeacherName, SourceName = q2.SourceName },
                new TimetableTeacherMeta { Key = q3.TeacherKey, TeacherId = q3.TeacherId, DisplayName = q3.DisplayName, TeacherName = q3.TeacherName, SourceName = q3.SourceName },
            ],
            Activities =
            [
                new TimetableActivity(
                    "r-sub",
                    q1.TeacherKey,
                    new SubjectIdentity("PC", "الفيزياء"),
                    "FET_2BAC1:G1",
                    RoomIdentity.Create("  Lab   1  "),
                    TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 1),
                    q1,
                    [new StudentGroupReference("2BAC-1", "G1", "FET_2BAC1:G1")]),
                new TimetableActivity(
                    "r-norm",
                    q3.TeacherKey,
                    new SubjectIdentity("INFO", "المعلوميات"),
                    "FET_2BAC1:G2",
                    RoomIdentity.Create("lab 1"),
                    TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H2", 1),
                    q3,
                    [new StudentGroupReference("2BAC-1", "G2", "FET_2BAC1:G2")]),
                new TimetableActivity(
                    "r-joint",
                    q1.TeacherKey,
                    new SubjectIdentity("PHILO", "الفلسفة"),
                    "2BAC-1 + 2BAC-2",
                    RoomIdentity.Create("Amphi"),
                    TimetableSpan.Create(TimetableDays.Tuesday, DayPeriod.Morning, "H2", 2),
                    q1,
                    [
                        new StudentGroupReference("2BAC-1", null, "FET_2BAC1"),
                        new StudentGroupReference("2BAC-2", null, "FET_2BAC2"),
                    ],
                    ActivitySourceMetadata.FromFet("joint-src-1", "Joint")),
                new TimetableActivity(
                    "r-joint-sub",
                    q2.TeacherKey,
                    new SubjectIdentity("PC", "الفيزياء"),
                    "2BAC-1:G1 + 2BAC-2:G2",
                    RoomIdentity.Create("Salle 4"),
                    TimetableSpan.Create(TimetableDays.Wednesday, DayPeriod.Afternoon, "H1", 1),
                    q2,
                    [
                        new StudentGroupReference("2BAC-1", "G1", "FET_2BAC1:G1"),
                        new StudentGroupReference("2BAC-2", "G2", "FET_2BAC2:G2"),
                    ],
                    ActivitySourceMetadata.FromFet("joint-src-2", "Joint")),
                new TimetableActivity(
                    "r-unassigned",
                    q2.TeacherKey,
                    new SubjectIdentity("PC", "الفيزياء"),
                    "2BAC-2",
                    RoomIdentity.Unassigned,
                    TimetableSpan.Create(TimetableDays.Thursday, DayPeriod.Morning, "H1", 1),
                    q2,
                    [new StudentGroupReference("2BAC-2", null, "2BAC-2")]),
                new TimetableActivity(
                    "r-whitespace",
                    q3.TeacherKey,
                    new SubjectIdentity("INFO", "المعلوميات"),
                    "2BAC-2",
                    RoomIdentity.Create("   "),
                    TimetableSpan.Create(TimetableDays.Friday, DayPeriod.Morning, "H1", 1),
                    q3,
                    [new StudentGroupReference("2BAC-2", null, "2BAC-2")]),
            ],
        };

        try
        {
            await UpsertTimetableRowAsync(_factory.CurrentSchoolYear, CycleCodes.Qualifiant, TimetableDocumentCodec.Encode(roomDoc));

            Pencil2HttpPilotClient pilotClient = _factory.CreatePilotClient();
            await pilotClient.LoginAsync(new LoginRequest(
                Pencil2ServerTestFactory.PrincipalUserName,
                Pencil2ServerTestFactory.TestPassword));
            pilotClient.SetDestination(CycleCodes.Qualifiant, _factory.CurrentSchoolYear);

            SettingsBootstrapResponse bootstrap = await pilotClient.GetSettingsBootstrapAsync();
            Assert.True(bootstrap.SupportsTimetableRoomScope);
            Assert.True(bootstrap.SupportsTimetableWorkspace);
            Assert.True(bootstrap.SupportsFullStudentProfile);
            Assert.Contains("timetable", bootstrap.AllowedPages);
            Assert.Contains("timetable-rooms", bootstrap.AllowedPages);

            using HttpClient http = _factory.CreateClient();
            LoginResponse login = await LoginAsync(
                http,
                Pencil2ServerTestFactory.PrincipalUserName,
                Pencil2ServerTestFactory.TestPassword);

            TimetableReadSliceHttpClient sliceClient = new(http);
            TimetableReadSliceCallScope qualifiantScope = new(
                login.SessionToken,
                CycleCodes.Qualifiant,
                _factory.CurrentSchoolYear,
                "0.1.0");

            // 1. Omitted key without autoSelect returns room catalog and no activities.
            TimetableReadScreenResponse noKey = await sliceClient.GetScreenAsync(
                _factory.CurrentSchoolYear,
                TimetableReadScopeKinds.Room,
                key: null,
                qualifiantScope);
            Assert.Equal("room", TimetableReadScopeKinds.Room);
            Assert.Equal(TimetableReadScopeKinds.Room, noKey.ViewKind);
            Assert.Null(noKey.RequestedKey);
            Assert.Null(noKey.ResolvedKey);
            Assert.True(noKey.HasTimetable);
            Assert.Empty(noKey.Activities);
            Assert.NotNull(noKey.AvailableRooms);
            Assert.Equal(3, noKey.AvailableRooms.Count);
            Assert.Single(noKey.AvailableRooms, r => r.Key == "lab 1");
            TimetableRoomOptionDto amphiOption = Assert.Single(noKey.AvailableRooms, r => r.Key == "amphi");
            Assert.Equal("Amphi", amphiOption.Label);
            TimetableRoomOptionDto salleOption = Assert.Single(noKey.AvailableRooms, r => r.Key == "salle 4");
            Assert.Equal("Salle 4", salleOption.Label);
            Assert.DoesNotContain(noKey.AvailableRooms, r => string.IsNullOrWhiteSpace(r.Key) || string.IsNullOrWhiteSpace(r.Label));

            // 2. Omitted key with autoSelect selects the first room option.
            TimetableReadScreenResponse autoSelected = await sliceClient.GetScreenAsync(
                _factory.CurrentSchoolYear,
                "room",
                key: null,
                qualifiantScope,
                autoSelectDefault: true);
            Assert.Null(autoSelected.RequestedKey);
            Assert.NotNull(autoSelected.AvailableRooms);
            Assert.NotEmpty(autoSelected.AvailableRooms);
            Assert.Equal(autoSelected.AvailableRooms[0].Key, autoSelected.ResolvedKey);
            Assert.NotEmpty(autoSelected.Activities);
            Assert.All(autoSelected.Activities, a =>
                Assert.Equal(autoSelected.ResolvedKey, RoomIdentity.NormalizeRoomKey(a.RoomLabel)));

            // 3. Query with unnormalized room key resolves via RoomIdentity normalization and preserves subgroup evidence.
            TimetableReadScreenResponse normalizedRoom = await sliceClient.GetScreenAsync(
                _factory.CurrentSchoolYear,
                TimetableReadScopeKinds.Room,
                "  LAB   1  ",
                qualifiantScope);
            Assert.Equal("lab 1", normalizedRoom.ResolvedKey);
            Assert.Equal(2, normalizedRoom.Activities.Count);
            Assert.DoesNotContain(normalizedRoom.Activities, a => a.ActivityId is "r-unassigned" or "r-whitespace");

            ScopedTimetableActivityDto sub = Assert.Single(normalizedRoom.Activities, a => a.ActivityId == "r-sub");
            Assert.Equal("G1", Assert.Single(sub.StudentGroups).Subgroup);
            Assert.Equal("FET_2BAC1:G1", Assert.Single(sub.StudentGroups).OriginalLabel);
            Assert.Equal("G1", Assert.Single(sub.MatchedStudentGroups).Subgroup);
            Assert.Equal("FET_2BAC1:G1", Assert.Single(sub.MatchedStudentGroups).OriginalLabel);
            Assert.Null(sub.JointSections);

            ScopedTimetableActivityDto normMatch = Assert.Single(normalizedRoom.Activities, a => a.ActivityId == "r-norm");
            Assert.Equal("G2", Assert.Single(normMatch.MatchedStudentGroups).Subgroup);

            // 4. Joint activity in room preserves all participating student groups and source activity evidence.
            TimetableReadScreenResponse jointRoom = await sliceClient.GetScreenAsync(
                _factory.CurrentSchoolYear,
                TimetableReadScopeKinds.Room,
                "amphi",
                qualifiantScope);
            Assert.Equal("amphi", jointRoom.ResolvedKey);
            ScopedTimetableActivityDto joint = Assert.Single(jointRoom.Activities);
            Assert.Equal("r-joint", joint.ActivityId);
            Assert.Equal("Amphi", joint.RoomLabel);
            Assert.Equal("2BAC-1 + 2BAC-2", joint.StudentsLabel);
            Assert.Equal(["2BAC-1", "2BAC-2"], joint.JointSections);
            Assert.Equal("joint-src-1", joint.SourceActivityId);
            Assert.Equal(2, joint.StudentGroups.Count);
            Assert.Equal(2, joint.MatchedStudentGroups.Count);
            Assert.Equal(["FET_2BAC1", "FET_2BAC2"], joint.MatchedStudentGroups.Select(g => g.OriginalLabel).ToArray());

            // 5. Joint subgroup activity in room preserves both subgroup references and joint metadata.
            TimetableReadScreenResponse jointSubRoom = await sliceClient.GetScreenAsync(
                _factory.CurrentSchoolYear,
                TimetableReadScopeKinds.Room,
                "SALLE 4",
                qualifiantScope);
            Assert.Equal("salle 4", jointSubRoom.ResolvedKey);
            ScopedTimetableActivityDto jointSub = Assert.Single(jointSubRoom.Activities);
            Assert.Equal("r-joint-sub", jointSub.ActivityId);
            Assert.Equal(["2BAC-1:G1", "2BAC-2:G2"], jointSub.JointSections);
            Assert.Equal("joint-src-2", jointSub.SourceActivityId);
            Assert.Collection(jointSub.MatchedStudentGroups,
                group => Assert.Equal("G1", group.Subgroup),
                group => Assert.Equal("G2", group.Subgroup));
            Assert.Equal(["FET_2BAC1:G1", "FET_2BAC2:G2"], jointSub.MatchedStudentGroups.Select(g => g.OriginalLabel).ToArray());

            // 6. Unknown room key yields null ResolvedKey, full catalog, and no activities.
            TimetableReadScreenResponse unknownRoom = await sliceClient.GetScreenAsync(
                _factory.CurrentSchoolYear,
                TimetableReadScopeKinds.Room,
                "NonExistent-Room-99",
                qualifiantScope);
            Assert.Equal("NonExistent-Room-99", unknownRoom.RequestedKey);
            Assert.Null(unknownRoom.ResolvedKey);
            Assert.Empty(unknownRoom.Activities);
            Assert.NotNull(unknownRoom.AvailableRooms);
            Assert.Equal(3, unknownRoom.AvailableRooms.Count);

            // 7. Timetable with only unassigned rooms yields empty catalog and null ResolvedKey even on autoSelect.
            TimetableDocument unassignedOnlyDoc = new()
            {
                Subjects = ["الفيزياء"],
                Classes = ["2BAC-2"],
                Activities =
                [
                    new TimetableActivity(
                        "r-only-unassigned",
                        q2.TeacherKey,
                        new SubjectIdentity("PC", "الفيزياء"),
                        "2BAC-2",
                        RoomIdentity.Unassigned,
                        TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 1),
                        q2,
                        [new StudentGroupReference("2BAC-2", null, "2BAC-2")]),
                ],
            };
            await UpsertTimetableRowAsync(
                _factory.CurrentSchoolYear,
                CycleCodes.Qualifiant,
                TimetableDocumentCodec.Encode(unassignedOnlyDoc));

            TimetableReadScreenResponse unassignedAuto = await sliceClient.GetScreenAsync(
                _factory.CurrentSchoolYear,
                TimetableReadScopeKinds.Room,
                key: null,
                qualifiantScope,
                autoSelectDefault: true);
            Assert.True(unassignedAuto.HasTimetable);
            Assert.Null(unassignedAuto.ResolvedKey);
            Assert.Empty(unassignedAuto.Activities);
            Assert.NotNull(unassignedAuto.AvailableRooms);
            Assert.Empty(unassignedAuto.AvailableRooms);
        }
        finally
        {
            await SeedTimetableDataAsync(_factory.CurrentSchoolYear);
        }
    }

    [Fact]
    public async Task RoomQueryEnforcesCycleAndSchoolYearIsolation()
    {
        await SeedTimetableDataAsync(_factory.CurrentSchoolYear);
        await SeedHistoricalTimetableAsync(_factory.HistoricalSchoolYear);

        using HttpClient http = _factory.CreateClient();
        LoginResponse login = await LoginAsync(
            http,
            Pencil2ServerTestFactory.PrincipalUserName,
            Pencil2ServerTestFactory.TestPassword);

        TimetableReadSliceHttpClient sliceClient = new(http);
        TimetableReadSliceCallScope qualifiantCurrent = new(
            login.SessionToken,
            CycleCodes.Qualifiant,
            _factory.CurrentSchoolYear,
            "0.1.0");
        TimetableReadSliceCallScope collegialCurrent = new(
            login.SessionToken,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear,
            "0.1.0");
        TimetableReadSliceCallScope collegialHistorical = new(
            login.SessionToken,
            CycleCodes.Collegial,
            _factory.HistoricalSchoolYear,
            "0.1.0");
        TimetableReadSliceCallScope qualifiantHistorical = new(
            login.SessionToken,
            CycleCodes.Qualifiant,
            _factory.HistoricalSchoolYear,
            "0.1.0");

        // Qualifiant scope must not expose Collegial room "s1".
        TimetableReadScreenResponse crossCycleFromQualifiant = await sliceClient.GetScreenAsync(
            _factory.CurrentSchoolYear,
            TimetableReadScopeKinds.Room,
            "S1",
            qualifiantCurrent);
        Assert.Null(crossCycleFromQualifiant.ResolvedKey);
        Assert.Empty(crossCycleFromQualifiant.Activities);
        Assert.NotNull(crossCycleFromQualifiant.AvailableRooms);
        Assert.DoesNotContain(crossCycleFromQualifiant.AvailableRooms, r => r.Key == "s1");
        Assert.Contains(crossCycleFromQualifiant.AvailableRooms, r => r.Key == "lab 1");
        Assert.Contains(crossCycleFromQualifiant.AvailableRooms, r => r.Key == "amphi");

        // Collegial current-year scope must expose only "s1", not Qualifiant rooms or historical "s9".
        TimetableReadScreenResponse collegialRoom = await sliceClient.GetScreenAsync(
            _factory.CurrentSchoolYear,
            TimetableReadScopeKinds.Room,
            "s1",
            collegialCurrent);
        Assert.Equal("s1", collegialRoom.ResolvedKey);
        Assert.NotNull(collegialRoom.AvailableRooms);
        TimetableRoomOptionDto s1Option = Assert.Single(collegialRoom.AvailableRooms);
        Assert.Equal("s1", s1Option.Key);
        Assert.Equal("S1", s1Option.Label);
        Assert.Equal("c-act-1", Assert.Single(collegialRoom.Activities).ActivityId);

        TimetableReadScreenResponse crossYearFromCurrent = await sliceClient.GetScreenAsync(
            _factory.CurrentSchoolYear,
            TimetableReadScopeKinds.Room,
            "S9",
            collegialCurrent);
        Assert.Null(crossYearFromCurrent.ResolvedKey);
        Assert.Empty(crossYearFromCurrent.Activities);

        // Historical year reads only historical room "s9" and excludes current-year "s1".
        TimetableReadScreenResponse historicalRoom = await sliceClient.GetScreenAsync(
            _factory.HistoricalSchoolYear,
            TimetableReadScopeKinds.Room,
            "S9",
            collegialHistorical);
        Assert.Equal("s9", historicalRoom.ResolvedKey);
        Assert.NotNull(historicalRoom.AvailableRooms);
        TimetableRoomOptionDto s9Option = Assert.Single(historicalRoom.AvailableRooms);
        Assert.Equal("s9", s9Option.Key);
        Assert.Equal("S9", s9Option.Label);
        Assert.Equal("hist-act-1", Assert.Single(historicalRoom.Activities).ActivityId);

        TimetableReadScreenResponse currentRoomInHistorical = await sliceClient.GetScreenAsync(
            _factory.HistoricalSchoolYear,
            TimetableReadScopeKinds.Room,
            "S1",
            collegialHistorical);
        Assert.Null(currentRoomInHistorical.ResolvedKey);
        Assert.Empty(currentRoomInHistorical.Activities);

        // Missing timetable row in historical Qualifiant yields empty catalog and null ResolvedKey.
        TimetableReadScreenResponse missingDoc = await sliceClient.GetScreenAsync(
            _factory.HistoricalSchoolYear,
            TimetableReadScopeKinds.Room,
            key: null,
            qualifiantHistorical,
            autoSelectDefault: true);
        Assert.False(missingDoc.HasTimetable);
        Assert.Null(missingDoc.ResolvedKey);
        Assert.Empty(missingDoc.Activities);
        Assert.NotNull(missingDoc.AvailableRooms);
        Assert.Empty(missingDoc.AvailableRooms);
    }

    [Fact]
    public async Task RoomQueryEnforcesTimetableAndTimetableRoomsPermissionsAndOverrides()
    {
        await SeedTimetableDataAsync(_factory.CurrentSchoolYear);

        string teacherUserName = $"teacher-room-{Guid.NewGuid():N}";
        await using (Pencil2DbContext db = _factory.CreateUnguardedDbContext())
        {
            IPasswordHasher hasher = _factory.Services.GetRequiredService<IPasswordHasher>();
            // Former teacher account now holds Spécialiste (no timetable pages).
            UserAccount teacherAccount = new()
            {
                Name = teacherUserName,
                FullName = teacherUserName,
                Email = $"{teacherUserName}@pencil2.test",
                PasswordHash = hasher.Hash(Pencil2ServerTestFactory.TestPassword),
                Role = Roles.Specialiste,
                Disabled = false,
            };
            db.Users.Add(teacherAccount);
            await db.SaveChangesAsync();
        }

        Pencil2HttpPilotClient teacherPilot = _factory.CreatePilotClient();
        LoginResponse teacherLogin = await teacherPilot.LoginAsync(new LoginRequest(
            teacherUserName,
            Pencil2ServerTestFactory.TestPassword));
        teacherPilot.SetDestination(CycleCodes.Collegial, _factory.CurrentSchoolYear);

        using HttpClient http = _factory.CreateClient();
        LoginResponse supervisorLogin = await LoginAsync(
            http,
            Pencil2ServerTestFactory.SupervisorUserName,
            Pencil2ServerTestFactory.TestPassword);

        TimetableReadSliceHttpClient sliceClient = new(http);
        TimetableReadSliceCallScope teacherScope = new(
            teacherLogin.SessionToken,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear,
            "0.1.0");
        TimetableReadSliceCallScope supervisorScope = new(
            supervisorLogin.SessionToken,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear,
            "0.1.0");

        // 1. Fixed matrix: Spécialiste has neither "timetable" nor "timetable-rooms";
        //    the Censeur has both.
        SettingsBootstrapResponse teacherBootstrap = await teacherPilot.GetSettingsBootstrapAsync();
        Assert.True(teacherBootstrap.SupportsTimetableRoomScope);
        Assert.DoesNotContain("timetable", teacherBootstrap.AllowedPages);
        Assert.DoesNotContain("timetable-rooms", teacherBootstrap.AllowedPages);

        Pencil2ApiException teacherDenied = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            sliceClient.GetScreenAsync(
                _factory.CurrentSchoolYear,
                TimetableReadScopeKinds.Room,
                "S1",
                teacherScope));
        Assert.Equal(HttpStatusCode.Forbidden, teacherDenied.StatusCode);
        Assert.Equal(AuthorizationErrorCodes.Forbidden, teacherDenied.ErrorCode);

        Pencil2ApiException teacherSectionDenied = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            sliceClient.GetScreenAsync(
                _factory.CurrentSchoolYear,
                TimetableReadScopeKinds.Section,
                "1AC-1",
                teacherScope));
        Assert.Equal(HttpStatusCode.Forbidden, teacherSectionDenied.StatusCode);

        TimetableReadScreenResponse supervisorAllowed = await sliceClient.GetScreenAsync(
            _factory.CurrentSchoolYear,
            TimetableReadScopeKinds.Room,
            "S1",
            supervisorScope);
        Assert.Equal("s1", supervisorAllowed.ResolvedKey);
        Assert.Equal("c-act-1", Assert.Single(supervisorAllowed.Activities).ActivityId);

        try
        {
            // 2. Legacy page_role_access rows are inert: granting "timetable-rooms"
            //    to Spécialiste and excluding the Censeur changes neither outcome.
            await using (Pencil2DbContext db = _factory.CreateUnguardedDbContext())
            {
                db.PageRoleAccess.AddRange(
                    new PageRoleAccessRow
                    {
                        PageKey = "timetable-rooms",
                        Role = Roles.Specialiste,
                        Allowed = true,
                    },
                    new PageRoleAccessRow
                    {
                        PageKey = "timetable-rooms",
                        Role = Roles.Censeur,
                        Allowed = false,
                    });
                await db.SaveChangesAsync();
            }

            SettingsBootstrapResponse teacherOverrideBootstrap = await teacherPilot.GetSettingsBootstrapAsync();
            Assert.DoesNotContain("timetable-rooms", teacherOverrideBootstrap.AllowedPages);

            Pencil2ApiException teacherStillDenied = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
                sliceClient.GetScreenAsync(
                    _factory.CurrentSchoolYear,
                    TimetableReadScopeKinds.Room,
                    "S1",
                    teacherScope));
            Assert.Equal(HttpStatusCode.Forbidden, teacherStillDenied.StatusCode);
            Assert.Equal(AuthorizationErrorCodes.Forbidden, teacherStillDenied.ErrorCode);

            TimetableReadScreenResponse supervisorStillAllowed = await sliceClient.GetScreenAsync(
                _factory.CurrentSchoolYear,
                TimetableReadScopeKinds.Room,
                "S1",
                supervisorScope);
            Assert.Equal("s1", supervisorStillAllowed.ResolvedKey);
            Assert.Equal("c-act-1", Assert.Single(supervisorStillAllowed.Activities).ActivityId);

            // 3. Denying parent "timetable" for Spécialiste is equally inert.
            await using (Pencil2DbContext db = _factory.CreateUnguardedDbContext())
            {
                db.PageRoleAccess.Add(new PageRoleAccessRow
                {
                    PageKey = "timetable",
                    Role = Roles.Specialiste,
                    Allowed = false,
                });
                await db.SaveChangesAsync();
            }

            Pencil2ApiException parentDenied = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
                sliceClient.GetScreenAsync(
                    _factory.CurrentSchoolYear,
                    TimetableReadScopeKinds.Room,
                    "S1",
                    teacherScope));
            Assert.Equal(HttpStatusCode.Forbidden, parentDenied.StatusCode);
            Assert.Equal(AuthorizationErrorCodes.Forbidden, parentDenied.ErrorCode);
        }
        finally
        {
            await using Pencil2DbContext cleanup = _factory.CreateUnguardedDbContext();
            List<PageRoleAccessRow> rows = await cleanup.PageRoleAccess
                .Where(r => r.PageKey == "timetable" || r.PageKey == "timetable-rooms")
                .ToListAsync();
            cleanup.PageRoleAccess.RemoveRange(rows);
            await cleanup.SaveChangesAsync();
        }
    }

    private async Task SeedTimetableDataAsync(string schoolYear)
    {
        TeacherIdentity q1 = new("tafwij:Q1", 201, "Shared Display Name", "Shared Display Name", "TEACHER_Q1", "TEACHER_Q1", "matched");
        TeacherIdentity q2 = new("tafwij:Q2", 202, "Shared Display Name", "Shared Display Name", "TEACHER_Q2", "TEACHER_Q2", "matched");
        TeacherIdentity q3 = new("tafwij:Q3", 203, "Nadia Alami", "Nadia Alami", "TEACHER_Q3", "TEACHER_Q3", "matched");

        TimetableDocument qualifiantDoc = new()
        {
            Subjects = ["الفيزياء", "الفلسفة", "المعلوميات"],
            Classes = ["2BAC-1", "2BAC-2"],
            Teachers =
            [
                new TimetableTeacherMeta { Key = q1.TeacherKey, TeacherId = q1.TeacherId, DisplayName = q1.DisplayName, TeacherName = q1.TeacherName, SourceName = q1.SourceName },
                new TimetableTeacherMeta { Key = q2.TeacherKey, TeacherId = q2.TeacherId, DisplayName = q2.DisplayName, TeacherName = q2.TeacherName, SourceName = q2.SourceName },
                new TimetableTeacherMeta { Key = q3.TeacherKey, TeacherId = q3.TeacherId, DisplayName = q3.DisplayName, TeacherName = q3.TeacherName, SourceName = q3.SourceName },
            ],
            Activities =
            [
                new TimetableActivity(
                    "q-g1",
                    q1.TeacherKey,
                    new SubjectIdentity("PC", "الفيزياء"),
                    "FET_2BAC1:G1",
                    RoomIdentity.Create("Lab 1"),
                    TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 1),
                    q1,
                    [new StudentGroupReference("2BAC-1", "G1", "FET_2BAC1:G1")]),
                new TimetableActivity(
                    "q-g2",
                    q3.TeacherKey,
                    new SubjectIdentity("INFO", "المعلوميات"),
                    "FET_2BAC1:G2",
                    RoomIdentity.Create("Lab 2"),
                    TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 1),
                    q3,
                    [new StudentGroupReference("2BAC-1", "G2", "FET_2BAC1:G2")]),
                new TimetableActivity(
                    "q-joint",
                    q1.TeacherKey,
                    new SubjectIdentity("PHILO", "الفلسفة"),
                    "2BAC-1 + 2BAC-2",
                    RoomIdentity.Create("Amphi"),
                    TimetableSpan.Create(TimetableDays.Tuesday, DayPeriod.Morning, "H2", 2),
                    q1,
                    [
                        new StudentGroupReference("2BAC-1", null, "FET_2BAC1"),
                        new StudentGroupReference("2BAC-2", null, "FET_2BAC2"),
                    ],
                    ActivitySourceMetadata.FromFet("joint-src-1", "Joint")),
                new TimetableActivity(
                    "q-solo-2bac2",
                    q2.TeacherKey,
                    new SubjectIdentity("PC", "الفيزياء"),
                    "2BAC-2",
                    RoomIdentity.Create("Salle 4"),
                    TimetableSpan.Create(TimetableDays.Wednesday, DayPeriod.Afternoon, "H1", 1),
                    q2,
                    [new StudentGroupReference("2BAC-2", null, "2BAC-2")]),
            ],
        };

        TeacherIdentity c1 = new("tafwij:C1", 101, "أستاذ الإعدادي", "أستاذ الإعدادي", "TEACHER_C1", "TEACHER_C1", "matched");
        TimetableDocument collegialDoc = new()
        {
            Subjects = ["الرياضيات"],
            Classes = ["1AC-1"],
            Activities =
            [
                new TimetableActivity(
                    "c-act-1",
                    c1.TeacherKey,
                    new SubjectIdentity("MATH", "الرياضيات"),
                    "1AC-1",
                    RoomIdentity.Create("S1"),
                    TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 1),
                    c1,
                    [new StudentGroupReference("1AC-1", null, "1AC-1")]),
            ],
        };

        await UpsertTimetableRowAsync(schoolYear, CycleCodes.Qualifiant, TimetableDocumentCodec.Encode(qualifiantDoc));
        await UpsertTimetableRowAsync(schoolYear, CycleCodes.Collegial, TimetableDocumentCodec.Encode(collegialDoc));
    }

    private async Task SeedHistoricalTimetableAsync(string historicalYear)
    {
        TeacherIdentity h1 = new("tafwij:H1", 301, "أستاذ تاريخي", "أستاذ تاريخي");
        TimetableDocument histDoc = new()
        {
            Subjects = ["التاريخ"],
            Classes = ["1AC-1"],
            Activities =
            [
                new TimetableActivity(
                    "hist-act-1",
                    h1.TeacherKey,
                    new SubjectIdentity("HIST", "التاريخ"),
                    "1AC-1",
                    RoomIdentity.Create("S9"),
                    TimetableSpan.Create(TimetableDays.Thursday, DayPeriod.Morning, "H3", 1),
                    h1,
                    [new StudentGroupReference("1AC-1", null, "1AC-1")]),
            ],
        };

        await UpsertTimetableRowAsync(historicalYear, CycleCodes.Collegial, TimetableDocumentCodec.Encode(histDoc));
    }

    private async Task UpsertTimetableRowAsync(string schoolYear, string cycleCode, string dataJson)
    {
        await using Pencil2DbContext db = _factory.CreateUnguardedDbContext();
        TimetableDataRow? existing = await db.TimetableData
            .FirstOrDefaultAsync(r => r.SchoolYear == schoolYear && r.CycleCode == cycleCode);
        if (existing is null)
        {
            db.TimetableData.Add(new TimetableDataRow
            {
                SchoolYear = schoolYear,
                CycleCode = cycleCode,
                DataJson = dataJson,
                Revision = 1,
                GenerationId = Guid.NewGuid().ToString("N"),
                UpdatedAt = DateTime.UtcNow,
            });
        }
        else
        {
            existing.DataJson = dataJson;
            existing.Revision++;
            existing.UpdatedAt = DateTime.UtcNow;
        }

        await db.SaveChangesAsync();
    }

    private static async Task<LoginResponse> LoginAsync(HttpClient http, string userName, string password)
    {
        using HttpResponseMessage response = await http.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest(userName, password));
        response.EnsureSuccessStatusCode();
        LoginResponse? payload = await response.Content.ReadFromJsonAsync<LoginResponse>();
        Assert.NotNull(payload);
        return payload;
    }
}
