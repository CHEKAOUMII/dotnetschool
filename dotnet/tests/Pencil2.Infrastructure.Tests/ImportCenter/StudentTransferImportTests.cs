using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.Students;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.ImportCenter.Readers;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.ImportCenter;

public sealed class StudentTransferImportTests
{
    private const string Year = "2026/2027";
    private const string CycleCode = "collegial";
    private static readonly string[] ArrivalsHeaders =
        ["رقم التلميذ", "النسب", "الإسم", "تاريخ التحويل", "نوع التحويل", "مؤسسة الإستقبال", "المؤسسة الأصلية", "م. الإقليمية الأصلية", "الأكاديمية الأصلية"];
    private static readonly string[] DeparturesHeaders =
        ["رقم التلميذ", "النسب", "الإسم", "تاريخ التحويل", "نوع التحويل", "المؤسسة الأصلية", "مؤسسة الإستقبال", "م. الإقليمية الاستقبال", "أكاديمية الإستقبال"];

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ImportsOnceAndLinksUnmatchedStudentAfterRosterIsAvailable(bool arrival)
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        await using (var setup = database.Open())
        {
            setup.Cycles.Add(new Cycle { Code = CycleCode, LabelAr = "الثانوي الإعدادي" });
            setup.Students.Add(StudentWithStatus("T000000001", arrival ? StudentStatus.Inactive : StudentStatus.Active));
            await setup.SaveChangesAsync();
        }

        ImportKind kind = arrival ? ImportKind.StudentArrivals : ImportKind.StudentDepartures;
        var actor = new TestActor();
        var clock = new TestClock();
        var guard = new AcademicWriteGuard(actor, () => PermissiveSchoolYearCalendarSnapshot.Instance, clock);
        var reader = new MassarStudentTransferReader(kind);
        var store = new EfStudentTransferStore(database.Scope, database.Unit);
        var importer = new StudentTransferImport(kind, store,
            new EfStudentRepository(database.Factory, ambient: database.Scope), guard);
        var pipeline = new ImportPipeline([reader], [importer], [importer], actor, null, database.AuditSink,
            database.Unit, guard: guard, batchStore: database.BatchStore, clock: clock);
        string path = CreateWorkbook(database.DirectoryPath, arrival);
        ImportReadResult source = await reader.ReadWithMetadataAsync(path);
        Assert.Equal(Year, source.Metadata["schoolYear"]);
        Assert.Equal(2, source.Rows.Count);
        Assert.Equal(arrival ? "المؤسسة الأخرى" : "الثانوية التأهيلية للاختبار", source.Rows[0].Values["origin"]);
        await Assert.ThrowsAsync<ImportTemplateException>(() => new MassarStudentTransferReader(
            arrival ? ImportKind.StudentDepartures : ImportKind.StudentArrivals).ReadWithMetadataAsync(path));

        var target = new ImportContext(Year, "", CycleCode, actor.Current.UserId, InstitutionName: "ثانوية للاختبار التأهيلية");
        ImportPreview foreign = await pipeline.PreviewAsync(kind, path, target with { InstitutionName = "ثانوية أخرى التأهيلية" });
        Assert.True(foreign.Review is not null, foreign.Failure is { } preflightFailure
            ? $"{preflightFailure.Code}: {string.Join("; ", preflightFailure.Details)}"
            : "The transfer preview returned no review.");
        Assert.Contains(foreign.Review!.Warnings, warning => warning.Code == ImportErrorCodes.InstitutionCodeMismatch);
        var (foreignResult, foreignFailure) = await pipeline.CommitAsync(foreign.Token!);
        Assert.Null(foreignResult);
        Assert.Equal(ImportErrorCodes.InstitutionCodeMismatch, foreignFailure?.Code);
        ImportPreview preview = await pipeline.PreviewAsync(kind, path, target);
        Assert.True(preview.CanCommit, preview.Failure?.Code);
        Assert.DoesNotContain(preview.Review!.Warnings, warning => warning.Code == ImportErrorCodes.InstitutionCodeMismatch);
        var (result, failure) = await pipeline.CommitAsync(preview.Token!);
        Assert.Null(failure);
        Assert.Equal(2, result?.CommittedRows);
        ImportPreview repeat = await pipeline.PreviewAsync(kind, path, target);
        var (noOp, repeatFailure) = await pipeline.CommitAsync(repeat.Token!);
        Assert.Null(repeatFailure);
        Assert.True(noOp?.IsNoOp);

