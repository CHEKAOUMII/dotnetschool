using System.Diagnostics;
using System.Globalization;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Xunit;
using Xunit.Abstractions;

namespace Pencil2.Server.Tests;

public sealed class LocalOfficeSustainedLoadTests(ITestOutputHelper output)
{
    private const string DurationVariable = "PENCIL2_LOCAL_OFFICE_SECONDS";
    private const string Section = Pencil2ServerTestFactory.CollegialSection;
    private const string HotStudent = Pencil2ServerTestFactory.CollegialStudent1Code;

    [LocalOfficeLoadFact]
    public async Task ReadAndSaveAbsenceDaysContinuouslyAtTwoFiveAndTenOffices()
    {
        int seconds = int.Parse(Environment.GetEnvironmentVariable(DurationVariable)!, CultureInfo.InvariantCulture);
        Assert.InRange(seconds, 5, 600);
        Assert.True(PostgreSqlRequiredMode.IsRequired);
        string admin = Environment.GetEnvironmentVariable(Phase2PostgreSqlAcceptanceFixture.ConnectionStringVariable)
            ?? throw new InvalidOperationException("Run through Invoke-LocalOfficeConcurrency.ps1.");
        var settings = new NpgsqlConnectionStringBuilder(admin);
        Assert.Equal("127.0.0.1", settings.Host);
        output.WriteLine($"PostgreSQL connection pooling: {settings.Pooling}");
        Assert.True(string.Equals(admin, Environment.GetEnvironmentVariable("PENCIL2_TEST_POSTGRES_CS"),
            StringComparison.Ordinal), "Both PostgreSQL test variables must select the same local cluster.");

        foreach (int offices in new[] { 2, 5, 10 })
        {
            string database = "pencil2_phase2_" + Guid.NewGuid().ToString("N");
            string connection = await Phase2NpgsqlAdmin.CreateDisposableDatabaseAsync(admin, database);
            try
            {
                // The provisioning helper disables pooling for maintenance. Restore the
                // requested setting only for the disposable workload database.
                var workload = new NpgsqlConnectionStringBuilder(connection) { Pooling = settings.Pooling };
                await RunLevelAsync(workload.ConnectionString, offices, TimeSpan.FromSeconds(seconds));
            }
            finally
            {
                await Phase2NpgsqlAdmin.DropDisposableDatabaseAsync(admin, database);
            }
        }
    }

    private async Task RunLevelAsync(string connection, int offices, TimeSpan duration)
    {
        await Phase2NpgsqlAdmin.RequireDeterministicCollationAsync(connection);
        await using (var schema = Pencil2DbContextFactory.CreatePostgreSql(connection).CreateDbContext())
        {
            await schema.Database.MigrateAsync();
        }

        await using var firstHost = new Phase2PostgreSqlServerFactory(connection);
        await using var secondHost = new Phase2PostgreSqlServerFactory(connection);
        firstHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        secondHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        var school = await SyntheticSchoolSeed.SeedAsync(firstHost);
        string year = school.CurrentSchoolYear;
        DateOnly date = Pencil2ServerTestFactory.GetValidAbsenceDate();
        string[] privateStudents = Enumerable.Range(0, offices).Select(i => $"STU-LOAD-{i:D2}").ToArray();
        var database = firstHost.Services.GetRequiredService<IDbContextFactory<Pencil2DbContext>>();
        await using (var seed = database.CreateDbContext())
        {
            foreach (string code in privateStudents)
            {
                seed.Students.Add(new Student
                {
                    Code = code, FullName = $"Synthetic {code}", Section = Section, Level = "1AC",
                    SchoolName = "Synthetic School", SchoolYear = year, Status = StudentStatus.Active,
                    RegistrationType = "new", CycleCode = CycleCodes.Collegial,
                });
            }

            await seed.SaveChangesAsync();
        }

        var clients = privateStudents.Select((_, i) => (i % 2 == 0 ? firstHost : secondHost).CreateClient()).ToArray();
        try
        {
            foreach (var http in clients)
            {
                Assert.True(http.BaseAddress?.IsLoopback);
                http.Timeout = TimeSpan.FromSeconds(15);
            }

            var sessions = await Task.WhenAll(clients.Select((http, i) => WarmUpAsync(http, i, year, date)));
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var stopwatch = new Stopwatch();
            var workers = sessions.Select((client, i) =>
                RunOfficeAsync(client, i, privateStudents[i], year, date, duration, stopwatch, gate.Task)).ToArray();
            stopwatch.Start();
            gate.SetResult();
            Sample[] samples = (await Task.WhenAll(workers)).SelectMany(office => office).ToArray();
            stopwatch.Stop();
            Report(offices, stopwatch.Elapsed, samples);

            Assert.Empty(samples.Where(sample => sample.Error is not null).Select(sample => sample.Error).Distinct());
            Assert.Contains(samples, sample => sample.Conflict);
            Assert.DoesNotContain(samples, sample => sample.Conflict && sample.Student != HotStudent);
            await VerifyAsync(database, year, date, [HotStudent, .. privateStudents], samples);
        }
        finally
        {
            foreach (var http in clients)
            {
                http.Dispose();
            }
        }
    }

