using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.ImportCenter;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Identity;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class Neon05SelectedDestinationContractTests(Pencil2ServerTestFactory factory)
    : IClassFixture<Pencil2ServerTestFactory>
{
    private readonly Pencil2ServerTestFactory _factory = factory;

    [Fact]
    public async Task DepartedStatusRefusesAStudentOutsideTheSelectedWritableYearAndCapsTheBatch()
    {
        string preparingYear = SchoolYearCalendar.GetFollowingYear(_factory.CurrentSchoolYear);
        int studentId = await EnsurePreparingStudentAsync(preparingYear);

        using HttpClient http = _factory.CreateClient();
        LoginResponse login = await LoginAsync(http);
        ImportCenterPilotClient client = new(http);
        PilotImportCallScope scope = new(
            login.SessionToken,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear,
            "0.1.0");

        Pencil2ApiException scopeError = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.UpdateDepartedStatusAsync(
                new ImportDepartedStatusRequest(
                    _factory.CurrentSchoolYear,
                    [new ImportDepartedStatusItemDto(studentId, StudentStatusCodes.Dropout)]),
                Guid.NewGuid().ToString("N"),
                scope));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, scopeError.StatusCode);
        Assert.Equal("SESSION_SCHOOL_YEAR_MISMATCH", scopeError.ErrorCode);

        ImportDepartedStatusItemDto[] oversized = Enumerable
            .Range(1, Student.MaxStatusBulkBatch + 1)
            .Select(id => new ImportDepartedStatusItemDto(id, StudentStatusCodes.Dropout))
            .ToArray();
        Pencil2ApiException batchError = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.UpdateDepartedStatusAsync(
                new ImportDepartedStatusRequest(_factory.CurrentSchoolYear, oversized),
                Guid.NewGuid().ToString("N"),
                scope));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, batchError.StatusCode);

        await using Pencil2DbContext verify = _factory.CreateUnguardedDbContext();
        Assert.Equal(StudentStatus.Active, await verify.Students
            .Where(row => row.Id == studentId)
            .Select(row => row.Status)
            .SingleAsync());
    }

    [Fact]
    public async Task CorrespondenceMarkPrintedRefusesAnIdOutsideTheSelectedYear()
    {
        string preparingYear = SchoolYearCalendar.GetFollowingYear(_factory.CurrentSchoolYear);
        long letterId = await EnsureCorrespondenceLetterAsync(
            preparingYear,
            $"NEON05-CORR-{Guid.NewGuid():N}"[..24],
            printed: false);

        using HttpClient http = _factory.CreateClient();
        LoginResponse login = await LoginAsync(http);
        CorrespondenceReadHttpClient client = new(http);
        CorrespondenceCallScope scope = new(
            login.SessionToken,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear,
            "0.1.0");

        Pencil2ApiException singleError = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.MarkPrintedAsync(
                letterId,
                _factory.CurrentSchoolYear,
                scope,
                Guid.NewGuid().ToString("N")));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, singleError.StatusCode);
        Assert.Equal("SESSION_SCHOOL_YEAR_MISMATCH", singleError.ErrorCode);

        Pencil2ApiException batchError = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.MarkPrintedBatchAsync(
                new MarkCorrespondencePrintedBatchRequest(_factory.CurrentSchoolYear, [letterId]),
                scope,
                Guid.NewGuid().ToString("N")));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, batchError.StatusCode);
        Assert.Equal("SESSION_SCHOOL_YEAR_MISMATCH", batchError.ErrorCode);

        await using Pencil2DbContext verify = _factory.CreateUnguardedDbContext();
        Assert.False(await verify.CorrespondenceLetters
            .Where(row => row.Id == letterId)
            .Select(row => row.Printed)
            .SingleAsync());
    }

    [Fact]
    public async Task AnnualAbsenceDeleteRefusesAnIdFromAnotherWritableYear()
    {
        string preparingYear = SchoolYearCalendar.GetFollowingYear(_factory.CurrentSchoolYear);
        long absenceId = await EnsurePreparingAbsenceAsync(preparingYear);

        using HttpClient http = _factory.CreateClient();
        LoginResponse login = await LoginAsync(http);
        using HttpRequestMessage request = CreateRequest(
            HttpMethod.Delete,
            $"/api/v1/absences/students/{absenceId}?schoolYear={Uri.EscapeDataString(_factory.CurrentSchoolYear)}",
            login.SessionToken,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear,
            Guid.NewGuid().ToString("N"));
        using HttpResponseMessage response = await http.SendAsync(request);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        ApiErrorResponse? error = await response.Content.ReadFromJsonAsync<ApiErrorResponse>();
        Assert.NotNull(error);
        Assert.Equal("SESSION_SCHOOL_YEAR_MISMATCH", error.Code);

        await using Pencil2DbContext verify = _factory.CreateUnguardedDbContext();
        Assert.True(await verify.Absences.AnyAsync(row => row.Id == absenceId));
    }

    [Fact]
    public async Task TimetableAuditWriteRefusesAClosedSelectedYear()
    {
        using HttpClient http = _factory.CreateClient();
        LoginResponse login = await LoginAsync(http);
        TimetableAndImportExtrasHttpClient client = new(http);
        TimetableAndImportExtrasCallScope scope = new(
            login.SessionToken,
            CycleCodes.Collegial,
            _factory.HistoricalSchoolYear,
            "0.1.0");

        Pencil2ApiException error = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.RecordAuditAsync(
                new TimetableAuditRequest(
                    _factory.HistoricalSchoolYear,
                    CycleCodes.Collegial,
                    PreviousRevision: null,
                    NewRevision: 1,
                    GenerationId: Guid.NewGuid().ToString("N"),
                    ChangedLessonsSummary: "synthetic",
                    DocumentJson: """{"version":4}""",
                    IsNew: true),
                Guid.NewGuid().ToString("N"),
                scope));

        Assert.Equal(HttpStatusCode.Conflict, error.StatusCode);
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, error.ErrorCode);
    }

    [Fact]
    public async Task DailyAbsenceWriteRoutesIgnoreLegacyPageAccessOverrides()
    {
        // Legacy row denying the Directeur on absence-daily is inert history:
        // the fixed matrix (Directeur + AbsencesWrite) governs the write routes.
        await using (Pencil2DbContext db = _factory.CreateDbContext())
        {
            db.PageRoleAccess.Add(new PageRoleAccessRow
            {
                PageKey = "absence-daily",
                Role = Roles.Directeur,
                Allowed = false,
            });
            await db.SaveChangesAsync();
        }

        try
        {
            using HttpClient http = _factory.CreateClient();
            LoginResponse login = await LoginAsync(http);
            DateOnly date = Pencil2ServerTestFactory.GetValidAbsenceDate();

            using HttpRequestMessage save = CreateJsonRequest(
                HttpMethod.Post,
                "/api/v1/absences/daily-save",
                login.SessionToken,
                CycleCodes.Collegial,
                _factory.CurrentSchoolYear,
                new SaveDailyAbsencesRequest(
                    _factory.CurrentSchoolYear,
                    Pencil2ServerTestFactory.CollegialSection,
                    date,
                    [
                        new DailyAbsenceRowDto(
                            Pencil2ServerTestFactory.CollegialStudent1Code,
                            AbsenceTypeText.Unjustified,
                            Hours: 1.0,
                            IsFullDay: false,
                            SlotKey: "8-9"),
                    ],
                    []),
                Guid.NewGuid().ToString("N"));
            using HttpResponseMessage saveResponse = await http.SendAsync(save);
            Assert.Equal(HttpStatusCode.OK, saveResponse.StatusCode);

            DateOnly historicalDate = new(
                int.Parse(_factory.HistoricalSchoolYear[..4], System.Globalization.CultureInfo.InvariantCulture),
                10,
                15);
            using HttpRequestMessage correct = CreateJsonRequest(
                HttpMethod.Post,
                "/api/v1/absences/historical-correct",
                login.SessionToken,
                CycleCodes.Collegial,
                _factory.HistoricalSchoolYear,
                new HistoricalAbsenceCorrectRequest(
                    StudentId: 1,
                    StudentCode: "SYNTHETIC",
                    SchoolYear: _factory.HistoricalSchoolYear,
                    Section: Pencil2ServerTestFactory.CollegialSection,
                    AbsenceDate: historicalDate,
                    ExpectedDayId: null,
                    ExpectedStateHash: "synthetic",
                    ExpectedImpact: [],
                    ProposedDay: null,
                    ConfirmedCorrection: new ConfirmedCorrectionEnvelope("synthetic", "synthetic reason")),
                Guid.NewGuid().ToString("N"));
            using HttpResponseMessage correctResponse = await http.SendAsync(correct);
            // Past the page guard now (wave-10 strengthening of W-1): the
            // synthetic correction token is refused exactly as a malformed
            // confirmed-correction token — 422 CORRECTION_TOKEN_INVALID —
            // proving the legacy page row did not decide the outcome.
            Assert.Equal(HttpStatusCode.UnprocessableEntity, correctResponse.StatusCode);
            ApiErrorResponse correctionError = (await correctResponse.Content
                .ReadFromJsonAsync<ApiErrorResponse>())!;
            Assert.Equal("CORRECTION_TOKEN_INVALID", correctionError.Code);
        }
        finally
        {
            await using Pencil2DbContext cleanup = _factory.CreateDbContext();
            List<PageRoleAccessRow> rows = await cleanup.PageRoleAccess
                .Where(row => row.PageKey == "absence-daily")
                .ToListAsync();
            cleanup.PageRoleAccess.RemoveRange(rows);
            await cleanup.SaveChangesAsync();
        }
    }

    public static TheoryData<string> AcademicReadPaths => new()
    {
        "/api/v1/teachers/list",
        "/api/v1/staff/attendance-screen",
        "/api/v1/grades/sheet-overview/scope",
        "/api/v1/grades/sheet-overview",
        "/api/v1/absences/daily-screen",
        "/api/v1/absences/analytics",
    };

    [Theory]
    [MemberData(nameof(AcademicReadPaths))]
    public async Task AcademicReadPathsRejectAQueryYearOutsideTheSelectedYear(string path)
    {
        using HttpClient http = _factory.CreateClient();
        LoginResponse login = await LoginAsync(http);
        DateOnly date = DateOnly.FromDateTime(DateTime.UtcNow);
        string separator = path.Contains('?', StringComparison.Ordinal) ? "&" : "?";
        string query = path is "/api/v1/grades/sheet-overview"
            ? $"section={Uri.EscapeDataString(Pencil2ServerTestFactory.CollegialSection)}&semester=1"
            : path is "/api/v1/absences/daily-screen"
                ? $"section={Uri.EscapeDataString(Pencil2ServerTestFactory.CollegialSection)}&date={date:yyyy-MM-dd}"
                : path is "/api/v1/staff/attendance-screen"
                    ? $"date={date:yyyy-MM-dd}"
                    : string.Empty;
        string requestedPath =
            path + separator + $"schoolYear={Uri.EscapeDataString(_factory.HistoricalSchoolYear)}"
            + (query.Length == 0 ? string.Empty : "&" + query);
        using HttpRequestMessage request = CreateRequest(
            HttpMethod.Get,
            requestedPath,
            login.SessionToken,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear);
        using HttpResponseMessage response = await http.SendAsync(request);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        ApiErrorResponse? error = await response.Content.ReadFromJsonAsync<ApiErrorResponse>();
        Assert.NotNull(error);
        Assert.Equal("SESSION_SCHOOL_YEAR_MISMATCH", error.Code);
    }

    [Theory]
    [MemberData(nameof(AcademicReadPaths))]
    public async Task AcademicReadPathsKeepExplicitHistoricalSelectedYearReads(string path)
    {
        using HttpClient http = _factory.CreateClient();
        LoginResponse login = await LoginAsync(http);
        (int startYear, int _) = SchoolYearCalendar.ParseYears(_factory.HistoricalSchoolYear);
        DateOnly date = new(startYear, 10, 15);
        string separator = path.Contains('?', StringComparison.Ordinal) ? "&" : "?";
        string query = path is "/api/v1/grades/sheet-overview"
            ? $"section={Uri.EscapeDataString(Pencil2ServerTestFactory.CollegialSection)}&semester=1"
            : path is "/api/v1/absences/daily-screen"
                ? $"section={Uri.EscapeDataString(Pencil2ServerTestFactory.CollegialSection)}&date={date:yyyy-MM-dd}"
                : path is "/api/v1/staff/attendance-screen"
                    ? $"date={date:yyyy-MM-dd}"
                    : string.Empty;
        string requestedPath =
            path + separator + $"schoolYear={Uri.EscapeDataString(_factory.HistoricalSchoolYear)}"
            + (query.Length == 0 ? string.Empty : "&" + query);
        using HttpRequestMessage request = CreateRequest(
            HttpMethod.Get,
            requestedPath,
            login.SessionToken,
            CycleCodes.Collegial,
            _factory.HistoricalSchoolYear);
        using HttpResponseMessage response = await http.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task<int> EnsurePreparingStudentAsync(string schoolYear)
    {
        await EnsureSchoolYearAsync(schoolYear);
        await using Pencil2DbContext db = _factory.CreateUnguardedDbContext();
        if (!await db.Sections.AnyAsync(row =>
                row.SchoolYear == schoolYear
                && row.CycleCode == CycleCodes.Collegial
                && row.SectionCode == "NEON05-1"))
        {
            db.Sections.Add(new Pencil2.Domain.Lookups.Section
            {
                SectionCode = "NEON05-1",
                RawName = "NEON05-1",
                NormalizedName = "neon05-1",
                SchoolYear = schoolYear,
                CycleCode = CycleCodes.Collegial,
                LevelCode = "1AC",
                IsActive = true,
            });
            await db.SaveChangesAsync();
        }

        Student student = new()
        {
            Code = $"NEON05-ST-{Guid.NewGuid():N}"[..20],
            FullName = "NEON-05 preparing student",
            Section = "NEON05-1",
            Level = "1AC",
            SchoolYear = schoolYear,
            CycleCode = CycleCodes.Collegial,
            Status = StudentStatus.Active,
            RegistrationType = "new",
        };
        db.Students.Add(student);
        await db.SaveChangesAsync();
        return student.Id;
    }

    private async Task<long> EnsurePreparingAbsenceAsync(string schoolYear)
    {
        await EnsureSchoolYearAsync(schoolYear);
        await using Pencil2DbContext db = _factory.CreateUnguardedDbContext();
        Absence absence = new()
        {
            StudentCode = $"NEON05-ABS-{Guid.NewGuid():N}"[..20],
            SchoolYear = schoolYear,
            CycleCode = CycleCodes.Collegial,
            Month = $"{schoolYear[..4]}-10",
            AbsenceType = AbsenceType.Unjustified,
            Hours = 1,
        };
        db.Absences.Add(absence);
        await db.SaveChangesAsync();
        return absence.Id;
    }

    private async Task<long> EnsureCorrespondenceLetterAsync(
        string schoolYear,
        string studentCode,
        bool printed)
    {
        await EnsureSchoolYearAsync(schoolYear);
        await using Pencil2DbContext db = _factory.CreateUnguardedDbContext();
        CorrespondenceLetter letter = new()
        {
            StudentCode = studentCode,
            LetterType = "convocation",
            LetterDate = new DateOnly(2025, 10, 1),
            TotalHours = 1,
            SchoolYear = schoolYear,
            CycleCode = CycleCodes.Collegial,
            Printed = printed,
        };
        db.CorrespondenceLetters.Add(letter);
        await db.SaveChangesAsync();
        return letter.Id;
    }

    private async Task EnsureSchoolYearAsync(string schoolYear)
    {
        await using (Pencil2DbContext db = _factory.CreateUnguardedDbContext())
        {
            if (!await db.SchoolYears.AnyAsync(row => row.SchoolYear == schoolYear))
            {
                SchoolYearCalendar calendar = SchoolYearCalendar.CreateDefault(schoolYear);
                db.SchoolYears.Add(new SchoolYearRow
                {
                    SchoolYear = schoolYear,
                    State = SchoolYearState.Preparing,
                    StartDate = calendar.StartDate,
                    EndDate = calendar.EndDate,
                });
                await db.SaveChangesAsync();
            }
        }

        await _factory.Services.GetRequiredService<ISchoolCalendar>().RefreshAsync();
    }

    private static async Task<LoginResponse> LoginAsync(HttpClient http)
    {
        using HttpResponseMessage response = await http.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest(
                Pencil2ServerTestFactory.PrincipalUserName,
                Pencil2ServerTestFactory.TestPassword));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<LoginResponse>())!;
    }

    private static HttpRequestMessage CreateRequest(
        HttpMethod method,
        string path,
        string sessionToken,
        string cycleCode,
        string schoolYear,
        string? operationId = null)
    {
        HttpRequestMessage request = new(method, path);
        request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SessionToken, sessionToken);
        request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.CycleCode, cycleCode);
        request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolYear, schoolYear);
        request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.AppVersion, "0.1.0");
        if (!string.IsNullOrWhiteSpace(operationId))
        {
            request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.OperationId, operationId);
        }

        return request;
    }

    private static HttpRequestMessage CreateJsonRequest<T>(
        HttpMethod method,
        string path,
        string sessionToken,
        string cycleCode,
        string schoolYear,
        T body,
        string operationId)
    {
        HttpRequestMessage request = CreateRequest(
            method,
            path,
            sessionToken,
            cycleCode,
            schoolYear,
            operationId);
        request.Content = JsonContent.Create(body);
        return request;
    }
}