        await using (var setup = database.Open())
        {
            Assert.Single(await setup.StudentMovements.ToListAsync());
            Assert.Equal(arrival ? StudentStatus.Active : StudentStatus.Inactive, (await setup.Students.SingleAsync()).Status);
            setup.Students.Add(StudentWithStatus("T000000002", StudentStatus.Active));
            await setup.SaveChangesAsync();
        }

        MovementType direction = StudentTransferImportKinds.Direction(kind);
        Assert.Equal(1, await store.LinkPendingAsync(Year, CycleCode, direction, CancellationToken.None));
        var rows = await store.ListAsync(Year, CycleCode, direction, CancellationToken.None);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, row => Assert.NotNull(row.Transfer.MovementId));
        Assert.True(await store.SaveDocumentsAsync(rows[0].Transfer.Id, Year, CycleCode,
            new StudentTransferDocuments("CERT-1", new DateOnly(2026, 9, 10), "", null), CancellationToken.None));
        Assert.Equal("CERT-1", (await store.ListAsync(Year, CycleCode, direction, CancellationToken.None))[0].Transfer.CertificateNumber);
    }

    [Fact]
    public async Task MultiSheetWorkbookWithSameCycleLevelsReadsEverySheetWithProvenance()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        string path = Path.Combine(database.DirectoryPath, "multi-level.xlsx");
        using (var workbook = new XLWorkbook())
        {
            WriteTransferSheet(workbook.AddWorksheet("ListEleveRecus"), true,
                "الأولى إعدادي مسار دولي", "T000000001");
            WriteTransferSheet(workbook.AddWorksheet("الوافدون مستوى ثان"), true,
                "الثانية ثانوي إعدادي", "T000000002");
            workbook.SaveAs(path);
        }

        ImportReadResult source = await new MassarStudentTransferReader(ImportKind.StudentArrivals)
            .ReadWithMetadataAsync(path);

        Assert.Equal(Year, source.Metadata["schoolYear"]);
        Assert.False(source.Metadata.ContainsKey("level"));
        Assert.Equal(2, source.Rows.Count);
        // Sequential row numbers in read order, actual sheet/row in provenance.
        Assert.Equal(1, source.Rows[0].RowNumber);
        Assert.Equal("ListEleveRecus", source.Rows[0].Values["__sheet"]);
        Assert.Equal("11", source.Rows[0].Values["__source_row"]);
        Assert.Equal("الأولى إعدادي مسار دولي", source.Rows[0].Values["level"]);
        Assert.Equal(2, source.Rows[1].RowNumber);
        Assert.Equal("الوافدون مستوى ثان", source.Rows[1].Values["__sheet"]);
        Assert.Equal("11", source.Rows[1].Values["__source_row"]);
        Assert.Equal("الثانية ثانوي إعدادي", source.Rows[1].Values["level"]);
    }

    [Fact]
    public async Task MixedCycleWorkbookIsRejected()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        string path = Path.Combine(database.DirectoryPath, "mixed.xlsx");
        using (var workbook = new XLWorkbook())
        {
            WriteTransferSheet(workbook.AddWorksheet("ListEleveRecus"), true,
                "الأولى إعدادي مسار دولي", "T000000001");
            WriteTransferSheet(workbook.AddWorksheet("الوافدون تأهيلي"), true,
                "الأولى باكالوريا", "T000000002");
            workbook.SaveAs(path);
        }

        await Assert.ThrowsAsync<ImportTemplateException>(
            () => new MassarStudentTransferReader(ImportKind.StudentArrivals).ReadWithMetadataAsync(path));
    }

    [Fact]
    public async Task BlankLevelDoesNotConsumeTheNextHeader()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        string path = Path.Combine(database.DirectoryPath, "blank-level.xlsx");
        using (var workbook = new XLWorkbook())
        {
            WriteTransferSheet(workbook.AddWorksheet("ListEleveRecus"), true, null, "T000000001");
            workbook.SaveAs(path);
        }

        ImportReadResult source = await new MassarStudentTransferReader(ImportKind.StudentArrivals)
            .ReadWithMetadataAsync(path);

        Assert.Equal(Year, source.Metadata["schoolYear"]);
        Assert.Single(source.Rows);
        Assert.True(string.IsNullOrWhiteSpace(source.Rows[0].Values["level"]));
    }

    [Fact]
    public async Task UnrecognizedLevelIsLegacyEvidenceOnly()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        string path = Path.Combine(database.DirectoryPath, "unknown-level.xlsx");
        using (var workbook = new XLWorkbook())
        {
            WriteTransferSheet(workbook.AddWorksheet("ListEleveRecus"), true,
                "مستوى خاص بالمؤسسة", "T000000001");
            workbook.SaveAs(path);
        }

        ImportReadResult source = await new MassarStudentTransferReader(ImportKind.StudentArrivals)
            .ReadWithMetadataAsync(path);

        Assert.Equal("مستوى خاص بالمؤسسة", Assert.Single(source.Rows).Values["level"]);
    }

    private static void WriteTransferSheet(IXLWorksheet sheet, bool arrival, string? level, params string[] codes)
    {
        sheet.Cell("D2").Value = arrival ? "لائحة التحويلات (الوافدون)" : "لائحة التحويلات (المغادرون)";
        sheet.Cell("F6").Value = "المؤسسة:";
        sheet.Cell("G6").Value = "الثانوية التأهيلية للاختبار";
        sheet.Cell("A7").Value = ": المستوى";
        if (!string.IsNullOrEmpty(level))
        {
            sheet.Cell("C7").Value = level;
        }
        sheet.Cell("F7").Value = "السنة الدراسية:";
        sheet.Cell("G7").Value = Year;
        sheet.Cell("A10").InsertData(new[] { arrival ? ArrivalsHeaders : DeparturesHeaders });
        int row = 11;
        foreach (string code in codes)
        {
            string[] cells = [code, "تجريبي", "تلميذ", "04-09-2026", "تحويل فردي",
                "الثانوية التأهيلية للاختبار", "المؤسسة الأخرى", "مديرية الاختبار", "أكاديمية الاختبار"];
            sheet.Cell(row, 1).InsertData(new[] { cells });
            row++;
        }
    }

    private static Student StudentWithStatus(string code, StudentStatus status) => new()
    {
        Code = code, FullName = "تلميذ تجريبي", CycleCode = CycleCode, SchoolYear = Year, Status = status,
    };

    private static string CreateWorkbook(string folder, bool arrival)
    {
        string path = Path.Combine(folder, "transfers.xlsx");
        using var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet(arrival ? "ListEleveRecus" : "ListElevePartant");
        sheet.Cell("D2").Value = arrival ? "لائحة التحويلات (الوافدون)" : "لائحة التحويلات (المغادرون)";
        sheet.Cell("F6").Value = "المؤسسة:";
        sheet.Cell("G6").Value = "الثانوية التأهيلية للاختبار";
        sheet.Cell("A7").Value = ": المستوى";
        sheet.Cell("C7").Value = "الأولى إعدادي مسار دولي";
        sheet.Cell("F7").Value = "السنة الدراسية:";
        sheet.Cell("G7").Value = Year;
        sheet.Cell("A10").InsertData(new[] { arrival ? ArrivalsHeaders : DeparturesHeaders });
        for (int index = 1; index <= 2; index++)
        {
            string[] row = [$"T{index:D9}", "تجريبي", "تلميذ", "04-09-2026", "تحويل فردي",
                "الثانوية التأهيلية للاختبار", "المؤسسة الأخرى", "مديرية الاختبار", index == 1 ? "أكاديمية الاختبار" : ""];
            sheet.Cell(10 + index, 1).InsertData(new[] { row });
        }
        workbook.SaveAs(path);
        return path;
    }

    private sealed class TestActor : IActorProvider
    {
        public ActorContext Current { get; } = new(7, CycleCode, new HashSet<string> { Roles.Principal });
    }

    private sealed class TestClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
    }
}
