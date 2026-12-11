using System.IO;

using System.Security.Cryptography;

using Microsoft.Data.Sqlite;

using Microsoft.EntityFrameworkCore;

using Pencil2.Application.Absences;
using Pencil2.Application.Profile;

using Pencil2.Application.Students;

using Pencil2.Domain.Absences;

using Pencil2.Domain.Lookups;

using Pencil2.Domain.Students;

using Pencil2.Infrastructure.Data;

using Pencil2.Infrastructure.Repositories;

using Xunit;



namespace Pencil2.Infrastructure.Tests.Data;



public sealed class RepositoryRoundTripTests

{

    [Fact]

    public async Task StudentAndAbsenceRoundTripOnEncryptedDatabase()

    {

        byte[] key = RandomNumberGenerator.GetBytes(32);

        string dbPath = Path.Combine(Path.GetTempPath(), "pencil2-repo-" + Guid.NewGuid().ToString("N") + ".db");

        Pencil2DbContextFactory factory = new(dbPath, () => (byte[])key.Clone(), true);

        try

        {

            using (Pencil2DbContext context = factory.CreateDbContext())

            {

                await context.Database.MigrateAsync();

                await SeedLookupParentsAsync(context);

            }



            EfStudentRepository students = new(factory);

            Student student = new()

            {

                Code = "X123",

                FullName = "Test Eleve",

                SchoolYear = "2025-2026",

                CycleCode = "C",

                Level = "1",

                SchoolName = "S",

            };

            long id = await students.InsertAsync(student);

            Assert.True(id > 0);



            Student? fetched = await students.GetByCodeAsync("X123", "2025-2026", "C");

            Assert.NotNull(fetched);

            Assert.Equal("Test Eleve", fetched.FullName);

            Assert.NotEqual(default, fetched.CreatedAt);



            EfAbsenceRepository absences = new(factory);

            Absence row = new()

            {

                StudentCode = "X123",

                Month = "2025-10",

                AbsenceType = AbsenceType.Unjustified,

                Hours = 2,

                SchoolYear = "2025-2026",

                CycleCode = "C",

            };

            Assert.Equal(1, await absences.UpsertAsync(row));

            Assert.Single(await absences.ListByYearAsync("2025-2026", "C"));



            Assert.Equal(1, await students.SoftDeleteByIdAsync(id, "C"));

            Assert.Empty(await students.ListByYearAsync("2025-2026", "C"));

        }

        finally

        {

            TestDb.ClearPool(dbPath);

            string[] suffixes = ["", "-wal", "-shm", "-journal"];

            foreach (string suffix in suffixes)

            {

                string path = dbPath + suffix;

                if (File.Exists(path))

                {

                    File.Delete(path);

                }

            }

        }

    }



    [Fact]

    public async Task SoftDeleteOneStudentCascadesAbsencesAndLetters()

    {

        (Pencil2DbContextFactory factory, string dbPath) = await CreateDatabaseAsync();

        try

        {

            EfStudentRepository students = new(factory);

            long id = await students.InsertAsync(NewStudent("ST-DEL", section: "S1"));

            EfAbsenceRepository absences = new(factory);

            Assert.Equal(1, await absences.UpsertAsync(new Absence

            {

                StudentCode = "ST-DEL",

                Month = "2025-10",

                AbsenceType = AbsenceType.Unjustified,

                Hours = 3,

                SchoolYear = "2025-2026",

                CycleCode = "C",

            }));

            EfCorrespondenceRepository letters = new(factory);

            Assert.True(await letters.InsertAsync(new CorrespondenceLetter

            {

                StudentCode = "ST-DEL",

                LetterType = "convocation",

                SchoolYear = "2025-2026",

                CycleCode = "C",

            }) > 0);

            Assert.Equal(3, (await absences.GetStatsAsync("2025-2026", "C")).TotalHours);



            Assert.Equal(1, await students.SoftDeleteByIdAsync(id, "C"));



            Assert.Empty(await absences.ListByYearAsync("2025-2026", "C"));

            Assert.Empty(await letters.ListByYearAsync("2025-2026", "C"));

            Assert.Equal(0, (await absences.GetStatsAsync("2025-2026", "C")).TotalHours);

        }

        finally

        {

            DeleteDatabase(dbPath);

        }

    }



    [Theory]

    [InlineData("50%", "A50%B")]

    [InlineData("a_b", "A_B_C")]

    [InlineData("[x", "A[X")]

    public async Task StudentSearchTreatsLikeWildcardsAsLiteralText(string term, string literalCode)