    private static async Task<Pencil2HttpPilotClient> WarmUpAsync(HttpClient http, int office, string year, DateOnly date)
    {
        var client = new Pencil2HttpPilotClient(http);
        var health = await client.GetHealthAsync();
        Assert.Equal("ok", health.Status);
        Assert.Equal("PostgreSql", health.Provider);
        string user = office % 2 == 0
            ? Pencil2ServerTestFactory.GuardianUserName : Pencil2ServerTestFactory.SupervisorUserName;
        await client.LoginAsync(new LoginRequest(user, Pencil2ServerTestFactory.TestPassword));
        client.SetDestination(CycleCodes.Collegial, year);
        await client.GetDailyAbsencesScreenAsync(year, Section, date);
        return client;
    }

    private static async Task<List<Sample>> RunOfficeAsync(
        Pencil2HttpPilotClient client, int office, string privateStudent, string year, DateOnly date,
        TimeSpan duration, Stopwatch clock, Task gate)
    {
        await gate;
        var samples = new List<Sample>();
        for (int operation = 0; clock.Elapsed < duration; operation++)
        {
            string student = operation % 2 == 0 ? privateStudent : HotStudent;
            long started = Stopwatch.GetTimestamp();
            long? writeStarted = null;
            string? predecessor = null;
            DailyAbsenceRowDto? edit = null;
            bool conflict = false;
            string? error = null;
            try
            {
                var screen = await client.GetDailyAbsencesScreenAsync(year, Section, date);
                var previous = screen.AbsenceDays.SingleOrDefault(row => row.StudentCode == student);
                predecessor = previous?.Justification;
                double hours = previous?.Hours == 1 ? 2 : 1;
                edit = new(student, AbsenceTypeText.Unjustified, hours, false,
                    SlotKey: hours == 1 ? "8-9" : "8-9,9-10", Justification: $"load-{office}-{operation}");
                var save = new SaveDailyAbsencesRequest(year, Section, date, [edit], [])
                {
                    ExpectedDayRows = previous is null ? [] : [previous],
                };
                string operationId = Guid.NewGuid().ToString("N");
                writeStarted = Stopwatch.GetTimestamp();
                var result = await client.SaveDailyAbsencesAsync(save, operationId);
                if (result.SavedCount != 1 || result.OperationId != operationId)
                {
                    error = "Unexpected save acknowledgement";
                }
            }
            catch (Pencil2ApiException ex) when (writeStarted.HasValue &&
                ex.StatusCode == HttpStatusCode.Conflict && ex.ErrorCode == "ABSENCE_DAY_CONFLICT")
            {
                conflict = true;
            }
            catch (Pencil2ApiException ex)
            {
                error = $"{(writeStarted.HasValue ? "POST" : "GET")} {(int)ex.StatusCode} {ex.ErrorCode}";
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                error = $"{(writeStarted.HasValue ? "POST" : "GET")} {ex.GetType().Name}";
            }

            long finished = Stopwatch.GetTimestamp();
            samples.Add(new Sample(student, predecessor, edit, conflict, error,
                Stopwatch.GetElapsedTime(started, finished).TotalMilliseconds,
                writeStarted is long timestamp ? Stopwatch.GetElapsedTime(timestamp, finished).TotalMilliseconds : null));
        }

        return samples;
    }

