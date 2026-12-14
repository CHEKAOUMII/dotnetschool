using System.Diagnostics;
using System.Globalization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Server.Security;
using Xunit;
using Xunit.Abstractions;

namespace Pencil2.Server.Tests;

public sealed class OfficeRealtimePostgreSqlTests(Phase2PostgreSqlAcceptanceFixture fixture, ITestOutputHelper output)
    : IClassFixture<Phase2PostgreSqlAcceptanceFixture>
{
    private const string Section = Pencil2ServerTestFactory.CollegialSection;
    private const string Cycle = CycleCodes.Collegial;
    private const string Student = Pencil2ServerTestFactory.CollegialStudent1Code;

    private static async Task AssertNoUpdateAsync(Task<bool> next, TimeSpan window, CancellationToken ct)
    {
        await Assert.ThrowsAsync<TimeoutException>(() => next.WaitAsync(window, ct));
        Assert.False(next.IsCompleted);
    }

    [PostgreSql19Fact]
    public async Task TwoSessionsReadCommittedAbsenceGradeAndMovementChangesAcrossHosts()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        await using var officeHost = fixture.CreateSecondHost();
        await using var watchHost = officeHost.WithWebHostBuilder(builder =>
            builder.UseSetting("OfficeRealtime:Enabled", "true"));
        using HttpClient writerHttp = session.CreateHttpClient(null);
        using HttpClient readerHttp = watchHost.CreateClient();
        string year = session.CurrentSchoolYear;
        var writer = await LoginAsync(writerHttp, year, Pencil2ServerTestFactory.PrincipalUserName);
        var reader = await LoginAsync(readerHttp, year, Pencil2ServerTestFactory.SupervisorUserName);
        Assert.NotEqual(writer.SessionToken, reader.SessionToken);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        CancellationToken ct = timeout.Token;
        DateOnly date = Pencil2ServerTestFactory.GetValidAbsenceDate();

        await using (var connection = Connect(watchHost.Server, reader, Cycle, year))
        {
            await connection.StartAsync(ct);
            await using var watch = Watch(connection, new(OfficeScreen.DailyAbsences, Section, date), ct);
            Assert.True(await watch.MoveNextAsync());
            string operation = Guid.NewGuid().ToString("N");
            var day = new DailyAbsenceRowDto(Student, AbsenceTypeText.Unjustified, 1, false, SlotKey: "8-9");
            var request = new SaveDailyAbsencesRequest(year, Section, date, [day], []) { ExpectedDayRows = [] };

            await reader.GetDailyAbsencesScreenAsync(year, Section, date, ct);
            var saved = await writer.SaveDailyAbsencesAsync(request, operation, ct);
            Stopwatch elapsed = Stopwatch.StartNew();
            Assert.True(await watch.MoveNextAsync());
            var snapshot = await reader.GetDailyAbsencesScreenAsync(year, Section, date, ct);
            Assert.Contains(snapshot.AbsenceDays, row => row.StudentCode == Student && row.Hours == 1);
            Measure("absence", elapsed);

            Task<bool> next = watch.MoveNextAsync().AsTask();
            var replay = await writer.SaveDailyAbsencesAsync(request, operation, ct);
            Assert.Equal(saved, replay);
            await using (var db = session.CreateDbContext())
            {
                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"UPDATE absence_days SET reason = 'rollback' WHERE student_code = {Student} AND school_year = {year}", ct);
                await AssertNoUpdateAsync(next, TimeSpan.FromMilliseconds(925), ct);
                await transaction.RollbackAsync(ct);
            }
            await AssertNoUpdateAsync(next, TimeSpan.FromMilliseconds(925), ct);
            await writer.SaveDailyAbsencesAsync(request with
            {
                DayRows = [],
                DeleteStudentCodes = [Student],
                ExpectedDayRows = snapshot.AbsenceDays,
            }, Guid.NewGuid().ToString("N"), ct);
            Assert.True(await next);
            Assert.Empty((await reader.GetDailyAbsencesScreenAsync(year, Section, date, ct)).AbsenceDays);
        }

        // Commit with no connected reader, then attach to an independently started host.
        await writer.SaveDailyAbsencesAsync(new(year, Section, date,
            [new(Student, AbsenceTypeText.Unjustified, 1, false, SlotKey: "8-9")], []) { ExpectedDayRows = [] },
            Guid.NewGuid().ToString("N"), ct);
        await using (var restartHost = fixture.CreateSecondHost())
        await using (var restarted = restartHost.WithWebHostBuilder(builder =>
            builder.UseSetting("OfficeRealtime:Enabled", "true")))
        await using (var connection = Connect(restarted.Server, reader, Cycle, year))
        {
            await connection.StartAsync(ct);
            await using var watch = Watch(connection, new(OfficeScreen.DailyAbsences, Section, date), ct);
            Assert.True(await watch.MoveNextAsync());
            Assert.Contains((await reader.GetDailyAbsencesScreenAsync(year, Section, date, ct)).AbsenceDays,
                row => row.StudentCode == Student);
        }

        await using (var seed = session.CreateDbContext())
        {
            seed.EducationSubjects.Add(new EducationSubject { SubjectCode = "math", LabelAr = "Mathematics", IsActive = true });
            await seed.SaveChangesAsync(ct);
        }

        var grades = new GradeStoreHttpClient(writerHttp);
        await using (var connection = Connect(watchHost.Server, reader, Cycle, year))
        {
            await connection.StartAsync(ct);
            await using var watch = Watch(connection, new(OfficeScreen.Grades, Section, Subject: "math", Semester: "1"), ct);
            Assert.True(await watch.MoveNextAsync());
            var readScope = new GradeStoreCallScope(reader.SessionToken, Cycle, year, reader.AppVersion);
            var gradeReader = new GradeStoreHttpClient(readerHttp);
            var filter = new GradeFilter
            {
                SchoolYear = year, CycleCode = Cycle, ClassName = Section, Subject = "math", Semester = "1",
            };
            await gradeReader.ListAsync(filter, readScope, ct);
            await grades.SaveAsync(new GradeRecord
            {
                SchoolYear = year, CycleCode = Cycle, StudentCode = Student, Section = Section,
                Subject = "math", SubjectCode = "math", Semester = "1", Assessment = "c1", Grade = 14,
            }, Guid.NewGuid().ToString("N"), new(writer.SessionToken, Cycle, year, writer.AppVersion), ct);
            Stopwatch elapsed = Stopwatch.StartNew();
            Assert.True(await watch.MoveNextAsync());
            var page = await gradeReader.ListAsync(filter, readScope, ct);
            Assert.Contains(page.Rows, row => row.StudentCode == Student && row.Grade == 14);
            Measure("grades", elapsed);
        }

        string dateText = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        await using (var connection = Connect(watchHost.Server, reader, Cycle, year))
        {
            await connection.StartAsync(ct);
            await using var watch = Watch(connection, new(OfficeScreen.StudentMovements), ct);
            Assert.True(await watch.MoveNextAsync());
            var movementReader = new StudentManagementClient(readerHttp);
            var readScope = new StudentManagementCallScope(reader.SessionToken, Cycle, year, reader.AppVersion);
            await movementReader.GetMovementsAsync(year, readScope, ct);
            var saved = await new StudentManagementClient(writerHttp).RecordMovementAsync(
                new(year, Student, MovementTypeCodes.Dropout, Section, null, dateText, "Synthetic"),
                Guid.NewGuid().ToString("N"), new(writer.SessionToken, Cycle, year, writer.AppVersion), ct);
            Stopwatch elapsed = Stopwatch.StartNew();
            Assert.True(saved.Success);
            Assert.True(await watch.MoveNextAsync());
            var movements = await movementReader.GetMovementsAsync(year, readScope, ct);
            Assert.Contains(movements.Rows, row => row.StudentCode == Student && row.MovementType == MovementTypeCodes.Dropout);
            Measure("movements", elapsed);
        }
    }

    [PostgreSql19Fact]
    public async Task DifferentCycleStaysQuietAndLiveRoleChangeAndLogoutCloseStreams()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        await using var officeHost = fixture.CreateSecondHost();
        await using var watchHost = officeHost.WithWebHostBuilder(builder =>
            builder.UseSetting("OfficeRealtime:Enabled", "true"));
        using HttpClient http = watchHost.CreateClient();
        string year = session.CurrentSchoolYear;
        var reader = await LoginAsync(http, year, Pencil2ServerTestFactory.SupervisorUserName);
        var writer = await LoginAsync(http, year, Pencil2ServerTestFactory.PrincipalUserName);
        DateOnly date = Pencil2ServerTestFactory.GetValidAbsenceDate();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        var ct = timeout.Token;

        var sessions = watchHost.Services.GetRequiredService<IOpaqueSessionStore>();
        var original = await sessions.ValidateWithoutTouchAsync(reader.SessionToken!, ct);
        Assert.NotNull(original);
        await using var connection = Connect(watchHost.Server, reader, CycleCodes.Qualifiant, year);
        await connection.StartAsync(ct);
        await using var stream = Watch(connection, new(OfficeScreen.DailyAbsences, Section, date), ct);
        Assert.True(await stream.MoveNextAsync());
        var next = stream.MoveNextAsync().AsTask();
        await writer.SaveDailyAbsencesAsync(new(year, Section, date,
            [new(Student, AbsenceTypeText.Unjustified, 1, false, SlotKey: "8-9")], []) { ExpectedDayRows = [] },
            Guid.NewGuid().ToString("N"), ct);
        await AssertNoUpdateAsync(next, TimeSpan.FromMilliseconds(950), ct);
        using (var passiveHttp = watchHost.CreateClient())
        {
            passiveHttp.DefaultRequestHeaders.Add(OfficeWatch.PassiveReadHeader, "1");
            var passive = new Pencil2HttpPilotClient(passiveHttp) { SessionToken = reader.SessionToken };
            passive.SetDestination(Cycle, year);
            await passive.GetDailyAbsencesScreenAsync(year, Section, date, ct);
        }
        var stillIdle = await sessions.ValidateWithoutTouchAsync(reader.SessionToken!, ct);
        Assert.Equal(original.SlidingExpiresAtUtc, stillIdle?.SlidingExpiresAtUtc);
        await using (var db = session.CreateDbContext())
        {
            string name = Pencil2ServerTestFactory.SupervisorUserName;
            int changed = await db.Users.Where(u => u.Name == name).ExecuteUpdateAsync(
                setters => setters.SetProperty(u => u.Role, Roles.Specialiste), ct);
            Assert.Equal(1, changed);
        }
        await AssertClosedAsync(next, ct);

        reader = await LoginAsync(http, year, Pencil2ServerTestFactory.SupervisorUserName);
        await using var permitted = Connect(watchHost.Server, reader, Cycle, year);
        await permitted.StartAsync(ct);
        await using var movements = Watch(permitted, new(OfficeScreen.StudentMovements), ct);
        Assert.True(await movements.MoveNextAsync());

        await using var forbidden = Connect(watchHost.Server, reader, Cycle, year);
        await forbidden.StartAsync(ct);
        await using var grades = Watch(forbidden, new(OfficeScreen.Grades, Section, Subject: "math", Semester: "1"), ct);
        await AssertClosedAsync(grades.MoveNextAsync().AsTask(), ct);

        var afterLogout = movements.MoveNextAsync().AsTask();
        await reader.LogoutAsync(ct);
        await AssertClosedAsync(afterLogout, ct);
    }

    private void Measure(string screen, Stopwatch elapsed)
    {
        output.WriteLine("{0} save acknowledgment through authorized read: {1:F0} ms", screen, elapsed.Elapsed.TotalMilliseconds);
        // The two-second pilot target is tracked separately from the functional timeout.
        Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(8), $"{screen}: {elapsed.Elapsed}");
    }

    private static async Task AssertClosedAsync(Task<bool> next, CancellationToken ct)
    {
        try { Assert.False(await next.WaitAsync(ct)); }
        catch (Exception ex) when (ex is HubException or System.IO.IOException) { }
    }

    private static async Task<Pencil2HttpPilotClient> LoginAsync(HttpClient http, string year, string name)
    {
        var pilot = new Pencil2HttpPilotClient(http);
        await pilot.LoginAsync(new LoginRequest(name, Pencil2ServerTestFactory.TestPassword));
        pilot.SetDestination(Cycle, year);
        return pilot;
    }

    private static IAsyncEnumerator<bool> Watch(HubConnection connection, OfficeWatch target, CancellationToken ct) =>
        connection.StreamAsync<bool>("Watch", target, ct).GetAsyncEnumerator(ct);

    internal static HubConnection Connect(TestServer server, Pencil2HttpPilotClient user, string cycle, string year) =>
        new HubConnectionBuilder()
            .WithUrl(new Uri(server.BaseAddress, OfficeWatch.HubPath), HttpTransportType.WebSockets, options =>
            {
                options.SkipNegotiation = true;
                options.WebSocketFactory = async (context, ct) =>
                {
                    var socket = server.CreateWebSocketClient();
                    socket.ConfigureRequest = request =>
                    {
                        request.Headers[Pencil2HttpHeaders.SessionToken] = user.SessionToken!;
                        if (user.SchoolCode is { } school)
                        {
                            request.Headers[Pencil2HttpHeaders.SchoolCode] = school;
                        }
                        request.Headers[Pencil2HttpHeaders.AppVersion] = user.AppVersion;
                        request.Headers[Pencil2HttpHeaders.CycleCode] = cycle;
                        request.Headers[Pencil2HttpHeaders.SchoolYear] = year;
                    };
                    return await socket.ConnectAsync(context.Uri, ct);
                };
            })
            .Build();
}