    {

        (Pencil2DbContextFactory factory, string dbPath) = await CreateDatabaseAsync();

        try

        {

            EfStudentRepository students = new(factory);

            await students.InsertAsync(NewStudent(literalCode, section: "S1"));

            // Decoys that only match if % or _ is interpreted as a wildcard.

            await students.InsertAsync(NewStudent("A50ZZB", section: "S1"));

            await students.InsertAsync(NewStudent("AXBYC", section: "S1"));



            IReadOnlyList<Student> rows = await students.SearchAsync(

                "2025-2026", "C", string.Empty, string.Empty, term);



            Student row = Assert.Single(rows);

            Assert.Equal(literalCode, row.Code);

        }

        finally

        {

            DeleteDatabase(dbPath);

        }

    }



    [Fact]

    public async Task StudentStatusBulkRoundTrip()

    {

        (Pencil2DbContextFactory factory, string dbPath) = await CreateDatabaseAsync();

        try

        {

            EfStudentRepository students = new(factory);

            long activeId = await students.InsertAsync(NewStudent("ST-ACT", section: "S1"));

            long dropoutId = await students.InsertAsync(NewStudent("ST-DRP", section: "S1"));

            long expelledId = await students.InsertAsync(NewStudent("ST-EXP", section: "S2"));

            List<(long StudentId, string Status)> items = new()

            {

                (dropoutId, StudentStatusCodes.Dropout),

                (expelledId, StudentStatusCodes.Expelled),

                (0, StudentStatusCodes.Dropout),

                (activeId, "bogus"),

                (999999L, StudentStatusCodes.Dropout),

            };

            int updated = await students.UpdateStatusBulkAsync(items, "C");

            Assert.Equal(2, updated);



            StudentsByStatusResult all = await students.GetByStatusAsync(

                "2025-2026", "C", string.Empty, string.Empty, string.Empty);

            Assert.Equal(2, all.Rows.Count);

            Assert.Equal(2, all.Summary.Total);

            Assert.Equal(1, all.Summary.Dropouts);

            Assert.Equal(1, all.Summary.Expelled);

            Assert.Equal(3, all.Summary.TotalStudents);



            StudentsByStatusResult dropouts = await students.GetByStatusAsync(

                "2025-2026", "C", StudentStatusCodes.Dropout, string.Empty, string.Empty);

            Assert.Single(dropouts.Rows);



            StudentsByStatusResult invalid = await students.GetByStatusAsync(

                "2025-2026", "C", "bogus", string.Empty, string.Empty);

            Assert.Equal(2, invalid.Rows.Count);

        }

        finally

        {

            DeleteDatabase(dbPath);

        }

    }



    [Fact]

    public async Task BulkUpsertAppliesStatusOnlyWhenProvided()

    {

        (Pencil2DbContextFactory factory, string dbPath) = await CreateDatabaseAsync();

        try

        {

            EfStudentRepository students = new(factory);

            long id = await students.InsertAsync(NewStudent("ST-H10"));

            Assert.Equal(1, await students.UpdateStatusBulkAsync([(id, StudentStatusCodes.Dropout)], "C"));



            // H10: no status on the row = keep the dropout.

            BulkUpsertResult kept = await students.UpsertBulkAsync(

                [new StudentBulkUpsert(NewStudent("ST-H10"), Status: null)], "C");

            Assert.Equal(1, kept.Applied);

            Assert.Equal(StudentStatus.Dropout,

                (await students.GetByCodeAsync("ST-H10", "2025-2026", "C"))!.Status);



            // Explicit "active" = re-activate the dropout.

            BulkUpsertResult reactivated = await students.UpsertBulkAsync(

                [new StudentBulkUpsert(NewStudent("ST-H10"), StudentStatus.Active)], "C");

            Assert.Equal(1, reactivated.Applied);

            Assert.Equal(StudentStatus.Active,

                (await students.GetByCodeAsync("ST-H10", "2025-2026", "C"))!.Status);

        }

        finally

        {

            DeleteDatabase(dbPath);

        }

    }