    private void Report(int offices, TimeSpan elapsed, Sample[] samples)
    {
        Sample[] committed = samples.Where(sample => sample.Error is null && !sample.Conflict).ToArray();
        Sample[] conflicts = samples.Where(sample => sample.Conflict).ToArray();
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"LOAD offices={offices} elapsed_s={elapsed.TotalSeconds:F3} cycles={samples.Length} committed={committed.Length} conflicts={conflicts.Length} errors={samples.Count(sample => sample.Error is not null)} cycles_per_s={samples.Length / elapsed.TotalSeconds:F2} commits_per_s={committed.Length / elapsed.TotalSeconds:F2}"));
        WritePercentiles("GET+POST", samples.Select(sample => sample.CycleMs));
        WritePercentiles("POST all", samples.Select(sample => sample.WriteMs).OfType<double>());
        WritePercentiles("POST committed", committed.Select(sample => sample.WriteMs!.Value));
        WritePercentiles("POST expected conflicts", conflicts.Select(sample => sample.WriteMs!.Value));
    }

    private void WritePercentiles(string label, IEnumerable<double> values)
    {
        double[] sorted = values.Order().ToArray();
        if (sorted.Length == 0)
        {
            output.WriteLine($"{label} n=0");
            return;
        }

        double Rank(double percentile) => sorted[(int)Math.Ceiling(percentile * sorted.Length) - 1];
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{label} n={sorted.Length} p50_ms={Rank(0.50):F2} p95_ms={Rank(0.95):F2} p99_ms={Rank(0.99):F2}"));
    }

    private static async Task VerifyAsync(IDbContextFactory<Pencil2DbContext> database,
        string year, DateOnly date, string[] students, Sample[] samples)
    {
        string month = date.Month.ToString(CultureInfo.InvariantCulture);
        await using var verify = database.CreateDbContext();
        var days = await verify.AbsenceDays.AsNoTracking().Where(row => row.SchoolYear == year).ToListAsync();
        var totals = await verify.Absences.AsNoTracking().Where(row => row.SchoolYear == year).ToListAsync();
        Assert.Equal(students.Length, days.Count);
        Assert.Equal(students.Length, totals.Count);
        foreach (string student in students)
        {
            // Every acknowledged mutation must extend the same chain. A silent
            // lost update forks the chain, even if the final row looks plausible.
            var commits = samples.Where(sample => sample.Student == student && !sample.Conflict && sample.Error is null)
                .ToDictionary(sample => sample.Predecessor ?? string.Empty, StringComparer.Ordinal);
            Sample head = commits[string.Empty];
            int traversed = 1;
            while (commits.TryGetValue(head.Edit!.Justification!, out Sample? next))
            {
                Assert.InRange(++traversed, 1, commits.Count);
                head = next;
            }

            Assert.Equal(commits.Count, traversed);
            var day = Assert.Single(days, row => row.StudentCode == student);
            Assert.Equal(date, day.AbsenceDate);
            Assert.Equal(CycleCodes.Collegial, day.CycleCode);
            Assert.Equal(head.Edit!.Justification, day.Reason);
            Assert.Equal(head.Edit.SlotKey, day.Slots);
            Assert.Equal(head.Edit.Hours, day.Hours);
            var total = Assert.Single(totals, row => row.StudentCode == student);
            Assert.Equal(CycleCodes.Collegial, total.CycleCode);
            Assert.Equal(month, total.Month);
            Assert.Equal(day.AbsenceType, total.AbsenceType);
            Assert.Equal(day.Hours, total.Hours);
            Assert.Equal(0, total.Days);
        }
    }

    private sealed record Sample(string Student, string? Predecessor, DailyAbsenceRowDto? Edit,
        bool Conflict, string? Error, double CycleMs, double? WriteMs);

    private sealed class LocalOfficeLoadFactAttribute : FactAttribute
    {
        public LocalOfficeLoadFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(DurationVariable)))
            {
                Skip = "Run explicitly through dotnet/tools/Invoke-LocalOfficeConcurrency.ps1.";
            }
        }
    }
}
