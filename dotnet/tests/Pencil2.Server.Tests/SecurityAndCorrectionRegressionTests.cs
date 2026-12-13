using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Identity;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class SecurityAndCorrectionRegressionTests(Pencil2ServerTestFactory factory)
    : IClassFixture<Pencil2ServerTestFactory>
{
    private readonly Pencil2ServerTestFactory _factory = factory;

    [Fact]
    public async Task DisabledAccountRevokesLiveOpaqueSessionImmediately()
    {
        string tempUserName = $"temp-disabled-{Guid.NewGuid():N}";
        long tempUserId;

        await using (Pencil2DbContext db = _factory.CreateDbContext())
        {
            IPasswordHasher hasher = _factory.Services.GetRequiredService<IPasswordHasher>();
            UserAccount account = new()
            {
                Name = tempUserName,
                FullName = tempUserName,
                Email = $"{tempUserName}@school.test",
                Role = Roles.Surveillant,
                PasswordHash = hasher.Hash(Pencil2ServerTestFactory.TestPassword),
                Disabled = false,
            };
            db.Users.Add(account);
            await db.SaveChangesAsync();
            tempUserId = account.Id;
        }

        Pencil2HttpPilotClient client = _factory.CreatePilotClient();
        await client.LoginAsync(new LoginRequest(tempUserName, Pencil2ServerTestFactory.TestPassword));
        client.ActiveCycleCode = CycleCodes.Collegial;

        SessionInfoDto active = await client.GetMeAsync();
        Assert.Equal(tempUserId, active.UserId);

        // Disable account directly in DB without calling logout.
        await using (Pencil2DbContext db = _factory.CreateDbContext())
        {
            UserAccount account = await db.Users.SingleAsync(u => u.Id == tempUserId);
            account.Disabled = true;
            await db.SaveChangesAsync();
        }

        Pencil2ApiException ex = await Assert.ThrowsAsync<Pencil2ApiException>(() => client.GetMeAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, ex.StatusCode);
        Assert.Equal("ACCOUNT_DISABLED", ex.ErrorCode);
    }

    [Fact]
    public async Task LegacyCycleGrantRemovalDoesNotRestrictLiveSessionButUnknownCycleIsRefused()
    {
        string tempUserName = $"temp-cycle-{Guid.NewGuid():N}";
        long tempUserId;

        await using (Pencil2DbContext db = _factory.CreateDbContext())
        {
            IPasswordHasher hasher = _factory.Services.GetRequiredService<IPasswordHasher>();
            UserAccount account = new()
            {
                Name = tempUserName,
                FullName = tempUserName,
                Email = $"{tempUserName}@school.test",
                Role = Roles.Censeur,
                PasswordHash = hasher.Hash(Pencil2ServerTestFactory.TestPassword),
                Disabled = false,
            };
            db.Users.Add(account);
            await db.SaveChangesAsync();
            tempUserId = account.Id;

            // Historical grant row, retained as inert data after ADR 0004.
            db.UserCycleAccess.Add(new UserCycleAccessRow
            {
                UserId = tempUserId,
                CycleCode = CycleCodes.Collegial,
            });
            await db.SaveChangesAsync();
        }

        Pencil2HttpPilotClient client = _factory.CreatePilotClient();
        await client.LoginAsync(new LoginRequest(tempUserName, Pencil2ServerTestFactory.TestPassword));
        client.ActiveCycleCode = CycleCodes.Collegial;

        StudentListResponse before = await client.ListStudentsAsync(new StudentListRequest(_factory.CurrentSchoolYear));
        Assert.NotEmpty(before.Items);

        // Removing the legacy row while the session stays live changes nothing:
        // the fixed matrix grants every supported cycle to every stored role.
        await using (Pencil2DbContext db = _factory.CreateDbContext())
        {
            UserCycleAccessRow grant = await db.UserCycleAccess.SingleAsync(
                g => g.UserId == tempUserId && g.CycleCode == CycleCodes.Collegial);
            db.UserCycleAccess.Remove(grant);
            await db.SaveChangesAsync();
        }

        StudentListResponse afterRemoval = await client.ListStudentsAsync(new StudentListRequest(_factory.CurrentSchoolYear));
        Assert.NotEmpty(afterRemoval.Items);

        client.ActiveCycleCode = CycleCodes.Qualifiant;
        StudentListResponse qualifiant = await client.ListStudentsAsync(new StudentListRequest(_factory.CurrentSchoolYear));
        Assert.Contains(qualifiant.Items, student => student.Code == Pencil2ServerTestFactory.QualifiantStudent1Code);

        client.ActiveCycleCode = "cycle-inexistant";
        Pencil2ApiException ex = await Assert.ThrowsAsync<Pencil2ApiException>(
            () => client.ListStudentsAsync(new StudentListRequest(_factory.CurrentSchoolYear)));
        Assert.Equal(HttpStatusCode.Forbidden, ex.StatusCode);
        Assert.Equal("CYCLE_FORBIDDEN", ex.ErrorCode);
    }

    [Fact]
    public async Task LegacyPageRoleRowsDoNotRestrictRosterReadEndpoint()
    {
        string tempUserName = $"temp-viewer-{Guid.NewGuid():N}";
        await using (Pencil2DbContext db = _factory.CreateDbContext())
        {
            IPasswordHasher hasher = _factory.Services.GetRequiredService<IPasswordHasher>();
            // Former viewer holds Spécialiste, whose fixed matrix includes students-list.
            UserAccount viewer = new()
            {
                Name = tempUserName,
                FullName = tempUserName,
                Email = $"{tempUserName}@school.test",
                Role = Roles.Specialiste,
                PasswordHash = hasher.Hash(Pencil2ServerTestFactory.TestPassword),
                Disabled = false,
            };
            db.Users.Add(viewer);
            await db.SaveChangesAsync();

            // Historical rows restricting students-list would deny Spécialiste if
            // they were still read; under ADR 0004 they are inert and must not.
            db.PageRoleAccess.AddRange(
                new PageRoleAccessRow { PageKey = "students-list", Role = Roles.Directeur, Allowed = true },
                new PageRoleAccessRow { PageKey = "students-list", Role = Roles.Censeur, Allowed = true },
                new PageRoleAccessRow { PageKey = "students-list", Role = Roles.Surveillant, Allowed = true },
                new PageRoleAccessRow { PageKey = "students-list", Role = Roles.Specialiste, Allowed = false });
            await db.SaveChangesAsync();
        }

        try
        {
            Pencil2HttpPilotClient client = _factory.CreatePilotClient();
            await client.LoginAsync(new LoginRequest(tempUserName, Pencil2ServerTestFactory.TestPassword));
            client.ActiveCycleCode = CycleCodes.Collegial;

            StudentListResponse list = await client.ListStudentsAsync(
                new StudentListRequest(_factory.CurrentSchoolYear));
            Assert.NotEmpty(list.Items);
        }
        finally
        {
            await using Pencil2DbContext cleanup = _factory.CreateDbContext();
            List<PageRoleAccessRow> rows = await cleanup.PageRoleAccess
                .Where(r => r.PageKey == "students-list")
                .ToListAsync();
            cleanup.PageRoleAccess.RemoveRange(rows);
            await cleanup.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task IdempotencyReplayAcrossDifferentCycleReturns409Conflict()
    {
        Pencil2HttpPilotClient client = _factory.CreatePilotClient();
        await client.LoginAsync(
            new LoginRequest(Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword));

        DateOnly absenceDate = Pencil2ServerTestFactory.GetValidAbsenceDate(nonSundayDaysBack: 4);
        string opId = $"op-cycle-scope-{Guid.NewGuid():N}";

        client.ActiveCycleCode = CycleCodes.Collegial;
        SaveDailyAbsencesRequest collegialRequest = new(
            _factory.CurrentSchoolYear,
            Pencil2ServerTestFactory.CollegialSection,
            absenceDate,
            [
                new DailyAbsenceRowDto(
                    Pencil2ServerTestFactory.CollegialStudent1Code,
                    AbsenceTypeText.Unjustified,
                    Hours: 1.0,
                    IsFullDay: false,
                    SlotKey: "8-9"),
            ],
            []);

        SaveDailyAbsencesResponse first = await client.SaveDailyAbsencesAsync(collegialRequest, operationId: opId);
        Assert.Equal(opId, first.OperationId);

        // Reuse the SAME OperationId under a different X-Cycle-Code header — MUST NOT replay collegial result.
        client.ActiveCycleCode = CycleCodes.Qualifiant;
        Pencil2ApiException conflict = await Assert.ThrowsAsync<Pencil2ApiException>(
            () => client.SaveDailyAbsencesAsync(collegialRequest, operationId: opId));
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal("OPERATION_ID_PAYLOAD_MISMATCH", conflict.ErrorCode);
    }

    [Fact]
    public async Task SaveDailyAbsencesRejectsInvalidAbsenceTypeDateYearMismatchAndSectionMismatch()
    {
        Pencil2HttpPilotClient client = _factory.CreatePilotClient();
        await client.LoginAsync(
            new LoginRequest(Pencil2ServerTestFactory.GuardianUserName, Pencil2ServerTestFactory.TestPassword));
        client.ActiveCycleCode = CycleCodes.Collegial;

        DateOnly validDate = Pencil2ServerTestFactory.GetValidAbsenceDate(nonSundayDaysBack: 5);

        // 1. Invalid AbsenceType
        SaveDailyAbsencesRequest badType = new(
            _factory.CurrentSchoolYear,
            Pencil2ServerTestFactory.CollegialSection,
            validDate,
            [new DailyAbsenceRowDto(Pencil2ServerTestFactory.CollegialStudent1Code, "bogus-type", 1.0, false, "8-9")],
            []);
        Pencil2ApiException typeEx = await Assert.ThrowsAsync<Pencil2ApiException>(
            () => client.SaveDailyAbsencesAsync(badType, operationId: $"op-bad-type-{Guid.NewGuid():N}"));
        Assert.Equal(HttpStatusCode.BadRequest, typeEx.StatusCode);
        Assert.Equal("INVALID_ABSENCE_ROW", typeEx.ErrorCode);

        // 2. Date outside supplied school year
        SaveDailyAbsencesRequest wrongYearDate = new(
            _factory.CurrentSchoolYear,
            Pencil2ServerTestFactory.CollegialSection,
            validDate.AddYears(-2),
            [],
            []);
        Pencil2ApiException dateEx = await Assert.ThrowsAsync<Pencil2ApiException>(
            () => client.SaveDailyAbsencesAsync(wrongYearDate, operationId: $"op-bad-date-{Guid.NewGuid():N}"));
        Assert.Equal(HttpStatusCode.BadRequest, dateEx.StatusCode);
        Assert.Equal("DATE_SCHOOL_YEAR_MISMATCH", dateEx.ErrorCode);

        // 3. Student not in submitted section
        SaveDailyAbsencesRequest wrongSection = new(
            _factory.CurrentSchoolYear,
            "9AC-OTHER",
            validDate,
            [new DailyAbsenceRowDto(Pencil2ServerTestFactory.CollegialStudent1Code, AbsenceTypeText.Unjustified, 1.0, false, "8-9")],
            []);
        Pencil2ApiException sectionEx = await Assert.ThrowsAsync<Pencil2ApiException>(
            () => client.SaveDailyAbsencesAsync(wrongSection, operationId: $"op-bad-sec-{Guid.NewGuid():N}"));
        Assert.Equal(HttpStatusCode.BadRequest, sectionEx.StatusCode);
        Assert.Equal("STUDENT_SECTION_MISMATCH", sectionEx.ErrorCode);
    }

    [Fact]
    public async Task CorrectionPreparationRejectsBlankReason()
    {
        Pencil2HttpPilotClient client = _factory.CreatePilotClient();
        await client.LoginAsync(
            new LoginRequest(Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword));
        client.ActiveCycleCode = CycleCodes.Collegial;
        client.SelectedSchoolYear = _factory.HistoricalSchoolYear;

        CorrectionPrepareRequest request = new(
            OperationName: "absences.historical-correct",
            SchoolYear: _factory.HistoricalSchoolYear,
            CycleCode: CycleCodes.Collegial,
            CapabilityName: nameof(Capability.AbsencesWrite),
            EntityType: "AbsenceDay",
            EntityId: "1:2025-01-01",
            Reason: "  ");

        Pencil2ApiException error = await Assert.ThrowsAsync<Pencil2ApiException>(
            () => client.PrepareCorrectionAsync(request));

        Assert.Equal(HttpStatusCode.BadRequest, error.StatusCode);
        Assert.Equal("CORRECTION_REASON_REQUIRED", error.ErrorCode);
    }

    [Fact]
    public async Task HistoricalAbsenceCorrectionCompletesViaConfirmedEnvelopeAndRejectsTokenReplay()
    {
        // Seed a student in the historical closed school year.
        string histYear = _factory.HistoricalSchoolYear;
        int histStartYear = int.Parse(histYear[..4], System.Globalization.CultureInfo.InvariantCulture);
        DateOnly histDate = new(histStartYear, 10, 15);
        if (histDate.DayOfWeek == DayOfWeek.Sunday)
        {
            histDate = histDate.AddDays(1);
        }

        string histStudentCode = $"HIST-{Guid.NewGuid():N}"[..14];
        long histStudentId;

        await using (Pencil2DbContext db = _factory.CreateUnguardedDbContext())
        {
            if (!await db.Sections.AnyAsync(s => s.SectionCode == Pencil2ServerTestFactory.CollegialSection && s.SchoolYear == histYear))
            {
                db.Sections.Add(new Pencil2.Domain.Lookups.Section
                {
                    SectionCode = Pencil2ServerTestFactory.CollegialSection,
                    RawName = Pencil2ServerTestFactory.CollegialSection,
                    NormalizedName = "1ac-1",
                    SchoolYear = histYear,
                    CycleCode = CycleCodes.Collegial,
                    LevelCode = "1AC",
                    IsActive = true,
                });
                await db.SaveChangesAsync();
            }

            Student histStudent = new()
            {
                Code = histStudentCode,
                FullName = "Historical Correction Student",
                NormalizedFullName = "historical correction student",
                Section = Pencil2ServerTestFactory.CollegialSection,
                Level = "1AC",
                SchoolYear = histYear,
                CycleCode = CycleCodes.Collegial,
                Status = StudentStatus.Active,
                RegistrationType = "new",
            };
            db.Students.Add(histStudent);
            await db.SaveChangesAsync();
            histStudentId = histStudent.Id;
        }

        Pencil2HttpPilotClient client = _factory.CreatePilotClient();
        await client.LoginAsync(
            new LoginRequest(Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword));
        client.ActiveCycleCode = CycleCodes.Collegial;
        client.SelectedSchoolYear = histYear;

        // Build the correction from the authorized snapshot read, as the WPF pilot does.
        HistoricalAbsenceSnapshotDto snapshot = await client.GetHistoricalAbsenceSnapshotAsync(histStudentId, histYear, histDate);
        Assert.Equal(histStudentId, snapshot.StudentId);
        Assert.Equal(CycleCodes.Collegial, snapshot.CycleCode);
        Assert.Null(snapshot.Day);
        Assert.Equal(AbsenceCorrection.Fingerprint(null, [], [], []), snapshot.StateHash);

        client.ActiveCycleCode = CycleCodes.Qualifiant;
        Pencil2ApiException missing = await Assert.ThrowsAsync<Pencil2ApiException>(
            () => client.GetHistoricalAbsenceSnapshotAsync(histStudentId, histYear, histDate));
        Assert.Equal("ABSENCE_CORRECTION_STUDENT_NOT_FOUND", missing.ErrorCode);
        client.ActiveCycleCode = CycleCodes.Collegial;

        string emptyStateHash = snapshot.StateHash;
        const string correctionReason = "تصحيح سجل غياب تاريخي بعد مراجعة الورقة الأصلية";

        AbsenceDayCorrectionProposal proposal = new(
            IsFullDay: false,
            Slots: "8-9,9-10",
            Hours: 2.0,
            AbsenceType: AbsenceType.Unjustified,
            Reason: "تأخر غير مبرر");
        AbsenceMonthlyImpact[] expectedImpact =
        [
            new AbsenceMonthlyImpact(AbsenceType.Unjustified, OldHours: 0.0, OldDays: 0.0, NewHours: 2.0, NewDays: 0.0),
        ];

        AbsenceCorrectionRequest domainRequest = new(
            StudentId: histStudentId,
            StudentCode: histStudentCode,
            SchoolYear: histYear,
            CycleCode: CycleCodes.Collegial,
            Section: Pencil2ServerTestFactory.CollegialSection,
            AbsenceDate: histDate,
            ExpectedDayId: null,
            ExpectedStateHash: emptyStateHash,
            ExpectedImpact: expectedImpact,
            ProposedDay: proposal,
            Reason: correctionReason);
        CorrectionOperation op = AbsenceCorrection.For(domainRequest);

        CorrectionPrepareResponse prepared = await client.PrepareCorrectionAsync(new CorrectionPrepareRequest(
            OperationName: op.Name,
            SchoolYear: op.SchoolYear,
            CycleCode: op.CycleCode,
            CapabilityName: nameof(Capability.AbsencesWrite),
            EntityType: op.Target.EntityType,
            EntityId: op.Target.EntityId,
            RelatedSection: op.Target.RelatedSection,
            InputDigest: op.Target.InputDigest,
            SectionSpecified: op.Target.SectionSpecified,
            Reason: correctionReason));

        HistoricalAbsenceCorrectRequest httpRequest = new(
            StudentId: histStudentId,
            StudentCode: histStudentCode,
            SchoolYear: histYear,
            Section: Pencil2ServerTestFactory.CollegialSection,
            AbsenceDate: histDate,
            ExpectedDayId: null,
            ExpectedStateHash: emptyStateHash,
            ExpectedImpact:
            [
                new HistoricalAbsenceMonthlyImpactDto(AbsenceTypeText.Unjustified, 0.0, 0.0, 2.0, 0.0),
            ],
            ProposedDay: new HistoricalAbsenceDayProposalDto(
                IsFullDay: false,
                Slots: "8-9,9-10",
                Hours: 2.0,
                AbsenceType: AbsenceTypeText.Unjustified,
                Reason: "تأخر غير مبرر"),
            ConfirmedCorrection: new ConfirmedCorrectionEnvelope(prepared.Token, correctionReason));

        string opId = $"op-hist-correct-{Guid.NewGuid():N}";
        Pencil2ApiException reasonMismatch = await Assert.ThrowsAsync<Pencil2ApiException>(
            () => client.CorrectHistoricalAbsenceAsync(
                httpRequest with
                {
                    ConfirmedCorrection = new ConfirmedCorrectionEnvelope(prepared.Token, "سبب مختلف"),
                },
                operationId: $"op-hist-reason-{Guid.NewGuid():N}"));
        Assert.Equal("CORRECTION_TOKEN_MISMATCH", reasonMismatch.ErrorCode);

        HistoricalAbsenceCorrectResponse first = await client.CorrectHistoricalAbsenceAsync(httpRequest, operationId: opId);
        Assert.Equal(opId, first.OperationId);

        // Same OperationId replay returns the cached 200 OK without consuming/failing on the used token!
        HistoricalAbsenceCorrectResponse replayed = await client.CorrectHistoricalAbsenceAsync(httpRequest, operationId: opId);
        Assert.Equal(first, replayed);

        // New OperationId with the SAME already-used correction token MUST fail as replayed!
        Pencil2ApiException tokenReplay = await Assert.ThrowsAsync<Pencil2ApiException>(
            () => client.CorrectHistoricalAbsenceAsync(httpRequest, operationId: $"op-hist-replay-{Guid.NewGuid():N}"));
        Assert.Equal("CORRECTION_TOKEN_REPLAYED", tokenReplay.ErrorCode);

        // Verify persisted row + single audit trail in DB.
        await using Pencil2DbContext verify = _factory.CreateDbContext();
        AbsenceDay persisted = await verify.AbsenceDays.AsNoTracking()
            .SingleAsync(d => d.StudentCode == histStudentCode && d.AbsenceDate == histDate);
        Assert.Equal(2.0, persisted.Hours);
        HistoricalAbsenceSnapshotDto refreshed = await client.GetHistoricalAbsenceSnapshotAsync(histStudentId, histYear, histDate);
        Assert.Equal(persisted.Id, refreshed.Day?.Id);
        Assert.Contains(refreshed.MonthlyRows, row => row.Hours == 2.0);
        Assert.NotEqual(snapshot.StateHash, refreshed.StateHash);

        List<AuditLogEntry> audits = await verify.AuditLog.AsNoTracking()
            .Where(a => a.EntityType == nameof(AbsenceDay) && a.EntityId == op.Target.EntityId)
            .ToListAsync();
        AuditLogEntry audit = Assert.Single(audits);
        Assert.Equal(_factory.PrincipalUserId, audit.ActorUserId);
        Assert.Equal(correctionReason, audit.Reason);
        Assert.Equal(CycleCodes.Collegial, audit.CycleCode);
    }
}