    [Fact]
    public async Task ReimportPreservesEditorOwnedRegistrationType()
    {
        (Pencil2DbContextFactory factory, string dbPath) = await CreateDatabaseAsync();
        try
        {
            EfStudentRepository students = new(factory);

            var s1 = NewStudent("ST-REG1");
            s1.RegistrationType = "";
            var s2 = NewStudent("ST-REG2");
            s2.RegistrationType = "";
            await students.UpsertBulkAsync([new StudentBulkUpsert(s1, null), new StudentBulkUpsert(s2, null)], "C");

            var loaded1 = await students.GetByCodeAsync("ST-REG1", "2025-2026", "C");
            var loaded2 = await students.GetByCodeAsync("ST-REG2", "2025-2026", "C");
            Assert.Equal("new", loaded1!.RegistrationType);
            Assert.Equal("new", loaded2!.RegistrationType);

            await students.UpdateFieldsAsync(loaded1.Id, "C", new Dictionary<string, object?> { ["registration_type"] = "repeater" });
            var edited = await students.GetByCodeAsync("ST-REG1", "2025-2026", "C");
            Assert.Equal("repeater", edited!.RegistrationType);

            var reimport1 = NewStudent("ST-REG1");
            reimport1.RegistrationType = "";
            var reimport3 = NewStudent("ST-REG3");
            reimport3.RegistrationType = "";
            await students.UpsertBulkAsync([new StudentBulkUpsert(reimport1, null), new StudentBulkUpsert(reimport3, null)], "C");

            var after1 = await students.GetByCodeAsync("ST-REG1", "2025-2026", "C");
            var after3 = await students.GetByCodeAsync("ST-REG3", "2025-2026", "C");
            Assert.Equal("repeater", after1!.RegistrationType);
            Assert.Equal("new", after3!.RegistrationType);
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]

    public async Task StudentMovementRoundTrip()

    {

        (Pencil2DbContextFactory factory, string dbPath) = await CreateDatabaseAsync();

        try

        {

            EfStudentRepository students = new(factory);

            long id = await students.InsertAsync(NewStudent("ST-M1", section: "S1"));



            await students.InsertMovementAsync(new StudentMovement

            {

                StudentId = (int)id,

                MovementType = MovementType.Internal,

                FromSection = "S1",

                ToSection = "S2",

                MovementDate = new DateOnly(2025, 10, 1),

                SchoolYear = "2025-2026",

                CycleCode = "C",

            });

            await students.UpdateSectionAsync(id, "C", "S2");

            Student? moved = await students.GetByIdAsync(id, "C");

            Assert.NotNull(moved);

            Assert.True(moved.Section == "S2");



            await students.InsertMovementAsync(new StudentMovement

            {

                StudentId = (int)id,

                MovementType = MovementType.Departure,

                MovementDate = new DateOnly(2025, 10, 5),

                Notes = "synthetic",

                SchoolYear = "2025-2026",

                CycleCode = "C",

            });

            await students.UpdateStatusAsync(id, "C", StudentStatus.Inactive);

            Student? departed = await students.GetByIdAsync(id, "C");

            Assert.NotNull(departed);

            Assert.Equal(StudentStatus.Inactive, departed.Status);



            await students.InsertMovementAsync(new StudentMovement

            {

                StudentId = (int)id,

                MovementType = MovementType.Arrival,

                MovementDate = new DateOnly(2025, 10, 6),

                SchoolYear = "2025-2026",

                CycleCode = "C",

            });

            await students.UpdateStatusAsync(id, "C", StudentStatus.Active);

            Student? arrived = await students.GetByIdAsync(id, "C");

            Assert.NotNull(arrived);

            Assert.Equal(StudentStatus.Active, arrived.Status);



            IReadOnlyList<StudentMovementRow> rows = await students.ListMovementsAsync("2025-2026", "C");

            Assert.Equal(3, rows.Count);

            Assert.Equal("arrival", rows[0].MovementType);

            Assert.True(rows[0].StudentCode == "ST-M1");



            MovementStats stats = await students.GetMovementStatsAsync("2025-2026", "C");

            Assert.Equal(1, stats.Arrival);

            Assert.Equal(1, stats.Departure);

            Assert.Equal(1, stats.Internal);

            Assert.Equal(0, stats.Dropout);

        }

        finally

        {

            DeleteDatabase(dbPath);

        }

    }



    [Fact]

    public async Task SectionEditAndInternalMovementCreateMissingSectionRows()

    {

        (Pencil2DbContextFactory factory, string dbPath) = await CreateDatabaseAsync();

        try

        {

            EfStudentRepository students = new(factory);

            long id = await students.InsertAsync(NewStudent("ST-SEC", section: "S1"));



            int updated = await students.UpdateFieldsAsync(

                id, "C", new Dictionary<string, object?> { ["section"] = "S-EDIT" });

            Assert.Equal(1, updated);

            Assert.Equal("S-EDIT", (await students.GetByIdAsync(id, "C"))!.Section);



            await students.InsertMovementAsync(new StudentMovement

            {

                StudentId = (int)id,

                MovementType = MovementType.Internal,

                FromSection = "S-EDIT",

                ToSection = "S-MOVE",

                MovementDate = new DateOnly(2025, 10, 2),

                SchoolYear = "2025-2026",

                CycleCode = "C",

            });

            await students.UpdateSectionAsync(id, "C", "S-MOVE");

            Assert.Equal("S-MOVE", (await students.GetByIdAsync(id, "C"))!.Section);



            await using Pencil2DbContext db = factory.CreateDbContext();

            Assert.True(await db.Sections.AnyAsync(

                s => s.SectionCode == "S-EDIT" && s.CycleCode == "C" && s.SchoolYear == "2025-2026"));

            Assert.True(await db.Sections.AnyAsync(

                s => s.SectionCode == "S-MOVE" && s.CycleCode == "C" && s.SchoolYear == "2025-2026"));

        }

        finally

        {

            DeleteDatabase(dbPath);

        }

    }



    [Fact]

    public async Task StudentFilesRoundTrip()

    {

        (Pencil2DbContextFactory factory, string dbPath) = await CreateDatabaseAsync();

        try

        {

            EfStudentRepository students = new(factory);

            await students.InsertAsync(NewStudent("ST-F1"));

            await students.InsertAsync(NewStudent("ST-F2", cycle: "Q"));



            await students.SetDocumentStatusAsync("ST-F1", "2025-2026", "C", "cin", true);

            await students.SetDocumentStatusAsync("ST-F1", "2025-2026", "C", "photo", false);



            List<FileUpsertItem> items = new()

            {

                new FileUpsertItem("ST-F1", "2025-2026", "birth_cert", true),

                new FileUpsertItem("ST-F2", "2025-2026", "cin", true),

            };

            FilesBulkResult bulk = await students.UpsertFilesBulkAsync(items, "C");

            Assert.Equal(1, bulk.Applied);

            Assert.Equal(1, bulk.SkippedOtherCycle);



            List<FileUpsertItem> unknown = new()

            {

                new FileUpsertItem("ST-UNKNOWN", "2025-2026", "cin", true),

            };

            await Assert.ThrowsAsync<StudentValidationException>(

                () => students.UpsertFilesBulkAsync(unknown, "C"));



            IReadOnlyList<StudentFileRow> rows = await students.ListFilesByYearAsync("2025-2026", "C");

            StudentFileRow row = Assert.Single(rows);

            Assert.Equal(3, row.Docs.Count);

            Assert.Equal(2, row.DocsCount);

            Assert.True(row.Docs["cin"]);

        }

        finally

        {

            DeleteDatabase(dbPath);

        }

    }



    [Fact]

    public async Task AbsenceUpsertEnforcesStudentOwner()

    {

        (Pencil2DbContextFactory factory, string dbPath) = await CreateDatabaseAsync();

        try

        {

            EfStudentRepository students = new(factory);

            long ownerId = await students.InsertAsync(NewStudent("ST-A1", section: "S1"));

            await students.InsertAsync(NewStudent("ST-A2", cycle: "Q"));

            EfAbsenceRepository absences = new(factory);



            Absence unknown = new()

            {

                StudentCode = "ST-UNKNOWN",

                Month = "2025-10",

                AbsenceType = AbsenceType.Unjustified,

                Hours = 2,

                SchoolYear = "2025-2026",

                CycleCode = "C",

            };

            await Assert.ThrowsAsync<AbsenceValidationException>(() => absences.UpsertAsync(unknown));



            Absence foreign = new()

            {

                StudentCode = "ST-A2",

                Month = "2025-10",

                AbsenceType = AbsenceType.Unjustified,

                Hours = 2,

                SchoolYear = "2025-2026",

                CycleCode = "C",

            };

            Assert.Equal(0, await absences.UpsertAsync(foreign));



            Absence row = new()

            {

                StudentId = 999999,

                StudentCode = "ST-A1",

                AbsenceDate = new DateOnly(2025, 10, 7),

                Month = "2025-10",

                AbsenceType = AbsenceType.Unjustified,

                Hours = 2,

                Days = 1,

                SchoolYear = "2025-2026",

                CycleCode = "C",

            };

            Assert.Equal(1, await absences.UpsertAsync(row));

            Assert.True(row.StudentId == ownerId);



            Absence update = new()

            {

                StudentCode = "ST-A1",

                Month = "2025-10",

                AbsenceType = AbsenceType.Unjustified,

                Hours = 5,

                SchoolYear = "2025-2026",

                CycleCode = "C",

            };

            Assert.Equal(1, await absences.UpsertAsync(update));

            IReadOnlyList<AbsenceDto> listed = await absences.ListByYearAsync("2025-2026", "C");

            AbsenceDto single = Assert.Single(listed);

            Assert.Equal(5.0, single.Hours);

            Assert.True(single.StudentId == ownerId);

            Assert.True(single.FullName == "Eleve ST-A1");

            Assert.True(single.Section == "S1");



            Assert.Empty(await absences.GetByStudentIdAsync(0, "2025-2026", "C"));

            Assert.Single(await absences.GetByStudentIdAsync(ownerId, "2025-2026", "C"));

            Assert.Single(await absences.GetByStudentCodeAsync("ST-A1", "2025-2026", "C"));

            Assert.Single(await absences.GetBySectionAsync("S1", "2025-2026", "C"));

            Assert.Empty(await absences.GetBySectionAsync("S9", "2025-2026", "C"));



            AbsenceStatsDto stats = await absences.GetStatsAsync("2025-2026", "C");

            Assert.Equal(5.0, stats.TotalHours);

            Assert.True(Assert.Single(stats.TopAbsentees).StudentId == ownerId);



            StudentAbsenceSummaryDto summary =

                Assert.Single(await absences.GetSummaryByStudentAsync("2025-2026", "C"));

            Assert.Equal(5.0, summary.TotalHours);

            Assert.Equal(5.0, summary.UnjustifiedHours);

            Assert.Equal(0.0, summary.JustifiedHours);

        }

        finally

        {

            DeleteDatabase(dbPath);

        }

    }



    [Fact]

    public async Task AbsenceReadsAreCycleIsolated()

    {

        (Pencil2DbContextFactory factory, string dbPath) = await CreateDatabaseAsync();

        try

        {

            EfStudentRepository students = new(factory);

            await students.InsertAsync(NewStudent("ST-I1"));

            await students.InsertAsync(NewStudent("ST-I2", cycle: "Q"));

            EfAbsenceRepository absences = new(factory);

            Assert.Equal(1, await absences.UpsertAsync(new Absence

            {

                StudentCode = "ST-I1",

                Month = "2025-10",

                AbsenceType = AbsenceType.Unjustified,

                Hours = 1,

                SchoolYear = "2025-2026",

                CycleCode = "C",

            }));

            Assert.Equal(1, await absences.UpsertAsync(new Absence

            {

                StudentCode = "ST-I2",

                Month = "2025-10",

                AbsenceType = AbsenceType.Justified,

                Hours = 1,

                SchoolYear = "2025-2026",

                CycleCode = "Q",

            }));

            Assert.Single(await absences.ListByYearAsync("2025-2026", "C"));

            Assert.Single(await absences.ListByYearAsync("2025-2026", "Q"));

            Assert.Empty(await absences.GetByStudentCodeAsync("ST-I1", "2025-2026", "Q"));

        }

        finally

        {

            DeleteDatabase(dbPath);

        }

    }



    [Fact]

    public async Task CorrespondenceRoundTrip()

    {

        (Pencil2DbContextFactory factory, string dbPath) = await CreateDatabaseAsync();

        try

        {

            EfStudentRepository students = new(factory);

            long ownerId = await students.InsertAsync(NewStudent("ST-C1", section: "S1"));

            await students.InsertAsync(NewStudent("ST-C2", cycle: "Q"));

            EfCorrespondenceRepository letters = new(factory);



            CorrespondenceLetter unknown = new()

            {

                StudentCode = "ST-UNKNOWN",

                LetterType = "convocation",

                SchoolYear = "2025-2026",

                CycleCode = "C",

            };

            await Assert.ThrowsAsync<AbsenceValidationException>(() => letters.InsertAsync(unknown));



            CorrespondenceLetter foreign = new()

            {

                StudentCode = "ST-C2",

                LetterType = "convocation",

                SchoolYear = "2025-2026",

                CycleCode = "C",

            };

            await Assert.ThrowsAsync<AbsenceValidationException>(() => letters.InsertAsync(foreign));



            CorrespondenceLetter letter = new()

            {

                StudentCode = "ST-C1",

                LetterType = "convocation",

                LetterDate = new DateOnly(2025, 10, 7),

                TotalHours = 6,

                SchoolYear = "2025-2026",

                CycleCode = "C",

            };

            long letterId = await letters.InsertAsync(letter);

            Assert.True(letterId > 0);

            Assert.True(letter.StudentId == ownerId);



            CorrespondenceLetter byId = new()

            {

                StudentId = ownerId,

                LetterType = "rappel",

                SchoolYear = "2025-2026",

                CycleCode = "C",

            };

            Assert.True(await letters.InsertAsync(byId) > 0);

            Assert.True(byId.StudentCode == "ST-C1");



            IReadOnlyList<CorrespondenceLetterDto> listed = await letters.ListByYearAsync("2025-2026", "C");

            Assert.Equal(2, listed.Count);

            Assert.All(listed, l => Assert.True(l.FullName == "Eleve ST-C1"));



            Assert.Equal(2, (await letters.ListByStudentAsync(ownerId, "C")).Count);

            Assert.Empty(await letters.ListByStudentAsync(0, "C"));



            await letters.MarkPrintedAsync(letterId, "2025-2026", "C");

            CorrespondenceLetterDto printed = (await letters.ListByYearAsync("2025-2026", "C"))

                .First(l => l.Id == letterId);

            Assert.True(printed.Printed);

            await letters.MarkPrintedAsync(0, "2025-2026", "C");



            Assert.Empty(await letters.ListByYearAsync("2025-2026", "Q"));

        }

        finally

        {

            DeleteDatabase(dbPath);

        }

    }



    [Fact]

    public async Task SoftDeleteByYearRemovesDependents()

    {

        (Pencil2DbContextFactory factory, string dbPath) = await CreateDatabaseAsync();

        try

        {

            EfStudentRepository students = new(factory);

            long d1 = await students.InsertAsync(NewStudent("ST-D1"));

            await students.InsertAsync(NewStudent("ST-KEEP", cycle: "Q"));

            await students.InsertAsync(NewStudent("ST-NEXT", year: "2026-2027"));

            await students.InsertMovementAsync(new StudentMovement

            {

                StudentId = (int)d1,

                MovementType = MovementType.Arrival,

                MovementDate = new DateOnly(2025, 9, 15),

                SchoolYear = "2025-2026",

                CycleCode = "C",

            });

            await students.SetDocumentStatusAsync("ST-D1", "2025-2026", "C", "cin", true);

            EfAbsenceRepository absences = new(factory);

            Absence row = new()

            {

                StudentCode = "ST-D1",

                Month = "2025-09",

                AbsenceType = AbsenceType.Justified,

                Hours = 1,

                SchoolYear = "2025-2026",

                CycleCode = "C",

            };

            Assert.Equal(1, await absences.UpsertAsync(row));



            EfCorrespondenceRepository letters = new(factory);

            CorrespondenceLetter letter = new()

            {

                StudentCode = "ST-D1",

                LetterType = "convocation",

                SchoolYear = "2025-2026",

                CycleCode = "C",

            };

            Assert.True(await letters.InsertAsync(letter) > 0);



            int deleted = await students.SoftDeleteByYearAsync("2025-2026", "C");

            Assert.Equal(1, deleted);

            Assert.Empty(await students.ListByYearAsync("2025-2026", "C"));

            Assert.Empty(await students.ListMovementsAsync("2025-2026", "C"));

            Assert.Empty(await students.ListFilesByYearAsync("2025-2026", "C"));

            Assert.Empty(await absences.ListByYearAsync("2025-2026", "C"));

            Assert.Empty(await letters.ListByYearAsync("2025-2026", "C"));

            Assert.Single(await students.ListByYearAsync("2025-2026", "Q"));

            Assert.Single(await students.ListByYearAsync("2026-2027", "C"));

        }

        finally

        {

            DeleteDatabase(dbPath);

        }

    }



    private static async Task<(Pencil2DbContextFactory Factory, string DbPath)> CreateDatabaseAsync()

    {

        byte[] key = RandomNumberGenerator.GetBytes(32);

        string dbPath = Path.Combine(Path.GetTempPath(), "pencil2-repo-" + Guid.NewGuid().ToString("N") + ".db");

        Pencil2DbContextFactory factory = new(dbPath, () => (byte[])key.Clone(), true);

        using (Pencil2DbContext context = factory.CreateDbContext())

        {

            await context.Database.MigrateAsync();

            await SeedLookupParentsAsync(context);

        }



        return (factory, dbPath);

    }



    private static async Task SeedLookupParentsAsync(Pencil2DbContext context)

    {

        // FK parents for every (section, cycle, year) students in this fixture use.

        context.Cycles.AddRange(

            new Cycle { Code = "C", LabelAr = "C" },

            new Cycle { Code = "Q", LabelAr = "Q" });

        context.EducationLevels.AddRange(

            new EducationLevel { LevelCode = "L1", CycleCode = "C", LabelAr = "L1" },

            new EducationLevel { LevelCode = "L1", CycleCode = "Q", LabelAr = "L1" });

        context.Sections.AddRange(

            new Section

            {

                SectionCode = "S1", RawName = "S1", NormalizedName = "s1",

                CycleCode = "C", LevelCode = "L1", SchoolYear = "2025-2026",

            },

            new Section

            {

                SectionCode = "S2", RawName = "S2", NormalizedName = "s2",

                CycleCode = "C", LevelCode = "L1", SchoolYear = "2025-2026",

            },

            new Section

            {

                SectionCode = "S1", RawName = "S1", NormalizedName = "s1",

                CycleCode = "Q", LevelCode = "L1", SchoolYear = "2025-2026",

            },

            new Section

            {

                SectionCode = "S1", RawName = "S1", NormalizedName = "s1",

                CycleCode = "C", LevelCode = "L1", SchoolYear = "2026-2027",

            });

        await context.SaveChangesAsync();

    }



    [Fact]

    public async Task StatusQueryFiltersInSqlButKeepsTheFullSummary()

    {

        (Pencil2DbContextFactory factory, string dbPath) = await CreateDatabaseAsync();

        try

        {

            EfStudentRepository students = new(factory);

            await students.InsertAsync(NewStudent("ST-ACT"));

            Student dropout = NewStudent("ST-DRP", section: "S2");

            dropout.Status = StudentStatus.Dropout;

            dropout.FullName = "Eleve Dropout";

            await students.InsertAsync(dropout);

            Student expelled = NewStudent("ST-EXP");

            expelled.Status = StudentStatus.Expelled;

            await students.InsertAsync(expelled);



            StudentsByStatusResult all = await students.GetByStatusAsync(

                "2025-2026", "C", string.Empty, string.Empty, string.Empty);



            Assert.Equal(2, all.Summary.Total);

            Assert.Equal(1, all.Summary.Dropouts);

            Assert.Equal(1, all.Summary.Expelled);

            Assert.Equal(3, all.Summary.TotalStudents);

            Assert.Equal(2, all.Rows.Count);



            StudentsByStatusResult dropouts = await students.GetByStatusAsync(

                "2025-2026", "C", "dropout", "S2", "dropout");



            StudentWithStatus only = Assert.Single(dropouts.Rows);

            Assert.Equal("ST-DRP", only.Student.Code);

            Assert.Equal(2, dropouts.Summary.Total);

            Assert.Equal(3, dropouts.Summary.TotalStudents);

        }

        finally

        {

            DeleteDatabase(dbPath);

        }

    }



    [Fact]

    public async Task ProfileTabsAndSnapshotRoundTripAndCascade()

    {

        (Pencil2DbContextFactory factory, string dbPath) = await CreateDatabaseAsync();

        try

        {

            EfStudentRepository students = new(factory);

            long id = await students.InsertAsync(NewStudent("PROFILE"));

            EfProfileRepository profiles = new(factory);

            foreach (string tab in Pencil2.Domain.Profile.ProfileTabs.Keys)

            {

                Assert.Equal(SaveTabStatus.Saved, (await profiles.SaveTabAsync("PROFILE", "2025-2026", "C", tab, "{}", null)).Status);

            }

            var existingHealth = (await profiles.ListTabsAsync("PROFILE", "2025-2026", "C")).First(x => x.TabKey == "health");
            Assert.Equal(SaveTabStatus.Saved, (await profiles.SaveTabAsync("PROFILE", "2025-2026", "C", "health", "{\"notes\":\"private\"}", "1", existingHealth.UpdatedAt)).Status);

            Assert.Equal(SaveTabStatus.ForeignCycle, (await profiles.SaveTabAsync("PROFILE", "2025-2026", "Q", "health", "{}", null)).Status);

            var rows = await profiles.ListTabsAsync("PROFILE", "2025-2026", "C");

            Assert.Equal(5, rows.Count);

            Assert.Contains(rows, x => x.TabKey == "health" && x.DataJson.Contains("private", StringComparison.Ordinal));

            Assert.Empty(await profiles.ListTabsAsync("PROFILE", "2025-2026", "Q"));

            using (Pencil2DbContext db = factory.CreateDbContext())

            {

                var health = await db.StudentProfileData.SingleAsync(x => x.TabKey == "health");

                health.CycleCode = "Q";

                await db.SaveChangesAsync();

            }

            Assert.Equal(SaveTabStatus.ForeignCycle, (await profiles.SaveTabAsync("PROFILE", "2025-2026", "C", "health", "{}", null)).Status);

            using (Pencil2DbContext db = factory.CreateDbContext())

            {

                var health = await db.StudentProfileData.SingleAsync(x => x.TabKey == "health");

                Assert.Contains("private", health.DataJson, StringComparison.Ordinal);

                health.CycleCode = "C";

                await db.SaveChangesAsync();

            }

            await profiles.SaveRiskSnapshotAsync("PROFILE", "2025-2026", "C", 20, "low", null);

            await profiles.SaveRiskSnapshotAsync("PROFILE", "2025-2026", "C", 80, "high", null);

            using (Pencil2DbContext db = factory.CreateDbContext())

            {

                var snapshot = await db.StudentRiskSnapshots.SingleAsync();

                Assert.Equal(80, snapshot.RiskScore);

            }

            Assert.Equal(1, await students.SoftDeleteByIdAsync(id, "C"));

            using Pencil2DbContext check = factory.CreateDbContext();

            Assert.Empty(await check.StudentProfileData.ToListAsync());

            Assert.Empty(await check.StudentRiskSnapshots.ToListAsync());

        }

        finally

        {

            DeleteDatabase(dbPath);

        }

    }



    [Fact]

    public async Task ClearingYearDeletesProfileRecordsOnlyForSelectedCycle()

    {

        (Pencil2DbContextFactory factory, string dbPath) = await CreateDatabaseAsync();

        try

        {

            EfStudentRepository students = new(factory);

            await students.InsertAsync(NewStudent("CLEAR-C"));

            await students.InsertAsync(NewStudent("KEEP-Q", cycle: "Q"));

            EfProfileRepository profiles = new(factory);

            foreach ((string code, string cycle) in new[] { ("CLEAR-C", "C"), ("KEEP-Q", "Q") })

            {

                Assert.Equal(SaveTabStatus.Saved, (await profiles.SaveTabAsync(code, "2025-2026", cycle, "social", "{}", null)).Status);

                await profiles.SaveRiskSnapshotAsync(code, "2025-2026", cycle, 10, "low", null);

            }

            Assert.Equal(1, await students.SoftDeleteByYearAsync("2025-2026", "C"));

            using Pencil2DbContext db = factory.CreateDbContext();

            Assert.Equal("KEEP-Q", (await db.StudentProfileData.SingleAsync()).StudentCode);

            Assert.Equal("KEEP-Q", (await db.StudentRiskSnapshots.SingleAsync()).StudentCode);

        }

        finally

        {

            DeleteDatabase(dbPath);

        }

    }



    [Fact]

    public async Task ProfileImportMergesLegacyVersionsAndFillsCycle()

    {

        (Pencil2DbContextFactory factory, string dbPath) = await CreateDatabaseAsync();

        try

        {

            await new EfStudentRepository(factory).InsertAsync(NewStudent("IMPORT"));

            await using (var target = new Pencil2.Infrastructure.Importer.SqliteImportTarget(factory, TimeProvider.System))

            {

                string[] columns = ["id", "student_id", "student_code", "school_year", "tab_key", "data_json"];

                foreach (string table in new[] { "student_profile_data", "student_profile_data_v2" })

                {

                    await target.BeginTableAsync(table, columns);

                    var row = new Dictionary<string, object?>

                    {

                        ["id"] = table.EndsWith("v2", StringComparison.Ordinal) ? 2L : 1L,

                        ["student_id"] = 1L,

                        ["student_code"] = "IMPORT",

                        ["school_year"] = "2025-2026",

                        ["tab_key"] = "social",

                        ["data_json"] = table.EndsWith("v2", StringComparison.Ordinal) ? "{\"x\":2}" : "{\"x\":1}",

                    };

                    var result = await target.WriteBatchAsync(table, [row]);

                    Assert.Empty(result.Rejects);

                    Assert.Equal(1, result.WrittenRows);

                    await target.CompleteTableAsync(table);

                }

                await target.CommitAsync();

            }

            using Pencil2DbContext db = factory.CreateDbContext();

            var profile = await db.StudentProfileData.SingleAsync();

            Assert.Equal("C", profile.CycleCode);

            Assert.Equal("{\"x\":2}", profile.DataJson);

        }

        finally

        {

            DeleteDatabase(dbPath);

        }

    }



    private static Student NewStudent(string code, string year = "2025-2026", string cycle = "C", string section = "S1")

    {

        return new Student

        {

            Code = code,

            FullName = "Eleve " + code,

            SchoolYear = year,

            CycleCode = cycle,

            Level = "1",

            SchoolName = "S",

            Section = section,

        };

    }



    private static void DeleteDatabase(string dbPath)

    {

        TestDb.ClearPool(dbPath);

        string[] suffixes = ["", "-wal", "-shm", "-journal"];

        foreach (string suffix in suffixes)

        {

            string path = dbPath + suffix;

            if (File.Exists(path))

            {

                File.Delete(path);

            }

        }

    }

}

