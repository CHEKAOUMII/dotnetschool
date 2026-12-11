using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.Server.Tests;

/// <summary>
/// DB-03 end-to-end over HTTP (see docs/reviews/2026-12-consolidated.md order 5):
/// two staff sessions open the same grade sheet (سجل النقطة), the first save
/// commits, and the second save — still carrying the opened revision — must
/// receive a recoverable Arabic conflict while the first committed mark stays.
/// Synthetic rows only, against the factory's temporary SQLite database.
/// </summary>
public sealed class GradeStoreConcurrencyDb03Tests(Pencil2ServerTestFactory factory)
    : IClassFixture<Pencil2ServerTestFactory>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly DateTime SeedStamp = new(2025, 9, 1, 8, 0, 0, DateTimeKind.Utc);

    private readonly Pencil2ServerTestFactory _factory = factory;

    [Fact]
    public async Task StaleSheetRevisionOverHttpConflictsAndKeepsTheFirstCommittedGrade()
    {
        await SeedSubjectAsync();
        int gradeId = await SeedGradeAsync(
            Pencil2ServerTestFactory.CollegialStudent1Code, grade: 10);
        using HttpClient http = _factory.CreateClient();
        string sessionToken = await LoginAsync(http);

        // Session A: opened the sheet at SeedStamp and saves first.
        HttpResponseMessage firstResponse = await SaveManyAsync(
            http, sessionToken, [SheetRecord(gradeId, grade: 15, expectedUpdatedAt: SeedStamp)]);
        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);

        // Session B: same opened revision, different operation. It must not
        // silently overwrite A's committed mark.
        HttpResponseMessage secondResponse = await SaveManyAsync(
            http, sessionToken, [SheetRecord(gradeId, grade: 17, expectedUpdatedAt: SeedStamp)]);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, secondResponse.StatusCode);

        ApiErrorResponse? error = await secondResponse.Content
            .ReadFromJsonAsync<ApiErrorResponse>(JsonOptions);
        Assert.NotNull(error);
        Assert.Equal("CONCURRENT_CHANGE", error.Code);
        Assert.Contains("جلسة أخرى", error.Message);

        await using Pencil2DbContext db = _factory.CreateDbContext();
        GradeRecord row = await db.Grades.AsNoTracking()
            .SingleAsync(grade => grade.Id == gradeId);
        Assert.Equal(15, row.Grade);
        Assert.NotEqual(SeedStamp, row.UpdatedAt);
    }

    [Fact]
    public async Task ExpectedAbsentInsertOverHttpConflictsAfterAConcurrentInsert()
    {
        await SeedSubjectAsync();
        using HttpClient http = _factory.CreateClient();
        string sessionToken = await LoginAsync(http);

        HttpResponseMessage firstResponse = await SaveManyAsync(
            http,
            sessionToken,
            [SheetRecord(0, grade: 14, expectAbsent: true, studentCode: Pencil2ServerTestFactory.CollegialStudent2Code)]);
        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);

        HttpResponseMessage secondResponse = await SaveManyAsync(
            http,
            sessionToken,
            [SheetRecord(0, grade: 18, expectAbsent: true, studentCode: Pencil2ServerTestFactory.CollegialStudent2Code)]);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, secondResponse.StatusCode);

        ApiErrorResponse? error = await secondResponse.Content
            .ReadFromJsonAsync<ApiErrorResponse>(JsonOptions);
        Assert.NotNull(error);
        Assert.Equal("CONCURRENT_CHANGE", error.Code);
        Assert.Contains("تم إنشاء", error.Message);

        await using Pencil2DbContext db = _factory.CreateDbContext();
        GradeRecord row = await db.Grades.AsNoTracking()
            .SingleAsync(grade => grade.StudentCode == Pencil2ServerTestFactory.CollegialStudent2Code);
        Assert.Equal(14, row.Grade);
    }

    private static async Task<string> LoginAsync(HttpClient http)
    {
        var loginClient = new Pencil2HttpPilotClient(http);
        LoginResponse login = await loginClient.LoginAsync(
            new LoginRequest(Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword));
        return login.SessionToken;
    }

    private async Task<HttpResponseMessage> SaveManyAsync(
        HttpClient http, string sessionToken, IReadOnlyList<GradeRecord> records)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/grades/store/save-many");
        string body = JsonSerializer.Serialize(new GradeStoreSaveManyRequest(records), JsonOptions);
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        request.Headers.Add(Pencil2HttpHeaders.SessionToken, sessionToken);
        request.Headers.Add(Pencil2HttpHeaders.CycleCode, CycleCodes.Collegial);
        request.Headers.Add(Pencil2HttpHeaders.SchoolYear, _factory.CurrentSchoolYear);
        request.Headers.Add(Pencil2HttpHeaders.OperationId, $"db03-{Guid.NewGuid():N}");
        request.Headers.Add(Pencil2HttpHeaders.AppVersion, "0.1.0");
        return await http.SendAsync(request);
    }

    private GradeRecord SheetRecord(
        int id, double grade, DateTime? expectedUpdatedAt = null, bool expectAbsent = false,
        string? studentCode = null) =>
        new()
        {
            Id = id,
            SchoolYear = _factory.CurrentSchoolYear,
            CycleCode = CycleCodes.Collegial,
            StudentCode = studentCode ?? Pencil2ServerTestFactory.CollegialStudent1Code,
            Section = Pencil2ServerTestFactory.CollegialSection,
            Subject = "MATH",
            SubjectCode = "MATH",
            Assessment = "EXAM_1",
            Grade = grade,
            Semester = "1",
            HasCellValue = true,
            ExpectedUpdatedAt = expectedUpdatedAt,
            ExpectAbsent = expectAbsent,
        };

    private async Task SeedSubjectAsync()
    {
        await using Pencil2DbContext db = _factory.CreateUnguardedDbContext();
        if (!await db.EducationSubjects.AnyAsync(subject => subject.SubjectCode == "MATH"))
        {
            db.EducationSubjects.Add(new EducationSubject
            {
                SubjectCode = "MATH",
                LabelAr = "الرياضيات",
                IsActive = true,
            });
            await db.SaveChangesAsync();
        }
    }

    private async Task<int> SeedGradeAsync(string studentCode, double grade)
    {
        await using Pencil2DbContext db = _factory.CreateUnguardedDbContext();
        GradeRecord? existing = await db.Grades
            .FirstOrDefaultAsync(row => row.StudentCode == studentCode && row.SubjectCode == "MATH");
        if (existing is not null)
        {
            return existing.Id;
        }

        var row = new GradeRecord
        {
            SchoolYear = _factory.CurrentSchoolYear,
            CycleCode = CycleCodes.Collegial,
            StudentCode = studentCode,
            Section = Pencil2ServerTestFactory.CollegialSection,
            Subject = "MATH",
            SubjectCode = "MATH",
            Assessment = "EXAM_1",
            Grade = grade,
            Semester = "1",
            UpdatedAt = SeedStamp,
        };
        db.Grades.Add(row);
        await db.SaveChangesAsync();
        return row.Id;
    }
}
