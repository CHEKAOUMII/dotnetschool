using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.ImportCenter;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Importing;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.ImportCenter.Readers;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.ImportCenter;

public sealed class MassarRosterCycleAcceptanceTests
{
    private const string CurrentYear = "2026/2027";
    private const string HistoricalYear = "2025/2026";
    private const string InstitutionName = "الثانوية التجريبية";
    private const long ActorId = 7;

    private static readonly DateTimeOffset Now =
        new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    private static readonly RosterRow[] CollegialRows =
    [
        new("C202600101", "بنعلي", "أحمد", "1AC-1", "1AC"),
        new("C202600102", "الفاسي", "مريم", "2AC-2", "2AC"),
    ];

    private static readonly RosterRow[] QualifiantRows =
    [
        new("Q202600101", "العلوي", "يوسف", "1BAC-1", "1BAC"),
        new("Q202600102", "المريني", "سلمى", "2BAC-2", "2BAC"),
    ];

    [Theory]
    [InlineData(CycleCodes.Collegial, true)]
    [InlineData(CycleCodes.Collegial, false)]
    [InlineData(CycleCodes.Qualifiant, true)]
    [InlineData(CycleCodes.Qualifiant, false)]
    public async Task MixedMassarRosterCommitsOnlySelectedEducationCycleInEitherSheetOrder(
        string targetCycle,
        bool collegialFirst)
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        await SeedEducationCyclesAsync(database);
        string[] sourceOrder = collegialFirst
            ? [CycleCodes.Collegial, CycleCodes.Qualifiant]
            : [CycleCodes.Qualifiant, CycleCodes.Collegial];

        SuccessfulImport import = await ImportSuccessfullyAsync(
            database, targetCycle, CurrentYear, sourceOrder);

