using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Encryption;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Repositories;

public sealed class AssignmentSuggestionBatchTests
{
    private const string Year = "2025/2026";
    private const string OtherYear = "2024/2025";
    private const string Cycle = "secondary_collegial";
    private const string OtherCycle = "secondary_qualifiant";
    private const string Level = "1AC";
    private const string SectionCode = "A";
    private const string Subject = "MATH";

    private const string UniqueIndexSql =
        """
        CREATE UNIQUE INDEX IF NOT EXISTS "ix_teacher_teaching_assignments_unique_scope"
        ON "teacher_teaching_assignments" (
            "teacher_id",
            "school_year",
            "cycle_code",
            IFNULL("level_code", char(0)),
            IFNULL("section", char(0)),
            IFNULL("subject_code", char(0))
        );
        """;

    [Fact]
    public async Task EightNullCombinationsAndRepeatedRowsInsertOnce()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        int teacherId = await fixture.SeedTeacherAsync("ثماني");
        TeacherTeachingAssignment[] batch = Combinations(teacherId).ToArray();
        batch = [.. batch, Copy(batch[0], "second-source")];

        int inserted = await fixture.Repository.AddSuggestionsAsync(batch);
        int repeated = await fixture.Repository.AddSuggestionsAsync(batch);

        Assert.Equal(8, inserted);
        Assert.Equal(0, repeated);
        Assert.Equal(8, await fixture.CountAssignmentsAsync(teacherId));
        TeacherTeachingAssignment kept = await fixture.FindAsync(teacherId, null, null, null);
        Assert.Equal("first-source", kept.Source);
    }

    [Fact]
    public async Task CaseWhitespaceAndCyclesStayDistinctWhileConfirmedRowsStay()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        int teacherId = await fixture.SeedTeacherAsync("حالة");
        await fixture.SeedSectionsAsync("a", " A");

        int inserted = await fixture.Repository.AddSuggestionsAsync(
        [
            Suggestion(teacherId, section: "A", source: "upper"),
            Suggestion(teacherId, section: "a", source: "lower"),
            Suggestion(teacherId, section: " A", source: "padded"),
            Suggestion(teacherId, section: null, source: "bare"),
            Suggestion(teacherId, cycle: OtherCycle, source: "other-cycle"),
        ]);
        int again = await fixture.Repository.AddSuggestionsAsync(
            [Suggestion(teacherId, section: " A", source: "ignored")]);

        Assert.Equal(5, inserted);
        Assert.Equal(0, again);
        Assert.Equal(5, await fixture.CountAssignmentsAsync(teacherId));

        await fixture.MarkDecisionAsync(teacherId, "A",
            AssignmentConfidence.Confirmed, AssignmentDecisionSource.AdminDecision, 11, "2026-02-02T00:00:00.000Z");
        int blocked = await fixture.Repository.AddSuggestionsAsync(
            [Suggestion(teacherId, section: "A", source: "replacement",
                confidence: AssignmentConfidence.Rejected)]);
        TeacherTeachingAssignment confirmed = await fixture.FindAsync(teacherId, null, "A", null);

        Assert.Equal(0, blocked);
        Assert.Equal("upper", confirmed.Source);
        Assert.Equal(AssignmentConfidence.Confirmed, confirmed.Confidence);
        Assert.Equal(AssignmentDecisionSource.AdminDecision, confirmed.DecisionSource);
        Assert.Equal(11, confirmed.DecidedByUserId);
        Assert.Equal("2026-02-02T00:00:00.000Z", confirmed.DecidedAt);
        Assert.True(confirmed.IsActive);
    }

    [Fact]
    public async Task RejectedRowReservesTheIdentity()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        int teacherId = await fixture.SeedTeacherAsync("مرفوض");
        await fixture.SaveDirectAsync(Suggestion(teacherId, source: "stored",
            confidence: AssignmentConfidence.Rejected, active: false,
            decisionSource: AssignmentDecisionSource.PrincipalDecision));

        int inserted = await fixture.Repository.AddSuggestionsAsync(
            [Suggestion(teacherId, source: "again")]);
        TeacherTeachingAssignment row = await fixture.FindAsync(teacherId, null, null, null);

        Assert.Equal(0, inserted);
        Assert.Equal(AssignmentConfidence.Rejected, row.Confidence);
        Assert.False(row.IsActive);
        Assert.Equal(AssignmentDecisionSource.PrincipalDecision, row.DecisionSource);
        Assert.Equal("stored", row.Source);
    }

    [Fact]
    public async Task DataSchoolYearIsPartOfTheExactIdentity()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        int teacherId = await fixture.SeedTeacherAsync("سنة");
        await fixture.InsertWithoutForeignKeyAsync(teacherId, OtherYear, Cycle, "raw-year");

        int otherYear = await fixture.Repository.AddSuggestionsAsync(
            [Suggestion(teacherId, year: OtherYear, source: "should-skip")]);
        int thisYear = await fixture.Repository.AddSuggestionsAsync(
            [Suggestion(teacherId, source: "this-year")]);

        Assert.Equal(0, otherYear);
        Assert.Equal(1, thisYear);
        Assert.Equal("raw-year", (await fixture.FindAsync(teacherId, null, null, null, OtherYear)).Source);
        Assert.Equal(Year, (await fixture.FindAsync(teacherId, null, null, null, Year)).SchoolYear);
    }

    [Fact]
    public async Task ScopeQueryKeepsInactiveAffiliationsAndDropsArchivedTeachers()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        int active = await fixture.SeedTeacherAsync("نشط", affiliationActive: true);
        int inactiveAffiliation = await fixture.SeedTeacherAsync("انتساب متوقف", affiliationActive: false);
        int inactiveTeacher = await fixture.SeedTeacherAsync("غير نشط", activeTeacher: false);
        int archived = await fixture.SeedTeacherAsync("محفوظ", archived: true);
        int unaffiliated = await fixture.SeedTeacherAsync("بلا انتساب", affiliate: false);
        int otherCycle = await fixture.SeedTeacherAsync("سلك آخر", affiliationCycle: OtherCycle);
        int otherYear = await fixture.SeedTeacherAsync("سنة أخرى", schoolYear: OtherYear);
        int deleted = await fixture.SeedTeacherAsync("محذوف", deleted: true);

        IReadOnlySet<int> inScope = await fixture.Repository.FindSuggestionTeachersInScopeAsync(
            [active, inactiveAffiliation, inactiveTeacher, archived, unaffiliated, otherCycle, otherYear, deleted, 0],
            Year,
            Cycle);

        Assert.Equal([active, inactiveAffiliation], inScope.OrderBy(id => id).ToArray());
    }

    [Fact]
    public async Task ReadsGrowWithTeacherBatches()
    {
        await using Fixture fixture = await Fixture.CreateAsync(countCommands: true);
        const int sample = 551;
        int[] teacherIds = await fixture.SeedTeachersAsync(sample);
        SelectCounter counter = fixture.Counter!;

        await AssertSelectsAsync(fixture, counter, teacherIds.Take(1).ToArray(), assignmentSelects: 1, scopeSelects: 1);
        await AssertSelectsAsync(fixture, counter, teacherIds.Skip(1).Take(50).ToArray(), assignmentSelects: 1, scopeSelects: 1);
        await AssertSelectsAsync(fixture, counter, teacherIds.Skip(51).Take(500).ToArray(), assignmentSelects: 5, scopeSelects: 5);
    }

    [Fact]
    public async Task UniqueScopeConflictLeavesTheAmbientTransactionUsable()
    {
        // SQLite's expression index maps a null level, section, or subject to char(0).
        // A stored char(0) therefore collides with a null suggestion that the exact
        // in-memory identity does not treat as the same key. The savepoint has to
        // absorb that unique violation and leave the ambient transaction usable.
        await using Fixture fixture = await Fixture.CreateAsync();
        int winner = await fixture.SeedTeacherAsync("فائز");
        int other = await fixture.SeedTeacherAsync("آخر");
        const string storedSection = "\0";
        await fixture.SeedSectionsAsync(storedSection);
        await fixture.SaveDirectAsync(Suggestion(winner, section: storedSection, source: "stored",
            confidence: AssignmentConfidence.Confirmed,
            decisionSource: AssignmentDecisionSource.AdminDecision,
            decidedBy: 9,
            decidedAt: "2026-03-03T00:00:00.000Z"));

        await fixture.Unit.ExecuteAsync(async ct =>
        {
            int lost = await fixture.Repository.AddSuggestionsAsync(
                [Suggestion(winner, section: null, source: "loser")], ct);
            int inserted = await fixture.Repository.AddSuggestionsAsync(
                [Suggestion(other, source: "kept")], ct);
            Assert.Equal(0, lost);
            Assert.Equal(1, inserted);
        });

        TeacherTeachingAssignment stored = await fixture.FindAsync(winner, null, storedSection, null);
        TeacherTeachingAssignment kept = await fixture.FindAsync(other, null, null, null);
        Assert.Equal("stored", stored.Source);
        Assert.Equal(AssignmentConfidence.Confirmed, stored.Confidence);
        Assert.Equal(AssignmentDecisionSource.AdminDecision, stored.DecisionSource);
        Assert.Equal(9, stored.DecidedByUserId);
        Assert.Equal("2026-03-03T00:00:00.000Z", stored.DecidedAt);
        Assert.Equal("kept", kept.Source);
        Assert.Equal(AssignmentConfidence.ReviewRequired, kept.Confidence);
        Assert.Equal(1, await fixture.CountAssignmentsAsync(winner));
    }

    [Fact]
    public async Task ForeignKeyFailureIsNotTreatedAsADuplicate()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        int teacherId = await fixture.SeedTeacherAsync("سليم");

        await Assert.ThrowsAsync<DbUpdateException>(() => fixture.Unit.ExecuteAsync(async ct =>
        {
            int inserted = await fixture.Repository.AddSuggestionsAsync(
                [Suggestion(teacherId, source: "first")], ct);
            Assert.Equal(1, inserted);
            await fixture.Repository.AddSuggestionsAsync(
                [Suggestion(teacherId: 999_999, source: "missing-teacher")], ct);
        }));

        Assert.Equal(0, await fixture.CountAssignmentsAsync(teacherId));
    }

    private static async Task AssertSelectsAsync(
        Fixture fixture, SelectCounter counter, int[] teacherIds, int assignmentSelects, int scopeSelects)
    {
        counter.Reset();
        int inserted = await fixture.Repository.AddSuggestionsAsync(
            teacherIds.Select(id => Suggestion(id, source: "batch")).ToArray());
        IReadOnlySet<int> inScope = await fixture.Repository.FindSuggestionTeachersInScopeAsync(
            teacherIds, Year, Cycle);

        Assert.Equal(teacherIds.Length, inserted);
        Assert.Equal(teacherIds.Length, inScope.Count);
        Assert.True(
            counter.AssignmentSelects.Count == assignmentSelects,
            string.Join(Environment.NewLine, counter.AssignmentSelects));
        Assert.True(
            counter.ScopeSelects.Count == scopeSelects,
            string.Join(Environment.NewLine, counter.ScopeSelects));
    }

    private static IEnumerable<TeacherTeachingAssignment> Combinations(int teacherId)
    {
        string?[] levels = [null, Level];
        string?[] sections = [null, SectionCode];
        string?[] subjects = [null, Subject];
        foreach (string? level in levels)
        {
            foreach (string? section in sections)
            {
                foreach (string? subject in subjects)
                {
                    yield return Suggestion(teacherId, level, section, subject, "first-source");
                }
            }
        }
    }

    private static TeacherTeachingAssignment Copy(TeacherTeachingAssignment source, string label) => new()
    {
        TeacherId = source.TeacherId,
        SchoolYear = source.SchoolYear,
        CycleCode = source.CycleCode,
        LevelCode = source.LevelCode,
        Section = source.Section,
        SubjectCode = source.SubjectCode,
        Source = label,
    };

    private static TeacherTeachingAssignment Suggestion(
        int teacherId,
        string? level = null,
        string? section = null,
        string? subject = null,
        string source = "batch",
        string? year = null,
        string? cycle = null,
        string? confidence = null,
        string? decisionSource = null,
        int? decidedBy = null,
        string? decidedAt = null,
        bool active = true) => new()
    {
        TeacherId = teacherId,
        SchoolYear = year ?? Year,
        CycleCode = cycle ?? Cycle,
        LevelCode = level,
        Section = section,
        SubjectCode = subject,
        SubjectLabel = subject,
        Source = source,
        DecisionSource = decisionSource ?? AssignmentDecisionSource.ImportSuggestion,
        DecidedByUserId = decidedBy,
        DecidedAt = decidedAt,
        Confidence = confidence ?? AssignmentConfidence.ReviewRequired,
        IsActive = active,
    };

    private static void Add(DbCommand command, string name, object value)
    {
        DbParameter parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private Fixture(string path, IDbContextFactory<Pencil2DbContext> factory, SelectCounter? counter)
        {
            Path = path;
            Factory = factory;
            Counter = counter;
            Scope = new AmbientDbScope(factory);
            Unit = new EfUnitOfWork(Scope);
            Repository = new EfAssignmentReviewRepository(factory, Scope);
        }

        public string Path { get; }

        public IDbContextFactory<Pencil2DbContext> Factory { get; }

        public SelectCounter? Counter { get; }

        public AmbientDbScope Scope { get; }

        public EfUnitOfWork Unit { get; }

        public EfAssignmentReviewRepository Repository { get; }

        public static async Task<Fixture> CreateAsync(
            DbCommandInterceptor? interceptor = null, bool countCommands = false)
        {
            string path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(), "pencil2-assignment-batch-" + Guid.NewGuid().ToString("N") + ".db");
            SelectCounter? counter = countCommands ? new SelectCounter() : null;
            var interceptors = new List<IInterceptor>();
            if (counter is not null)
            {
                interceptors.Add(counter);
            }

            if (interceptor is not null)
            {
                interceptors.Add(interceptor);
            }

            DbContextOptions<Pencil2DbContext> options = new DbContextOptionsBuilder<Pencil2DbContext>()
                .UseSqlite(SqliteConnectionFactory.BuildConnectionString(path))
                .AddInterceptors(new SqlitePragmaInterceptor(() => null, encryptionEnabled: false))
                .AddInterceptors(interceptors.ToArray())
                .Options;
            var factory = new ContextFactory(options);
            var fixture = new Fixture(path, factory, counter);
            try
            {
                await using Pencil2DbContext db = factory.CreateDbContext();
                await db.Database.EnsureCreatedAsync();
                await db.Database.ExecuteSqlRawAsync(UniqueIndexSql);
                db.Set<Cycle>().AddRange(
                    new Cycle { Code = Cycle, LabelAr = "إعدادي", SortOrder = 1 },
                    new Cycle { Code = OtherCycle, LabelAr = "تأهيلي", SortOrder = 2 });
                db.Set<EducationLevel>().AddRange(
                    new EducationLevel { LevelCode = Level, CycleCode = Cycle, LabelAr = "أولى" },
                    new EducationLevel { LevelCode = Level, CycleCode = OtherCycle, LabelAr = "أولى" });
                db.Set<EducationSubject>().Add(new EducationSubject { SubjectCode = Subject, LabelAr = "رياضيات" });
                db.Set<Section>().Add(SectionRow(SectionCode, Cycle));
                await db.SaveChangesAsync();
                return fixture;
            }
            catch
            {
                await fixture.DisposeAsync();
                throw;
            }
        }

        public async Task<int> SeedTeacherAsync(
            string name,
            bool activeTeacher = true,
            bool archived = false,
            bool affiliate = true,
            bool affiliationActive = true,
            string? affiliationCycle = null,
            string? schoolYear = null,
            bool deleted = false)
        {
            await using Pencil2DbContext db = Factory.CreateDbContext();
            string year = schoolYear ?? Year;
            var teacher = new Teacher
            {
                FullName = name,
                SchoolYear = year,
                Active = activeTeacher,
                ArchivedAt = archived ? new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) : null,
                DeletedAt = deleted ? new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc) : null,
            };
            db.Teachers.Add(teacher);
            await db.SaveChangesAsync();
            if (affiliate)
            {
                db.TeacherCycleAffiliations.Add(new TeacherCycleAffiliation
                {
                    TeacherId = teacher.Id,
                    SchoolYear = year,
                    CycleCode = affiliationCycle ?? Cycle,
                    Source = AffiliationSource.Manual,
                    IsActive = affiliationActive,
                });
                await db.SaveChangesAsync();
            }

            return teacher.Id;
        }

        public async Task<int[]> SeedTeachersAsync(int count)
        {
            var ids = new List<int>(count);
            for (int offset = 0; offset < count; offset += 100)
            {
                int batch = Math.Min(100, count - offset);
                await using Pencil2DbContext db = Factory.CreateDbContext();
                var teachers = new List<Teacher>(batch);
                for (int index = 0; index < batch; index++)
                {
                    teachers.Add(new Teacher
                    {
                        FullName = "دفعة " + (offset + index).ToString(System.Globalization.CultureInfo.InvariantCulture),
                        SchoolYear = Year,
                        Active = true,
                    });
                }

                db.Teachers.AddRange(teachers);
                await db.SaveChangesAsync();
                foreach (Teacher teacher in teachers)
                {
                    db.TeacherCycleAffiliations.Add(new TeacherCycleAffiliation
                    {
                        TeacherId = teacher.Id,
                        SchoolYear = Year,
                        CycleCode = Cycle,
                        Source = AffiliationSource.Manual,
                        IsActive = true,
                    });
                    ids.Add(teacher.Id);
                }

                await db.SaveChangesAsync();
            }

            return ids.ToArray();
        }

        public async Task SeedSectionsAsync(params string[] codes)
        {
            await using Pencil2DbContext db = Factory.CreateDbContext();
            foreach (string code in codes)
            {
                db.Set<Section>().Add(SectionRow(code, Cycle));
            }

            await db.SaveChangesAsync();
        }

        public async Task MarkDecisionAsync(
            int teacherId, string? section, string confidence, string decisionSource, int decidedBy, string decidedAt)
        {
            await using Pencil2DbContext db = Factory.CreateDbContext();
            TeacherTeachingAssignment row = await db.Set<TeacherTeachingAssignment>().SingleAsync(item =>
                item.TeacherId == teacherId && item.Section == section && item.SchoolYear == Year);
            row.Confidence = confidence;
            row.DecisionSource = decisionSource;
            row.DecidedByUserId = decidedBy;
            row.DecidedAt = decidedAt;
            row.IsActive = true;
            await db.SaveChangesAsync();
        }

        public async Task SaveDirectAsync(TeacherTeachingAssignment assignment)
        {
            await using Pencil2DbContext db = Factory.CreateDbContext();
            db.Set<TeacherTeachingAssignment>().Add(assignment);
            await db.SaveChangesAsync();
        }

        public async Task InsertWithoutForeignKeyAsync(
            int teacherId, string schoolYear, string cycleCode, string source)
        {
            await using Pencil2DbContext db = Factory.CreateDbContext();
            await db.Database.OpenConnectionAsync();
            DbConnection connection = db.Database.GetDbConnection();
            await using DbCommand pragma = connection.CreateCommand();
            pragma.CommandText = "PRAGMA foreign_keys = OFF;";
            await pragma.ExecuteNonQueryAsync();
            await using DbCommand insert = connection.CreateCommand();
            insert.CommandText =
                """
                INSERT INTO "teacher_teaching_assignments"
                    ("teacher_id", "school_year", "cycle_code", "source", "decision_source", "confidence", "is_active")
                VALUES (@teacher, @year, @cycle, @source, 'import_suggestion', 'confirmed', 1);
                """;
            Add(insert, "@teacher", teacherId);
            Add(insert, "@year", schoolYear);
            Add(insert, "@cycle", cycleCode);
            Add(insert, "@source", source);
            await insert.ExecuteNonQueryAsync();
        }

        public async Task<int> CountAssignmentsAsync(int teacherId)
        {
            await using Pencil2DbContext db = Factory.CreateDbContext();
            return await db.Set<TeacherTeachingAssignment>().CountAsync(row => row.TeacherId == teacherId);
        }

        public async Task<TeacherTeachingAssignment> FindAsync(
            int teacherId, string? level, string? section, string? subject, string? schoolYear = null)
        {
            string year = schoolYear ?? Year;
            await using Pencil2DbContext db = Factory.CreateDbContext();
            return await db.Set<TeacherTeachingAssignment>().SingleAsync(row =>
                row.TeacherId == teacherId
                && row.SchoolYear == year
                && row.LevelCode == level
                && row.Section == section
                && row.SubjectCode == subject);
        }

        public async ValueTask DisposeAsync()
        {
            TestDb.ClearPool(Path);
            foreach (string suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
            {
                string candidate = Path + suffix;
                if (File.Exists(candidate))
                {
                    File.Delete(candidate);
                }
            }

            await Task.CompletedTask;
        }

        private static Section SectionRow(string code, string cycle) => new()
        {
            SectionCode = code,
            RawName = code,
            NormalizedName = code.Trim(),
            CycleCode = cycle,
            SchoolYear = Year,
            LevelCode = Level,
            IsActive = true,
        };

        private sealed class ContextFactory(DbContextOptions<Pencil2DbContext> options) : IDbContextFactory<Pencil2DbContext>
        {
            public Pencil2DbContext CreateDbContext() => new(options);
        }
    }

    private sealed class SelectCounter : DbCommandInterceptor
    {
        public List<string> AssignmentSelects { get; } = [];

        public List<string> ScopeSelects { get; } = [];

        public void Reset()
        {
            AssignmentSelects.Clear();
            ScopeSelects.Clear();
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Note(command);
            return base.ReaderExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Note(command);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        private void Note(DbCommand command)
        {
            string text = command.CommandText.TrimStart();
            if (!text.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (text.Contains("teacher_teaching_assignments", StringComparison.OrdinalIgnoreCase))
            {
                AssignmentSelects.Add(text);
            }
            else if (text.Contains("teacher_cycle_affiliations", StringComparison.OrdinalIgnoreCase))
            {
                ScopeSelects.Add(text);
            }
        }
    }
}