        Assert.Empty(import.Review.Rejects);
        Assert.Empty(import.Result.Rejects);
        AssertPersistedOnlyForTarget(import, targetCycle, CurrentYear);
        Assert.Equal(RowsFor(targetCycle).Length, import.Review.ValidRows);
        Assert.Equal(RowsFor(targetCycle).Length, import.Result.CommittedRows);
        Assert.Equal(0, import.Result.SkippedRows);
        Assert.Equal(ImportSaveState.FullySaved, import.Result.SaveState);
    }

    [Theory]
    [InlineData(CycleCodes.Collegial)]
    [InlineData(CycleCodes.Qualifiant)]
    public async Task PureMassarRosterCommitsForSelectedEducationCycle(string targetCycle)
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        await SeedEducationCyclesAsync(database);

        SuccessfulImport import = await ImportSuccessfullyAsync(
            database, targetCycle, CurrentYear, [targetCycle]);

        Assert.Empty(import.Review.Rejects);
        Assert.Empty(import.Result.Rejects);
        AssertPersistedOnlyForTarget(import, targetCycle, CurrentYear);
        Assert.Equal(RowsFor(targetCycle).Length, import.Review.ValidRows);
        Assert.Equal(RowsFor(targetCycle).Length, import.Result.CommittedRows);
        Assert.Equal(0, import.Result.SkippedRows);
        Assert.Equal(ImportSaveState.FullySaved, import.Result.SaveState);
    }

    [Theory]
    [InlineData(CycleCodes.Collegial)]
    [InlineData(CycleCodes.Qualifiant)]
    public async Task PureOppositeMassarRosterOffersDestinationSwitchWithoutWrites(string targetCycle)
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        await SeedEducationCyclesAsync(database);
        string oppositeCycle = OppositeCycle(targetCycle);
        string path = CreateWorkbook(database.DirectoryPath, CurrentYear, [oppositeCycle]);
        ImportPipeline pipeline = CreatePipeline(database, targetCycle, CurrentYear);

        ImportPreview preview = await pipeline.PreviewAsync(
            ImportKind.MassarStudents,
            path,
            Context(targetCycle, CurrentYear));

        Assert.False(preview.CanCommit);
        Assert.Null(preview.Review);
        Assert.Null(preview.Token);
        ImportFailure failure = Assert.IsType<ImportFailure>(preview.Failure);
        Assert.Equal(ImportErrorCodes.CycleMismatch, failure.Code);
        Assert.Equal(ImportSaveState.NoneSaved, failure.SaveState);
        await AssertNoAcademicWritesAsync(database, CurrentYear);
        Assert.Equal(oppositeCycle, failure.Switch?.TargetCycleCode);
    }

    [Fact]
    public async Task TemporarilyReopenedHistoricalMassarRosterCommitsForSelectedEducationCycle()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        await SeedEducationCyclesAsync(database);

        SuccessfulImport import = await ImportSuccessfullyAsync(
            database, CycleCodes.Collegial, HistoricalYear, [CycleCodes.Collegial, CycleCodes.Qualifiant]);

        Assert.Empty(import.Review.Rejects);
        Assert.Empty(import.Result.Rejects);
        AssertPersistedOnlyForTarget(import, CycleCodes.Collegial, HistoricalYear);
        Assert.Equal(CollegialRows.Length, import.Review.ValidRows);
        Assert.Equal(CollegialRows.Length, import.Result.CommittedRows);
        Assert.Equal(0, import.Result.SkippedRows);
        Assert.Equal(ImportSaveState.FullySaved, import.Result.SaveState);
    }

    [Fact]
    public async Task ReusingTheSameWorkbookInTheOtherCycleKeepsBothRostersSeparate()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        await SeedEducationCyclesAsync(database);
        string path = CreateWorkbook(database.DirectoryPath, CurrentYear, [CycleCodes.Collegial, CycleCodes.Qualifiant]);

        SuccessfulImport collegial = await ImportSuccessfullyAsync(database, CycleCodes.Collegial, CurrentYear, path);
        AssertPersistedOnlyForTarget(collegial, CycleCodes.Collegial, CurrentYear);

        SuccessfulImport qualifiant = await ImportSuccessfullyAsync(database, CycleCodes.Qualifiant, CurrentYear, path);
        Assert.Empty(qualifiant.Review.Rejects);
        Assert.Empty(qualifiant.Result.Rejects);
        Assert.Equal(QualifiantRows.Length, qualifiant.Result.CommittedRows);
        Assert.Equal(ImportBatchStatus.Succeeded, qualifiant.Batch.Status);
        Assert.Equal(CollegialRows.Length + QualifiantRows.Length, qualifiant.Students.Count);

        foreach (string cycle in new[] { CycleCodes.Collegial, CycleCodes.Qualifiant })
        {
            Assert.Equal(
                RowsFor(cycle).Select(row => row.Code).Order(),
                qualifiant.Students.Where(student => student.CycleCode == cycle).Select(student => student.Code));
            Assert.Equal(
                RowsFor(cycle).Select(row => row.Section).Order(),
                qualifiant.Sections.Where(section => section.CycleCode == cycle).Select(section => section.SectionCode));
        }
    }

    [Theory]
    [InlineData(true, HistoricalYear)]
    [InlineData(false, HistoricalYear)]
    [InlineData(false, "2025/2028")]
    public async Task InvalidSheetYearsBlockRegardlessOfSheetOrder(bool currentYearFirst, string foreignSheetYear)
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        string[] sourceOrder = currentYearFirst
            ? [CycleCodes.Collegial, CycleCodes.Qualifiant]
            : [CycleCodes.Qualifiant, CycleCodes.Collegial];
        string path = CreateWorkbook(database.DirectoryPath, CurrentYear, sourceOrder, foreignSheetYear);
        ImportPipeline pipeline = CreatePipeline(database, CycleCodes.Collegial, CurrentYear);

        ImportPreview preview = await pipeline.PreviewAsync(
            ImportKind.MassarStudents,
            path,
            Context(CycleCodes.Collegial, CurrentYear));

        ImportFailure failure = Assert.IsType<ImportFailure>(preview.Failure);
        Assert.Equal(ImportErrorCodes.SchoolYearMismatch, failure.Code);
        Assert.Null(failure.Switch);
        Assert.Null(preview.Token);
        await AssertNoAcademicWritesAsync(database, CurrentYear);
    }

    [Fact]
    public async Task BlankSheetYearUsesTheMatchingExplicitYearInTheWorkbook()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        await SeedEducationCyclesAsync(database);
        string path = CreateWorkbook(
            database.DirectoryPath, CurrentYear, [CycleCodes.Qualifiant, CycleCodes.Collegial], string.Empty);

        SuccessfulImport import = await ImportSuccessfullyAsync(database, CycleCodes.Qualifiant, CurrentYear, path);

        Assert.Empty(import.Review.Rejects);
        AssertPersistedOnlyForTarget(import, CycleCodes.Qualifiant, CurrentYear);
    }

    [Fact]
    public async Task WorksheetTitleDoesNotBecomeASectionForRowsWithARecognizedLevel()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        await SeedEducationCyclesAsync(database);
        string path = CreateWorkbook(database.DirectoryPath, CurrentYear, [CycleCodes.Collegial]);
        using (var workbook = new XLWorkbook(path))
        {
            IXLWorksheet sheet = workbook.Worksheet(1);
            sheet.Name = "Roster export";
            sheet.Range(5, 5, 4 + CollegialRows.Length, 5).Clear(XLClearOptions.Contents);
            workbook.Save();
        }

        SuccessfulImport import = await ImportSuccessfullyAsync(database, CycleCodes.Collegial, CurrentYear, path);

        Assert.Equal(CollegialRows.Length, import.Result.CommittedRows);
        Assert.All(import.Students, student => Assert.Null(student.Section));
        Assert.Empty(import.Sections);
    }

    private static Task<SuccessfulImport> ImportSuccessfullyAsync(
        ImportBatchTestDatabase database,
        string targetCycle,
        string schoolYear,
        string[] sourceCycles) =>
        ImportSuccessfullyAsync(database, targetCycle, schoolYear,
            CreateWorkbook(database.DirectoryPath, schoolYear, sourceCycles));

    private static async Task<SuccessfulImport> ImportSuccessfullyAsync(
        ImportBatchTestDatabase database,
        string targetCycle,
        string schoolYear,
        string path)
    {
        ImportPipeline pipeline = CreatePipeline(database, targetCycle, schoolYear);
        ImportPreview preview = await pipeline.PreviewAsync(
            ImportKind.MassarStudents,
            path,
            Context(targetCycle, schoolYear));
        Assert.True(
            preview.CanCommit,
            preview.Failure is null
                ? "Preview unexpectedly cannot commit."
                : $"{preview.Failure.Code}: {string.Join("; ", preview.Failure.Details)}");

        ImportReviewReport review = Assert.IsType<ImportReviewReport>(preview.Review);
        ImportStageToken token = Assert.IsType<ImportStageToken>(preview.Token);
        var (result, failure) = await pipeline.CommitAsync(token);
        Assert.Null(failure);
        ImportCommitResult committed = Assert.IsType<ImportCommitResult>(result);
        long batchId = Assert.IsType<long>(committed.ImportBatchId);

        await using Pencil2DbContext verify = database.Open();
        ImportBatch batch = await verify.ImportBatches
            .AsNoTracking()
            .SingleAsync(candidate => candidate.Id == batchId);
        List<Student> students = await verify.Students
            .AsNoTracking()
            .Where(student => student.SchoolYear == schoolYear)
            .OrderBy(student => student.Code)
            .ToListAsync();
        List<Section> sections = await verify.Sections
            .AsNoTracking()
            .Where(section => section.SchoolYear == schoolYear)
            .OrderBy(section => section.SectionCode)
            .ToListAsync();

        return new SuccessfulImport(review, committed, batch, students, sections);
    }

    private static ImportPipeline CreatePipeline(
        ImportBatchTestDatabase database,
        string targetCycle,
        string schoolYear)
    {
        var actor = new FixedActorProvider(targetCycle);
        var clock = new FixedClock(Now);
        ISchoolYearCalendarSnapshot calendar = CreateCalendar(clock);
        var guard = new AcademicWriteGuard(actor, calendar, clock);
        var students = new EfStudentRepository(database.Factory, ambient: database.Scope);
        var validator = new StudentsValidator(students);
        var committer = new StudentsCommitter(students);

        string currentYear = SchoolYearCalendar.FromTimeProvider(clock);
        Assert.Equal(CurrentYear, currentYear);
        if (schoolYear == HistoricalYear)
        {
            Assert.Equal(SchoolYearState.Reopened, calendar.GetState(HistoricalYear, clock.GetLocalNow()));
        }

        return new ImportPipeline(
            [new XlsxReader()],
            [validator],
            [committer],
            actor,
            auditSink: database.AuditSink,
            unitOfWork: database.Unit,
            guard: guard,
            batchStore: database.BatchStore,
            clock: clock);
    }

    private static SchoolYearCalendarSnapshot CreateCalendar(TimeProvider clock)
    {
        SchoolYearCalendar current = SchoolYearCalendar.CreateDefault(CurrentYear);
        var historical = new SchoolYearCalendar(
            SchoolYear: HistoricalYear,
            StartDate: new DateOnly(2025, 8, 1),
            EndDate: new DateOnly(2026, 7, 31),
            ClosedAt: new DateTime(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc),
            ReopenedByUserId: ActorId,
            ReopenedAt: Now.UtcDateTime.AddDays(-1),
            ReopenUntil: Now.UtcDateTime.AddDays(7),
            ReopenReason: "acceptance test",
            PersistedState: SchoolYearState.Reopened);

        return new SchoolYearCalendarSnapshot([historical, current], clock);
    }

    private static ImportContext Context(string cycle, string schoolYear) =>
        new(
            schoolYear,
            "TEST-SCHOOL",
            cycle,
            ActorId,
            InstitutionName: InstitutionName);

    private static string CreateWorkbook(
        string directory,
        string schoolYear,
        IReadOnlyList<string> sourceCycles,
        string? qualifiantYear = null)
    {
        string path = Path.Combine(directory, $"massar-roster-{Guid.NewGuid():N}.xlsx");
        using var workbook = new XLWorkbook();
        foreach (string cycle in sourceCycles)
        {
            IXLWorksheet sheet = workbook.AddWorksheet(cycle);
            sheet.Cell("A1").Value = "المؤسسة";
            sheet.Cell("B1").Value = InstitutionName;
            sheet.Cell("A2").Value = "السنة الدراسية";
            sheet.Cell("B2").Value = cycle == CycleCodes.Qualifiant ? qualifiantYear ?? schoolYear : schoolYear;
            sheet.Cell(4, 1).Value = "رمز مسار";
            sheet.Cell(4, 2).Value = "النسب";
            sheet.Cell(4, 3).Value = "الاسم";
            sheet.Cell(4, 4).Value = "الجنس";
            sheet.Cell(4, 5).Value = "القسم";
            sheet.Cell(4, 6).Value = "المستوى الدراسي";

            int rowNumber = 5;
            foreach (RosterRow row in RowsFor(cycle))
            {
                sheet.Cell(rowNumber, 1).Value = row.Code;
                sheet.Cell(rowNumber, 2).Value = row.FamilyName;
                sheet.Cell(rowNumber, 3).Value = row.FirstName;
                sheet.Cell(rowNumber, 4).Value = "ذكر";
                sheet.Cell(rowNumber, 5).Value = row.Section;
                sheet.Cell(rowNumber, 6).Value = row.Level;
                rowNumber++;
            }
        }

        workbook.SaveAs(path);
        return path;
    }

    private static async Task SeedEducationCyclesAsync(ImportBatchTestDatabase database)
    {
        await using Pencil2DbContext db = database.Open();
        foreach (string cycle in new[] { CycleCodes.Collegial, CycleCodes.Qualifiant })
        {
            if (!await db.Cycles.AnyAsync(existing => existing.Code == cycle))
            {
                db.Cycles.Add(new Cycle { Code = cycle, LabelAr = cycle });
            }
        }

        await db.SaveChangesAsync();
    }

    private static void AssertPersistedOnlyForTarget(
        SuccessfulImport import,
        string targetCycle,
        string schoolYear)
    {
        RosterRow[] targetRows = RowsFor(targetCycle);
        string[] expectedStudentCodes = targetRows
            .Select(row => row.Code)
            .Order(StringComparer.Ordinal)
            .ToArray();
        string[] expectedSections = targetRows
            .Select(row => row.Section)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.All(import.Students, student =>
        {
            Assert.Equal(targetCycle, student.CycleCode);
            Assert.Equal(schoolYear, student.SchoolYear);
        });
        Assert.Equal(expectedStudentCodes, import.Students.Select(student => student.Code).ToArray());
        Assert.All(import.Sections, section =>
        {
            Assert.Equal(targetCycle, section.CycleCode);
            Assert.Equal(schoolYear, section.SchoolYear);
        });
        Assert.Equal(expectedSections, import.Sections.Select(section => section.SectionCode).ToArray());
        Assert.Equal(ImportBatchStatus.Succeeded, import.Batch.Status);
        Assert.Equal(nameof(ImportKind.MassarStudents), import.Batch.Kind);
        Assert.Equal(targetCycle, import.Batch.CycleCode);
        Assert.Equal(schoolYear, import.Batch.SchoolYear);
        Assert.Equal(expectedStudentCodes.Length, import.Batch.CommittedCount);
        Assert.Equal(0, import.Batch.SkippedCount);
        Assert.Equal(0, import.Batch.RejectedCount);
        Assert.Null(import.Batch.ErrorCode);
        Assert.NotNull(import.Batch.FinishedAtUtc);
        Assert.Equal("not_captured", import.Batch.RawCoverage);
    }

    private static async Task AssertNoAcademicWritesAsync(
        ImportBatchTestDatabase database,
        string schoolYear)
    {
        await using Pencil2DbContext verify = database.Open();
        Assert.Equal(0, await verify.Students.CountAsync(student => student.SchoolYear == schoolYear));
        Assert.Equal(0, await verify.Sections.CountAsync(section => section.SchoolYear == schoolYear));
    }

    private static RosterRow[] RowsFor(string cycle) =>
        cycle switch
        {
            CycleCodes.Collegial => CollegialRows,
            CycleCodes.Qualifiant => QualifiantRows,
            _ => throw new ArgumentOutOfRangeException(nameof(cycle), cycle, null),
        };

    private static string OppositeCycle(string cycle) =>
        cycle == CycleCodes.Collegial ? CycleCodes.Qualifiant : CycleCodes.Collegial;

    private sealed record SuccessfulImport(
        ImportReviewReport Review,
        ImportCommitResult Result,
        ImportBatch Batch,
        IReadOnlyList<Student> Students,
        IReadOnlyList<Section> Sections);

    private sealed record RosterRow(
        string Code,
        string FamilyName,
        string FirstName,
        string Section,
        string Level);

    private sealed class FixedActorProvider(string cycle) : IActorProvider
    {
        public ActorContext Current { get; } = new(
            ActorId,
            cycle,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Directeur });
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
