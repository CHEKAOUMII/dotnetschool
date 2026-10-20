// Step 3 (Enforcement): FK-matrix tests. Every matrix FK is exercised against a
// scratch model (production Step 2a base + Step 3 FK configs + throwaway
// teacher-row scaffolding for the unmapped teachers table) with PRAGMA
// foreign_key_check expecting empty; Restrict, UNIQUE scopes, CHECKs, NOT NULL,
// index registration, cycle-in-WHERE, level derivation, and the level write
// freeze are covered in the same file.

using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pencil2.Application.Students;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Identity;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;
using CycleProfile = Pencil2.Domain.Lookups.CycleProfile;
using CycleProfileAssignment = Pencil2.Domain.Lookups.CycleProfileAssignment;
using InfraLookups = Pencil2.Infrastructure.Data.Lookups;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class FkMatrixTests
{
    private const string Year = "2025/2026";
    private const string TestCycle = "C";
    private const string OtherCycle = "Q";

    // --- Scratch model: production Step 3 configs plus test-only scaffolding
    // for the legacy [exists] matrix rows (teachers / rule-sets / profiles).
    // Scaffolding is NOT production scope; the parent may promote it (MERGE file).

    private sealed class LookupMatrixTestContext : DbContext
    {
        public LookupMatrixTestContext(DbContextOptions<LookupMatrixTestContext> options)
            : base(options)
        {
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.ApplyConfiguration(new InfraLookups.CycleEntityConfiguration());
            modelBuilder.ApplyConfiguration(new InfraLookups.EducationLevelEntityConfiguration());
            modelBuilder.ApplyConfiguration(new InfraLookups.EducationSubjectEntityConfiguration());
            modelBuilder.ApplyConfiguration(new InfraLookups.StreamMasterEntityConfiguration());
            modelBuilder.ApplyConfiguration(new StudentEntityConfiguration());
            modelBuilder.ApplyConfiguration(new StudentLookupForeignKeyConfiguration());
            modelBuilder.ApplyConfiguration(new GradeLookupConfiguration());
            modelBuilder.ApplyConfiguration(new TeacherAssignmentLookupConfiguration());
            modelBuilder.ApplyConfiguration(new TeacherAffiliationLookupConfiguration());
            modelBuilder.ApplyConfiguration(new InfraLookups.RuleSetEntityConfiguration());
            modelBuilder.ApplyConfiguration(new InfraLookups.CoefficientRuleEntityConfiguration());
            modelBuilder.ApplyConfiguration(new CoefficientRuleLookupConfiguration());
            modelBuilder.ApplyConfiguration(new InfraLookups.ExamCountRuleEntityConfiguration());
            modelBuilder.ApplyConfiguration(new ExamCountRuleLookupConfiguration());
            modelBuilder.ApplyConfiguration(new InfraLookups.SubjectWeightRuleEntityConfiguration());
            modelBuilder.ApplyConfiguration(new SubjectWeightRuleLookupConfiguration());
            modelBuilder.ApplyConfiguration(new InfraLookups.SectionEntityConfiguration());
            modelBuilder.ApplyConfiguration(new SectionLookupConfiguration());
            modelBuilder.ApplyConfiguration(new InfraLookups.LevelAliasEntityConfiguration());
            modelBuilder.ApplyConfiguration(new LevelAliasLookupConfiguration());
            modelBuilder.ApplyConfiguration(new InfraLookups.SubjectAliasEntityConfiguration());
            modelBuilder.ApplyConfiguration(new SubjectAliasLookupConfiguration());
            modelBuilder.ApplyConfiguration(new InfraLookups.SectionAliasEntityConfiguration());
            modelBuilder.ApplyConfiguration(new InfraLookups.TeacherAliasEntityConfiguration());
            modelBuilder.ApplyConfiguration(new InfraLookups.CycleProfileEntityConfiguration());
            modelBuilder.ApplyConfiguration(new InfraLookups.CycleProfileAssignmentEntityConfiguration());
            modelBuilder.ApplyConfiguration(new CycleProfileAssignmentLookupConfiguration());
            modelBuilder.ApplyConfiguration(new UserAccountConfiguration());
            modelBuilder.ApplyConfiguration(new UserCycleAccessConfiguration());
            modelBuilder.ApplyConfiguration(new UserCycleAccessLookupConfiguration());
            modelBuilder.ApplyConfiguration(new TeacherScaffoldingConfiguration());
            modelBuilder.ApplyConfiguration(new TeacherAssignmentTeacherScaffoldingConfiguration());
            modelBuilder.ApplyConfiguration(new TeacherAffiliationTeacherScaffoldingConfiguration());
            modelBuilder.ApplyConfiguration(new TeacherAliasScaffoldingConfiguration());
            modelBuilder.ApplyRestrictDeleteBehavior();
        }
    }

    private sealed class TeacherScaffoldingConfiguration : IEntityTypeConfiguration<Teacher>
    {
        public void Configure(EntityTypeBuilder<Teacher> builder)
        {
            builder.ToTable("teachers");
            builder.HasKey(e => e.Id);
            builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
            builder.Property(e => e.SchoolYear).HasColumnName("school_year").IsRequired();
            builder.Property(e => e.FullName).HasColumnName("full_name").IsRequired();
        }
    }

    private sealed class TeacherAssignmentTeacherScaffoldingConfiguration
        : IEntityTypeConfiguration<TeacherTeachingAssignment>
    {
        public void Configure(EntityTypeBuilder<TeacherTeachingAssignment> builder)
        {
            builder.HasOne<Teacher>().WithMany()
                .HasForeignKey(e => e.TeacherId)
                .IsRequired()
                .OnDelete(DeleteBehavior.Restrict);
            builder.HasIndex(e => e.TeacherId);
        }
    }

    private sealed class TeacherAffiliationTeacherScaffoldingConfiguration
        : IEntityTypeConfiguration<TeacherCycleAffiliation>
    {
        public void Configure(EntityTypeBuilder<TeacherCycleAffiliation> builder)
        {
            builder.HasOne<Teacher>().WithMany()
                .HasForeignKey(e => e.TeacherId)
                .IsRequired()
                .OnDelete(DeleteBehavior.Restrict);
        }
    }

    private sealed class TeacherAliasScaffoldingConfiguration : IEntityTypeConfiguration<TeacherAlias>
    {
        public void Configure(EntityTypeBuilder<TeacherAlias> builder)
        {
            // Scratch-only: the teachers table is unmapped in production, so the
            // teacher_aliases -> teachers FK lives here until it is mapped.
            // (Base table mapping is the step-2a TeacherAliasEntityConfiguration.)
            builder.HasOne<Teacher>().WithMany()
                .HasForeignKey(e => e.TeacherId)
                .IsRequired()
                .OnDelete(DeleteBehavior.Restrict);
        }
    }

    private sealed class MatrixFixture : IAsyncDisposable
    {
        public LookupMatrixTestContext Context { get; }

        public SqliteConnection Connection { get; }

        private MatrixFixture(LookupMatrixTestContext context, SqliteConnection connection)
        {
            Context = context;
            Connection = connection;
        }

        public static MatrixFixture Create()
        {
            SqliteConnection connection = new("Data Source=:memory:");
            connection.Open();
            using (SqliteCommand pragma = connection.CreateCommand())
            {
                pragma.CommandText = "PRAGMA foreign_keys = ON;";
                pragma.ExecuteNonQuery();
            }

            DbContextOptions<LookupMatrixTestContext> options =
                new DbContextOptionsBuilder<LookupMatrixTestContext>()
                    .UseSqlite(connection)
                    .Options;
            LookupMatrixTestContext context = new(options);
            context.Database.EnsureCreated();
            return new MatrixFixture(context, connection);
        }

        public async Task AssertForeignKeyCheckEmptyAsync()
        {
            using SqliteCommand command = Connection.CreateCommand();
            command.CommandText = "PRAGMA foreign_key_check;";
            using SqliteDataReader reader = await command.ExecuteReaderAsync();
            Assert.False(await reader.ReadAsync());
        }

        public async ValueTask DisposeAsync()
        {
            await Context.DisposeAsync();
            await Connection.DisposeAsync();
        }
    }

    private static async Task SeedMatrixParentsAsync(LookupMatrixTestContext context)
    {
        context.Set<Cycle>().AddRange(
            new Cycle { Code = TestCycle, LabelAr = TestCycle, IsActive = true, SortOrder = 1 },
            new Cycle { Code = OtherCycle, LabelAr = OtherCycle, IsActive = true, SortOrder = 2 });
        context.Set<EducationLevel>().AddRange(
            new EducationLevel { LevelCode = "L1", CycleCode = TestCycle, LabelAr = "L1" },
            new EducationLevel { LevelCode = "*", CycleCode = TestCycle, LabelAr = "*", IsWildcard = true },
            new EducationLevel { LevelCode = "*", CycleCode = OtherCycle, LabelAr = "*", IsWildcard = true });
        context.Set<EducationSubject>().Add(
            new EducationSubject { SubjectCode = "MATH", LabelAr = "MATH" });
        context.Set<StreamMaster>().AddRange(
            new StreamMaster { CycleCode = TestCycle, StreamCode = "SCI", LabelAr = "SCI" },
            new StreamMaster { CycleCode = TestCycle, StreamCode = "*", LabelAr = "*", IsWildcard = true });
        context.Set<Section>().AddRange(
            new Section
            {
                SectionCode = "S1", RawName = "S1", NormalizedName = "S1",
                CycleCode = TestCycle, LevelCode = "L1", SchoolYear = Year,
            },
            new Section
            {
                SectionCode = "S2", RawName = "S2", NormalizedName = "S2",
                CycleCode = TestCycle, LevelCode = "L1", StreamCode = "SCI", SchoolYear = Year,
            });
        context.Set<Teacher>().Add(
            new Teacher { Id = 1, SchoolYear = Year, FullName = "T1" });
        context.Set<RuleSet>().Add(
            new RuleSet { Id = 1, SchoolYear = Year, Revision = 1 });
        context.Set<CycleProfile>().Add(
            new CycleProfile { CycleCode = TestCycle, ProfileVersion = "1", UsesCoefficients = true });
        context.Set<UserAccount>().Add(
            new UserAccount { Id = 1, Name = "u1", Role = "admin" });
        await context.SaveChangesAsync();
    }

    private static Student NewMatrixStudent(
        string code, string? section = "S1", string cycle = TestCycle, string year = Year)
    {
        return new Student
        {
            Code = code,
            FullName = "Eleve " + code,
            SchoolYear = year,
            CycleCode = cycle,
            Level = string.Empty,
            SchoolName = "S",
            Section = section,
        };
    }

    private static async Task AssertRejectsWithForeignKeyAsync<TChild>(TChild child)
        where TChild : class
    {
        await using MatrixFixture db = MatrixFixture.Create();
        await SeedMatrixParentsAsync(db.Context);
        db.Context.Set<TChild>().Add(child);
        DbUpdateException ex = await Assert.ThrowsAsync<DbUpdateException>(
            () => db.Context.SaveChangesAsync());
        Assert.Contains("FOREIGN KEY", ex.InnerException?.Message ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task AssertRejectsWithAsync<TChild>(TChild child, string fragment)
        where TChild : class
    {
        await using MatrixFixture db = MatrixFixture.Create();
        await SeedMatrixParentsAsync(db.Context);
        db.Context.Set<TChild>().Add(child);
        DbUpdateException ex = await Assert.ThrowsAsync<DbUpdateException>(
            () => db.Context.SaveChangesAsync());
        Assert.Contains(fragment, ex.InnerException?.Message ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    private static IModel ScratchModel()
    {
        DbContextOptions<LookupMatrixTestContext> options =
            new DbContextOptionsBuilder<LookupMatrixTestContext>()
                .UseSqlite("Data Source=:memory:")
                .Options;
        using LookupMatrixTestContext context = new(options);
        return context.Model;
    }

    private static IModel ProductionModel()
    {
        DbContextOptions<Pencil2DbContext> options =
            new DbContextOptionsBuilder<Pencil2DbContext>()
                .UseSqlite("Data Source=:memory:")
                .Options;
        using Pencil2DbContext context = new(options);
        return context.Model;
    }

    private static void AssertAlternateKey<TEntity>(IModel model, params string[] propertyNames)
        where TEntity : class
    {
        IEntityType? entityType = model.FindEntityType(typeof(TEntity));
        Assert.NotNull(entityType);
        Assert.Contains(
            entityType.GetKeys().Where(k => !k.IsPrimaryKey()),
            key => key.Properties.Select(p => p.Name).SequenceEqual(propertyNames));
    }

    private static void AssertPrimaryKey<TEntity>(IModel model, params string[] propertyNames)
        where TEntity : class
    {
        IEntityType? entityType = model.FindEntityType(typeof(TEntity));
        Assert.NotNull(entityType);
        Assert.NotNull(entityType.FindPrimaryKey());
        Assert.True(entityType.FindPrimaryKey()!.Properties.Select(p => p.Name).SequenceEqual(propertyNames));
    }

    private static void AssertIndex<TEntity>(IModel model, params string[] propertyNames)
        where TEntity : class
    {
        IEntityType? entityType = model.FindEntityType(typeof(TEntity));
        Assert.NotNull(entityType);
        Assert.Contains(
            entityType.GetIndexes(),
            index => index.Properties.Select(p => p.Name).SequenceEqual(propertyNames));
    }

    private static void AssertUniqueIndex<TEntity>(IModel model, params string[] propertyNames)
        where TEntity : class
    {
        IEntityType? entityType = model.FindEntityType(typeof(TEntity));
        Assert.NotNull(entityType);
        Assert.Contains(
            entityType.GetIndexes().Where(i => i.IsUnique),
            index => index.Properties.Select(p => p.Name).SequenceEqual(propertyNames));
    }

    [Fact]
    public void ScratchModelDefinesNaturalPrimaryKeysAndSectionAlternateKey()
    {
        // Post-merge: the four catalogs use natural PKs (which subsume alternate
        // keys — FKs target the PK); only surrogate-PK tables keep alternate keys.
        IModel model = ScratchModel();
        AssertPrimaryKey<Cycle>(model, nameof(Cycle.Code));
        AssertPrimaryKey<EducationLevel>(model, nameof(EducationLevel.LevelCode), nameof(EducationLevel.CycleCode));
        AssertPrimaryKey<EducationSubject>(model, nameof(EducationSubject.SubjectCode));
        AssertPrimaryKey<StreamMaster>(model, nameof(StreamMaster.CycleCode), nameof(StreamMaster.StreamCode));
        AssertAlternateKey<Section>(
            model, nameof(Section.SectionCode), nameof(Section.CycleCode), nameof(Section.SchoolYear));
        AssertAlternateKey<CycleProfile>(
            model, nameof(CycleProfile.CycleCode), nameof(CycleProfile.ProfileVersion));
    }

    [Fact]
    public void ScratchModelUsesRestrictOnEveryMatrixForeignKey()
    {
        IModel model = ScratchModel();
        List<IForeignKey> keys = model.GetEntityTypes().SelectMany(e => e.GetForeignKeys()).ToList();
        Assert.Equal(34, keys.Count);
        Assert.All(keys, key => Assert.Equal(DeleteBehavior.Restrict, key.DeleteBehavior));
    }

    [Fact]
    public void ScratchModelGivesSectionAliasesNoForeignKey()
    {
        IEntityType? entityType = ScratchModel().FindEntityType(typeof(SectionAlias));
        Assert.NotNull(entityType);
        Assert.Empty(entityType.GetForeignKeys());
    }

    [Fact]
    public void ScratchModelGivesGradesNoSectionLevelForeignKey()
    {
        IEntityType? entityType = ScratchModel().FindEntityType(typeof(GradeRecord));
        Assert.NotNull(entityType);
        Assert.DoesNotContain(
            entityType.GetForeignKeys(),
            key => key.PrincipalEntityType.ClrType == typeof(Section));
        Assert.Null(typeof(GradeRecord).GetProperty("Level"));
    }

    [Fact]
    public void ProductionModelRegistersStep3CompositeIndexes()
    {
        IModel model = ProductionModel();
        AssertIndex<Student>(model, nameof(Student.SchoolYear), nameof(Student.CycleCode), nameof(Student.Section));
        AssertIndex<Student>(model, nameof(Student.SchoolYear), nameof(Student.CycleCode), nameof(Student.Status));
        AssertIndex<Absence>(model, nameof(Absence.SchoolYear), nameof(Absence.StudentCode));
        AssertIndex<CorrespondenceLetter>(
            model, nameof(CorrespondenceLetter.SchoolYear), nameof(CorrespondenceLetter.StudentCode));
    }

    [Fact]
    public void ProductionModelHasNoSchoolYearMasterTable()
    {
        IModel model = ProductionModel();
        Assert.DoesNotContain(model.GetEntityTypes(), e => e.GetTableName() == "school_years");
    }

    [Fact]
    public void SchoolYearWriteTimeNormalizationRejectsBadFormats()
    {
        Assert.Equal("2025/2026", StudentValidation.RequireSchoolYear("2025/2026"));
        StudentValidationException ex = Assert.Throws<StudentValidationException>(
            () => StudentValidation.RequireSchoolYear("2025-2026"));
        Assert.Equal("INVALID_SCHOOL_YEAR", ex.Code);
    }

    [Fact]
    public async Task FullMatrixSeedSavesAndForeignKeyCheckIsEmpty()
    {
        await using MatrixFixture db = MatrixFixture.Create();
        await SeedMatrixParentsAsync(db.Context);
        db.Context.Set<Student>().Add(NewMatrixStudent("M1"));
        db.Context.Set<Student>().Add(NewMatrixStudent("M2", section: null));
        db.Context.Set<GradeRecord>().Add(new GradeRecord
        {
            SchoolYear = Year, CycleCode = TestCycle, StudentCode = "M1", Subject = "MATH", Grade = 15,
        });
        db.Context.Set<TeacherTeachingAssignment>().Add(new TeacherTeachingAssignment
        {
            TeacherId = 1, SchoolYear = Year, CycleCode = TestCycle,
            LevelCode = "L1", Section = "S1", SubjectCode = "MATH", Source = "seed",
        });
        db.Context.Set<TeacherCycleAffiliation>().Add(new TeacherCycleAffiliation
        {
            TeacherId = 1, SchoolYear = Year, CycleCode = TestCycle, Source = AffiliationSource.Manual,
        });
        db.Context.Set<CoefficientRule>().AddRange(
            new CoefficientRule
            {
                RuleSetId = 1, CycleCode = TestCycle, LevelCode = "L1", StreamCode = "SCI",
                SubjectCode = "MATH", Coefficient = 2, Source = RuleSource.Official,
            },
            new CoefficientRule
            {
                RuleSetId = 1, CycleCode = TestCycle, LevelCode = "*", StreamCode = "*",
                SubjectCode = "MATH", Coefficient = 1, Source = RuleSource.Custom,
            });
        db.Context.Set<ExamCountRule>().Add(new ExamCountRule
        {
            RuleSetId = 1, CycleCode = TestCycle, LevelCode = "L1", SubjectCode = "MATH", ExamCount = 2,
        });
        db.Context.Set<SubjectWeightRule>().Add(new SubjectWeightRule
        {
            RuleSetId = 1, CycleCode = TestCycle, SubjectCode = "MATH",
            ExamWeightBps = 6000, ActivityWeightBps = 4000,
        });
        db.Context.Set<LevelAlias>().Add(new LevelAlias
        {
            CycleCode = TestCycle, RawAlias = "raw", NormalizedAlias = "norm", LevelCode = "L1",
        });
        db.Context.Set<SubjectAlias>().Add(new SubjectAlias
        {
            CycleCode = TestCycle, RawAlias = "raw", NormalizedAlias = "norm", SubjectCode = "MATH",
        });
        db.Context.Set<SectionAlias>().Add(new SectionAlias
        {
            CycleCode = TestCycle, RawAlias = "raw", NormalizedAlias = "norm", SectionCode = "S1",
        });
        db.Context.Set<TeacherAlias>().Add(new TeacherAlias
        {
            TeacherId = 1, AliasName = "T One", AliasNormalized = "t one", SchoolYear = Year,
        });
        db.Context.Set<CycleProfileAssignment>().Add(new CycleProfileAssignment
        {
            SchoolYear = Year, CycleCode = TestCycle, ProfileVersion = "1", RuleSetId = 1,
        });
        db.Context.Set<UserCycleAccessRow>().Add(new UserCycleAccessRow { UserId = 1, CycleCode = TestCycle });
        await db.Context.SaveChangesAsync();
        await db.AssertForeignKeyCheckEmptyAsync();
    }

    [Fact]
    public async Task StudentsForeignKeysRejectDanglingReferences()
    {
        await AssertRejectsWithForeignKeyAsync(NewMatrixStudent("D1", section: "NOPE"));
        await AssertRejectsWithForeignKeyAsync(NewMatrixStudent("D2", section: null, cycle: "ZZZ"));
        await AssertRejectsWithForeignKeyAsync(NewMatrixStudent("D3", section: "S1", cycle: OtherCycle));
    }

    [Fact]
    public async Task GradesForeignKeysRejectDanglingReferences()
    {
        await AssertRejectsWithForeignKeyAsync(new GradeRecord
        {
            SchoolYear = Year, CycleCode = TestCycle, StudentCode = "M1", Subject = "NOPE",
        });
        await AssertRejectsWithForeignKeyAsync(new GradeRecord
        {
            SchoolYear = Year, CycleCode = "ZZZ", StudentCode = "M1", Subject = "MATH",
        });
    }

    [Fact]
    public async Task AssignmentsForeignKeysRejectDanglingReferences()
    {
        await AssertRejectsWithForeignKeyAsync(new TeacherTeachingAssignment
        {
            TeacherId = 1, SchoolYear = Year, CycleCode = TestCycle, LevelCode = "NOPE", Source = "t",
        });
        await AssertRejectsWithForeignKeyAsync(new TeacherTeachingAssignment
        {
            TeacherId = 1, SchoolYear = Year, CycleCode = TestCycle, SubjectCode = "NOPE", Source = "t",
        });
        await AssertRejectsWithForeignKeyAsync(new TeacherTeachingAssignment
        {
            TeacherId = 1, SchoolYear = Year, CycleCode = TestCycle, Section = "NOPE", Source = "t",
        });
        await AssertRejectsWithForeignKeyAsync(new TeacherTeachingAssignment
        {
            TeacherId = 1, SchoolYear = Year, CycleCode = "ZZZ", Source = "t",
        });
        await AssertRejectsWithForeignKeyAsync(new TeacherTeachingAssignment
        {
            TeacherId = 999, SchoolYear = Year, CycleCode = TestCycle, Source = "t",
        });
    }

    [Fact]
    public async Task AffiliationForeignKeysRejectDanglingReferences()
    {
        await AssertRejectsWithForeignKeyAsync(new TeacherCycleAffiliation
        {
            TeacherId = 1, SchoolYear = Year, CycleCode = "ZZZ",
        });
        await AssertRejectsWithForeignKeyAsync(new TeacherCycleAffiliation
        {
            TeacherId = 999, SchoolYear = Year, CycleCode = TestCycle,
        });
    }

    [Fact]
    public async Task CoefficientForeignKeysRejectDanglingReferences()
    {
        await AssertRejectsWithForeignKeyAsync(new CoefficientRule
        {
            RuleSetId = 1, CycleCode = TestCycle, LevelCode = "NOPE", StreamCode = "SCI",
            SubjectCode = "MATH", Coefficient = 1,
        });
        await AssertRejectsWithForeignKeyAsync(new CoefficientRule
        {
            RuleSetId = 1, CycleCode = TestCycle, LevelCode = "L1", StreamCode = "NOPE",
            SubjectCode = "MATH", Coefficient = 1,
        });
        await AssertRejectsWithForeignKeyAsync(new CoefficientRule
        {
            RuleSetId = 1, CycleCode = TestCycle, LevelCode = "L1", StreamCode = "SCI",
            SubjectCode = "NOPE", Coefficient = 1,
        });
        await AssertRejectsWithForeignKeyAsync(new CoefficientRule
        {
            RuleSetId = 1, CycleCode = "ZZZ", LevelCode = "L1", StreamCode = "SCI",
            SubjectCode = "MATH", Coefficient = 1,
        });
        await AssertRejectsWithForeignKeyAsync(new CoefficientRule
        {
            RuleSetId = 999, CycleCode = TestCycle, LevelCode = "L1", StreamCode = "SCI",
            SubjectCode = "MATH", Coefficient = 1,
        });
    }

    [Fact]
    public async Task ExamCountForeignKeysRejectDanglingReferences()
    {
        await AssertRejectsWithForeignKeyAsync(new ExamCountRule
        {
            RuleSetId = 1, CycleCode = TestCycle, LevelCode = "NOPE", SubjectCode = "MATH", ExamCount = 1,
        });
        await AssertRejectsWithForeignKeyAsync(new ExamCountRule
        {
            RuleSetId = 1, CycleCode = TestCycle, LevelCode = "L1", SubjectCode = "NOPE", ExamCount = 1,
        });
        await AssertRejectsWithForeignKeyAsync(new ExamCountRule
        {
            RuleSetId = 1, CycleCode = "ZZZ", LevelCode = "L1", SubjectCode = "MATH", ExamCount = 1,
        });
        await AssertRejectsWithForeignKeyAsync(new ExamCountRule
        {
            RuleSetId = 999, CycleCode = TestCycle, LevelCode = "L1", SubjectCode = "MATH", ExamCount = 1,
        });
    }

    [Fact]
    public async Task SubjectWeightForeignKeysRejectDanglingReferences()
    {
        await AssertRejectsWithForeignKeyAsync(new SubjectWeightRule
        {
            RuleSetId = 1, CycleCode = TestCycle, SubjectCode = "NOPE",
            ExamWeightBps = 6000, ActivityWeightBps = 4000,
        });
        await AssertRejectsWithForeignKeyAsync(new SubjectWeightRule
        {
            RuleSetId = 1, CycleCode = "ZZZ", SubjectCode = "MATH",
            ExamWeightBps = 6000, ActivityWeightBps = 4000,
        });
        await AssertRejectsWithForeignKeyAsync(new SubjectWeightRule
        {
            RuleSetId = 999, CycleCode = TestCycle, SubjectCode = "MATH",
            ExamWeightBps = 6000, ActivityWeightBps = 4000,
        });
    }

    [Fact]
    public async Task SectionsForeignKeysRejectDanglingReferences()
    {
        await AssertRejectsWithForeignKeyAsync(new Section
        {
            SectionCode = "SX", RawName = "SX", NormalizedName = "SX",
            CycleCode = TestCycle, LevelCode = "NOPE", SchoolYear = Year,
        });
        await AssertRejectsWithForeignKeyAsync(new Section
        {
            SectionCode = "SX", RawName = "SX", NormalizedName = "SX",
            CycleCode = TestCycle, LevelCode = "L1", StreamCode = "NOPE", SchoolYear = Year,
        });
        await AssertRejectsWithForeignKeyAsync(new Section
        {
            SectionCode = "SX", RawName = "SX", NormalizedName = "SX",
            CycleCode = "ZZZ", LevelCode = "L1", SchoolYear = Year,
        });
    }

    [Fact]
    public async Task AliasForeignKeysRejectDanglingReferences()
    {
        await AssertRejectsWithForeignKeyAsync(new LevelAlias
        {
            CycleCode = TestCycle, RawAlias = "r", NormalizedAlias = "n", LevelCode = "NOPE",
        });
        await AssertRejectsWithForeignKeyAsync(new SubjectAlias
        {
            CycleCode = TestCycle, RawAlias = "r", NormalizedAlias = "n", SubjectCode = "NOPE",
        });
        await AssertRejectsWithForeignKeyAsync(new SubjectAlias
        {
            CycleCode = "ZZZ", RawAlias = "r", NormalizedAlias = "n", SubjectCode = "MATH",
        });
        await AssertRejectsWithForeignKeyAsync(new TeacherAlias
        {
            TeacherId = 999, AliasName = "a", AliasNormalized = "a", SchoolYear = Year,
        });
    }

    [Fact]
    public async Task UserCycleAccessForeignKeysRejectDanglingReferences()
    {
        await AssertRejectsWithForeignKeyAsync(new UserCycleAccessRow { UserId = 1, CycleCode = "ZZZ" });
        await AssertRejectsWithForeignKeyAsync(new UserCycleAccessRow { UserId = 999, CycleCode = TestCycle });
    }

    [Fact]
    public async Task ProfileAssignmentForeignKeysRejectDanglingReferences()
    {
        await AssertRejectsWithForeignKeyAsync(new CycleProfileAssignment
        {
            SchoolYear = Year, CycleCode = TestCycle, ProfileVersion = "999", RuleSetId = 1,
        });
        await AssertRejectsWithForeignKeyAsync(new CycleProfileAssignment
        {
            SchoolYear = Year, CycleCode = TestCycle, ProfileVersion = "1", RuleSetId = 999,
        });
    }

    [Fact]
    public async Task NonRuleReferrersRejectTheStarSentinel()
    {
        await AssertRejectsWithAsync(
            new Section
            {
                SectionCode = "SX", RawName = "SX", NormalizedName = "SX",
                CycleCode = TestCycle, LevelCode = "*", SchoolYear = Year,
            },
            "CHECK");
        await AssertRejectsWithAsync(
            new Section
            {
                SectionCode = "SX", RawName = "SX", NormalizedName = "SX",
                CycleCode = TestCycle, LevelCode = "L1", StreamCode = "*", SchoolYear = Year,
            },
            "CHECK");
        await AssertRejectsWithAsync(
            new TeacherTeachingAssignment
            {
                TeacherId = 1, SchoolYear = Year, CycleCode = TestCycle, LevelCode = "*", Source = "t",
            },
            "CHECK");
        await AssertRejectsWithAsync(
            new LevelAlias
            {
                CycleCode = TestCycle, RawAlias = "r", NormalizedAlias = "n", LevelCode = "*",
            },
            "CHECK");
    }

    [Fact]
    public async Task SectionsLevelCodeIsNotNull()
    {
        await AssertRejectsWithAsync(
            new Section
            {
                SectionCode = "SX", RawName = "SX", NormalizedName = "SX",
                CycleCode = TestCycle, LevelCode = null!, SchoolYear = Year,
            },
            "NOT NULL");
    }

    [Fact]
    public async Task SectionsNullStreamCodeIsAllowed()
    {
        await using MatrixFixture db = MatrixFixture.Create();
        await SeedMatrixParentsAsync(db.Context);
        db.Context.Set<Section>().Add(new Section
        {
            SectionCode = "SX", RawName = "SX", NormalizedName = "SX",
            CycleCode = TestCycle, LevelCode = "L1", StreamCode = null, SchoolYear = Year,
        });
        await db.Context.SaveChangesAsync();
        await db.AssertForeignKeyCheckEmptyAsync();
    }

    [Fact]
    public async Task NullLookupDimensionsSkipCompositeForeignKeys()
    {
        await using MatrixFixture db = MatrixFixture.Create();
        await SeedMatrixParentsAsync(db.Context);
        db.Context.Set<Student>().Add(NewMatrixStudent("N1", section: null));
        db.Context.Set<TeacherTeachingAssignment>().Add(new TeacherTeachingAssignment
        {
            TeacherId = 1, SchoolYear = Year, CycleCode = TestCycle, Source = "t",
        });
        await db.Context.SaveChangesAsync();
        await db.AssertForeignKeyCheckEmptyAsync();
    }

    [Fact]
    public async Task AliasUniqueScopesAreEnforced()
    {
        await using MatrixFixture db = MatrixFixture.Create();
        await SeedMatrixParentsAsync(db.Context);
        db.Context.Set<LevelAlias>().Add(new LevelAlias
        {
            CycleCode = TestCycle, RawAlias = "r", NormalizedAlias = "dup", LevelCode = "L1",
        });
        await db.Context.SaveChangesAsync();
        db.Context.Set<LevelAlias>().Add(new LevelAlias
        {
            CycleCode = TestCycle, RawAlias = "r2", NormalizedAlias = "dup", LevelCode = "L1",
        });
        DbUpdateException levelEx = await Assert.ThrowsAsync<DbUpdateException>(
            () => db.Context.SaveChangesAsync());
        Assert.Contains("UNIQUE", levelEx.InnerException?.Message ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        db.Context.ChangeTracker.Clear();

        db.Context.Set<SubjectAlias>().Add(new SubjectAlias
        {
            CycleCode = TestCycle, RawAlias = "r", NormalizedAlias = "shared", SubjectCode = "MATH",
        });
        // Same alias in another cycle is allowed under the per-cycle UNIQUE scope.
        db.Context.Set<SubjectAlias>().Add(new SubjectAlias
        {
            CycleCode = OtherCycle, RawAlias = "r", NormalizedAlias = "shared", SubjectCode = "MATH",
        });
        await db.Context.SaveChangesAsync();
        db.Context.Set<SubjectAlias>().Add(new SubjectAlias
        {
            CycleCode = TestCycle, RawAlias = "r2", NormalizedAlias = "shared", SubjectCode = "MATH",
        });
        DbUpdateException subjectEx = await Assert.ThrowsAsync<DbUpdateException>(
            () => db.Context.SaveChangesAsync());
        Assert.Contains("UNIQUE", subjectEx.InnerException?.Message ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        db.Context.ChangeTracker.Clear();

        db.Context.Set<SectionAlias>().Add(new SectionAlias
        {
            CycleCode = TestCycle, RawAlias = "r", NormalizedAlias = "dup", SectionCode = "S1",
        });
        await db.Context.SaveChangesAsync();
        db.Context.Set<SectionAlias>().Add(new SectionAlias
        {
            CycleCode = TestCycle, RawAlias = "r2", NormalizedAlias = "dup", SectionCode = "S2",
        });
        DbUpdateException sectionEx = await Assert.ThrowsAsync<DbUpdateException>(
            () => db.Context.SaveChangesAsync());
        Assert.Contains("UNIQUE", sectionEx.InnerException?.Message ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SectionsNaturalKeyIsUnique()
    {
        await using MatrixFixture db = MatrixFixture.Create();
        await SeedMatrixParentsAsync(db.Context);
        // Detach the seed: alternate keys are tracking identities, so without
        // this EF throws a client-side tracking conflict instead of reaching SQLite.
        db.Context.ChangeTracker.Clear();
        db.Context.Set<Section>().Add(new Section
        {
            SectionCode = "S1", RawName = "dup", NormalizedName = "dup",
            CycleCode = TestCycle, LevelCode = "L1", SchoolYear = Year,
        });
        DbUpdateException ex = await Assert.ThrowsAsync<DbUpdateException>(
            () => db.Context.SaveChangesAsync());
        Assert.Contains("UNIQUE", ex.InnerException?.Message ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DeletingAReferencedParentIsRestricted()
    {
        await using MatrixFixture db = MatrixFixture.Create();
        await SeedMatrixParentsAsync(db.Context);
        db.Context.Set<Student>().Add(NewMatrixStudent("R1"));
        await db.Context.SaveChangesAsync();
        // Detach everything: EF's cascade fixer throws InvalidOperationException
        // on tracked dependents of identifying FKs before SQL runs; clearing
        // isolates the database-level Restrict enforcement under test.
        db.Context.ChangeTracker.Clear();
        Cycle? cycle = await db.Context.Set<Cycle>().SingleAsync(c => c.Code == TestCycle);
        db.Context.Set<Cycle>().Remove(cycle);
        DbUpdateException ex = await Assert.ThrowsAsync<DbUpdateException>(
            () => db.Context.SaveChangesAsync());
        Assert.Contains("FOREIGN KEY", ex.InnerException?.Message ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AggregateParityCountsMatchAcrossQueryShapes()
    {
        await using MatrixFixture db = MatrixFixture.Create();
        await SeedMatrixParentsAsync(db.Context);
        db.Context.Set<Student>().AddRange(
            NewMatrixStudent("P1", section: "S1"),
            NewMatrixStudent("P2", section: "S1"),
            NewMatrixStudent("P3", section: "S2"));
        await db.Context.SaveChangesAsync();

        var efCounts = await db.Context.Set<Student>()
            .GroupBy(s => new { s.SchoolYear, s.CycleCode, s.Section })
            .Select(g => new { g.Key.SchoolYear, g.Key.CycleCode, g.Key.Section, Count = g.Count() })
            .OrderBy(r => r.Section)
            .ToListAsync();

        var sqlCounts = new List<(string Year, string Cycle, string? Section, long Count)>();
        using (SqliteCommand command = db.Connection.CreateCommand())
        {
            command.CommandText = """
                SELECT school_year, cycle_code, section, COUNT(*)
                FROM students GROUP BY school_year, cycle_code, section ORDER BY section;
                """;
            using SqliteDataReader reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                sqlCounts.Add((reader.GetString(0), reader.GetString(1),
                    await reader.IsDBNullAsync(2) ? null : reader.GetString(2), reader.GetInt64(3)));
            }
        }

        Assert.Equal(2, efCounts.Count);
        Assert.Equal(sqlCounts.Count, efCounts.Count);
        for (int i = 0; i < efCounts.Count; i++)
        {
            Assert.Equal(sqlCounts[i].Year, efCounts[i].SchoolYear);
            Assert.Equal(sqlCounts[i].Cycle, efCounts[i].CycleCode);
            Assert.Equal(sqlCounts[i].Section, efCounts[i].Section);
            Assert.Equal(sqlCounts[i].Count, efCounts[i].Count);
        }

        Assert.Equal(2, efCounts.Single(r => r.Section == "S1").Count);
        Assert.Equal(1, efCounts.Single(r => r.Section == "S2").Count);
    }

    private sealed class SqlCaptureInterceptor : DbCommandInterceptor
    {
        public List<string> Commands { get; } = new();

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Commands.Add(command.CommandText);
            return base.ReaderExecuting(command, eventData, result);
        }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Commands.Add(command.CommandText);
            return await base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private sealed class CaptureContextFactory : IDbContextFactory<Pencil2DbContext>
    {
        private readonly DbContextOptions<Pencil2DbContext> _options;

        public CaptureContextFactory(DbContextOptions<Pencil2DbContext> options) => _options = options;

        public Pencil2DbContext CreateDbContext() => new(_options);
    }

    private sealed class RepositoryFixture : IAsyncDisposable
    {
        public EfStudentRepository Repository { get; }

        public SqlCaptureInterceptor Capture { get; }

        private readonly SqliteConnection _connection;

        private RepositoryFixture(
            EfStudentRepository repository, SqliteConnection connection, SqlCaptureInterceptor capture)
        {
            Repository = repository;
            _connection = connection;
            Capture = capture;
        }

        public static async Task<RepositoryFixture> CreateAsync()
        {
            SqliteConnection connection = new("Data Source=:memory:");
            connection.Open();
            SqlCaptureInterceptor capture = new();
            DbContextOptions<Pencil2DbContext> options =
                new DbContextOptionsBuilder<Pencil2DbContext>()
                    .UseSqlite(connection)
                    .AddInterceptors(capture)
                    .Options;
            using (Pencil2DbContext context = new(options))
            {
                await context.Database.EnsureCreatedAsync();
                // Production-model FK parents for the seeded student (C1/S1).
                context.Cycles.Add(new Cycle { Code = TestCycle, LabelAr = TestCycle });
                context.EducationLevels.Add(
                    new EducationLevel { LevelCode = "L1", CycleCode = TestCycle, LabelAr = "L1" });
                context.Sections.AddRange(
                    new Section
                    {
                        SectionCode = "S1", RawName = "S1", NormalizedName = "S1",
                        CycleCode = TestCycle, LevelCode = "L1", SchoolYear = Year,
                    },
                    new Section
                    {
                        SectionCode = "S2", RawName = "S2", NormalizedName = "S2",
                        CycleCode = TestCycle, LevelCode = "L1", SchoolYear = Year,
                    });
                await context.SaveChangesAsync();
            }

            return new RepositoryFixture(
                new EfStudentRepository(new CaptureContextFactory(options)), connection, capture);
        }

        public void ClearCapture() => Capture.Commands.Clear();

        public async ValueTask DisposeAsync() => await _connection.DisposeAsync();
    }

    private static async Task<RepositoryFixture> SeedRepositoryAsync()
    {
        RepositoryFixture db = await RepositoryFixture.CreateAsync();
        await db.Repository.InsertAsync(NewMatrixStudent("C1"));
        db.ClearCapture();
        return db;
    }

    private static void AssertOwnerLookupFiltersCycle(SqlCaptureInterceptor capture)
    {
        List<string> selects = capture.Commands
            .Where(c => c.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.NotEmpty(selects);
        Assert.Contains(
            selects,
            sql => sql.Contains("WHERE", StringComparison.OrdinalIgnoreCase)
                && sql.Contains("cycle_code", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task AddMovementOwnerLookupIncludesCycleInWhere()
    {
        await using RepositoryFixture db = await SeedRepositoryAsync();
        await db.Repository.AddMovementAsync(
            new StudentMovement
            {
                MovementType = MovementType.Internal,
                FromSection = "S1",
                ToSection = "S2",
                MovementDate = new DateOnly(2025, 10, 1),
                SchoolYear = Year,
                CycleCode = TestCycle,
            },
            "C1");
        AssertOwnerLookupFiltersCycle(db.Capture);
    }

    [Fact]
    public async Task AddMovementForeignCycleStillThrowsUnauthorized()
    {
        await using RepositoryFixture db = await SeedRepositoryAsync();
        StudentMovement movement = new()
        {
            MovementType = MovementType.Internal,
            ToSection = "S9",
            MovementDate = new DateOnly(2025, 10, 1),
            SchoolYear = Year,
            CycleCode = OtherCycle,
        };
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => db.Repository.AddMovementAsync(movement, "C1"));
    }

    [Fact]
    public async Task AddMovementUnknownCodeStillThrowsValidation()
    {
        await using RepositoryFixture db = await SeedRepositoryAsync();
        StudentMovement movement = new()
        {
            MovementType = MovementType.Internal,
            MovementDate = new DateOnly(2025, 10, 1),
            SchoolYear = Year,
            CycleCode = TestCycle,
        };
        await Assert.ThrowsAsync<StudentValidationException>(
            () => db.Repository.AddMovementAsync(movement, "UNKNOWN"));
    }

    [Fact]
    public async Task SetDocumentStatusOwnerLookupIncludesCycleInWhere()
    {
        await using RepositoryFixture db = await SeedRepositoryAsync();
        await db.Repository.SetDocumentStatusAsync("C1", Year, TestCycle, "cin", true);
        AssertOwnerLookupFiltersCycle(db.Capture);
    }

    [Fact]
    public async Task SetDocumentStatusForeignCycleStillThrowsUnauthorized()
    {
        await using RepositoryFixture db = await SeedRepositoryAsync();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => db.Repository.SetDocumentStatusAsync("C1", Year, OtherCycle, "cin", true));
    }

    [Fact]
    public async Task SetDocumentStatusUnknownCodeStillThrowsValidation()
    {
        await using RepositoryFixture db = await SeedRepositoryAsync();
        await Assert.ThrowsAsync<StudentValidationException>(
            () => db.Repository.SetDocumentStatusAsync("UNKNOWN", Year, TestCycle, "cin", true));
    }

    private static StudentDto NewListDto(long id, string? section, string level)
    {
        return new StudentDto(
            id, "M" + id, "Name " + id, null, null, string.Empty, null, section,
            level, string.Empty, Year, "active", "new", TestCycle);
    }

    [Fact]
    public void SectionLevelMapFromSectionsBuildsFirstWinsMap()
    {
        List<(string SectionCode, string LevelCode)> sections =
        [
            ("S1", "L1"),
            ("S2", "L2"),
            ("S1", "LATE"),
            ("  ", "L9"),
            ("S3", "  "),
        ];
        Dictionary<string, string> map = StudentListFiltering.SectionLevelMapFromSections(sections);
        Assert.Equal("L1", map["S1"]);
        Assert.Equal("L2", map["S2"]);
        Assert.False(map.ContainsKey("S3"));
        Assert.Equal(2, map.Count);
    }

    [Fact]
    public void ApplyPrefersSectionsDerivedOverOfficialLevel()
    {
        List<StudentDto> rows = [NewListDto(1, "S1", "STORED")];
        Dictionary<string, string> legacy = new(StringComparer.Ordinal) { ["S1"] = "LEGACY" };
        Dictionary<string, string> derived = new(StringComparer.Ordinal) { ["S1"] = "DERIVED" };
        IReadOnlyList<StudentDto> matched = StudentListFiltering.Apply(rows, "", "DERIVED", "", "", legacy, derived);
        Assert.Single(matched);
        Assert.Empty(StudentListFiltering.Apply(rows, "", "STORED", "", "", legacy, derived));
    }

    [Fact]
    public void ApplyFallsBackWhenSectionsDerivedIsMissing()
    {
        List<StudentDto> rows = [NewListDto(1, "S1", "STORED"), NewListDto(2, "S2", "")];
        Dictionary<string, string> legacy = new(StringComparer.Ordinal) { ["S2"] = "LEGACY" };
        IReadOnlyList<StudentDto> stored = StudentListFiltering.Apply(rows, "", "STORED", "", "", legacy, null);
        Assert.Equal([1], stored.Select(s => s.Id).ToList());
        IReadOnlyList<StudentDto> legacyMatched = StudentListFiltering.Apply(
            rows, "", "LEGACY", "", "", legacy, new Dictionary<string, string>(StringComparer.Ordinal));
        Assert.Equal([2], legacyMatched.Select(s => s.Id).ToList());
    }

    [Fact]
    public void DistinctLevelsUsesSectionsDerived()
    {
        List<StudentDto> rows = [NewListDto(1, "S1", "STORED")];
        Dictionary<string, string> derived = new(StringComparer.Ordinal) { ["S1"] = "DERIVED" };
        Assert.Equal(
            ["DERIVED"],
            StudentListFiltering.DistinctLevels(rows, new Dictionary<string, string>(StringComparer.Ordinal), derived)
                .ToList());
    }

    private sealed class StubSectionLevelProvider : ISectionLevelProvider
    {
        private readonly IReadOnlyDictionary<string, string> _levels;

        public StubSectionLevelProvider(IReadOnlyDictionary<string, string> levels) => _levels = levels;

        public Task<IReadOnlyDictionary<string, string>> GetLevelsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(_levels);
    }

    private sealed class CapturingStudentRepository : IStudentRepository
    {
        private readonly IReadOnlyList<Student> _rows;

        public CapturingStudentRepository(IReadOnlyList<Student>? rows = null)
        {
            _rows = rows ?? [];
        }

        public Student? Inserted { get; private set; }

        public IReadOnlyList<StudentBulkUpsert>? Upserted { get; private set; }

        public IReadOnlyDictionary<string, object?>? UpdatedFields { get; private set; }

        public Task<IReadOnlyList<Student>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(_rows);

        public Task<long> InsertAsync(Student student, CancellationToken ct = default)
        {
            Inserted = student;
            return Task.FromResult(1L);
        }

        public Task<BulkUpsertResult> UpsertBulkAsync(
            IReadOnlyList<StudentBulkUpsert> items, string cycleCode, CancellationToken ct = default)
        {
            Upserted = items;
            return Task.FromResult(new BulkUpsertResult(items.Count, []));
        }

        public Task<int> UpdateFieldsAsync(
            long id, string cycleCode, IReadOnlyDictionary<string, object?> fields,
            CancellationToken ct = default)
        {
            UpdatedFields = fields;
            return Task.FromResult(1);
        }

        public Task<(IReadOnlyList<Student> Rows, int Total)> ListPagedAsync(
            string schoolYear, string cycleCode, int pageSize, int offset, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<Student>> GetActiveCodesAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<Student?> GetByCodeAsync(
            string code, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<Student?> GetByIdAsync(long id, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<Student>> SearchAsync(
            string schoolYear, string cycleCode, string name, string className, string code,
            CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<int> SoftDeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<int> SoftDeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<StudentsByStatusResult> GetByStatusAsync(
            string schoolYear, string cycleCode, string status, string section, string searchTerm,
            CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<int> UpdateStatusBulkAsync(
            IReadOnlyList<(long StudentId, string Status)> items, string cycleCode,
            CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<CodeIndexEntry>> ListCodeIndexAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlySet<string>> ListCodesAnyCycleAsync(string schoolYear, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<StudentMovementRow>> ListMovementsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<MovementStats> GetMovementStatsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task AddMovementAsync(StudentMovement movement, string studentCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<StudentFileRow>> ListFilesByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task SetDocumentStatusAsync(
            string studentCode, string schoolYear, string cycleCode, string docKey, bool isPresent,
            CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<FilesBulkResult> UpsertFilesBulkAsync(
            IReadOnlyList<FileUpsertItem> items, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<int> CountTotalAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<(string? Gender, int Count)>> CountByGenderAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<(string? Section, int Count)>> CountBySectionAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<(string Section, string? Level)>> ListSectionLevelsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<string>> ListSchoolYearsAsync(CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    [Fact]
    public async Task ListServiceUsesSectionsProviderWhenAvailable()
    {
        List<Student> rows =
        [
            NewMatrixStudent("V1", section: "S1"),
            NewMatrixStudent("V2", section: "S2"),
        ];
        rows[0].Id = 1;
        rows[1].Id = 2;
        CapturingStudentRepository repo = new(rows);
        Dictionary<string, string> derived = new(StringComparer.Ordinal)
        {
            ["S1"] = "DERIVED1",
            ["S2"] = "DERIVED2",
        };
        StudentListQueryService service = new(repo, new StubSectionLevelProvider(derived));
        ActorContext actor = new(7, TestCycle, new HashSet<string> { "admin" });

        PagedResult<StudentDto> paged = await service.QueryAsync(
            new StudentListFilter(Level: "DERIVED2"), Year, actor);
        Assert.Equal([2], paged.Rows.Select(s => s.Id).ToList());

        StudentListFilterOptions options = await service.GetFilterOptionsAsync(Year, actor);
        Assert.Equal(["DERIVED1", "DERIVED2"], options.Levels.OrderBy(l => l, StringComparer.Ordinal).ToList());
    }

    [Fact]
    public async Task ListServiceWithoutProviderPreservesLegacyBehavior()
    {
        List<Student> rows = [NewMatrixStudent("V1", section: "S1")];
        rows[0].Id = 1;
        rows[0].Level = "STORED";
        StudentListQueryService service = new(new CapturingStudentRepository(rows));
        ActorContext actor = new(7, TestCycle, new HashSet<string> { "admin" });

        PagedResult<StudentDto> paged = await service.QueryAsync(
            new StudentListFilter(Level: "STORED"), Year, actor);
        Assert.Equal([1], paged.Rows.Select(s => s.Id).ToList());
    }

    [Fact]
    public void UpdatableFieldsExcludesLevel()
    {
        Assert.DoesNotContain("level", Student.UpdatableFields);
    }

    [Fact]
    public async Task UpdateAsyncIgnoresLevelField()
    {
        CapturingStudentRepository repo = new();
        StudentCommandService commands = new(repo);
        ActorContext actor = new(7, TestCycle, new HashSet<string> { "admin" });
        var (success, error, updated) = await commands.UpdateAsync(
            1,
            new Dictionary<string, object?> { ["level"] = "L9", ["full_name"] = "New Name" },
            actor);
        Assert.True(success);
        Assert.Null(error);
        Assert.Equal(1, updated);
        Assert.NotNull(repo.UpdatedFields);
        Assert.False(repo.UpdatedFields.ContainsKey("level"));
        Assert.Equal("New Name", repo.UpdatedFields["full_name"]);
    }

    [Fact]
    public async Task UpdateAsyncWithOnlyLevelReturnsNoValidFields()
    {
        CapturingStudentRepository repo = new();
        StudentCommandService commands = new(repo);
        ActorContext actor = new(7, TestCycle, new HashSet<string> { "admin" });
        var (success, error, updated) = await commands.UpdateAsync(
            1, new Dictionary<string, object?> { ["level"] = "L9" }, actor);
        Assert.False(success);
        Assert.Equal("No valid fields to update", error);
        Assert.Equal(0, updated);
        Assert.Null(repo.UpdatedFields);
    }

    [Fact]
    public async Task CreateAsyncIgnoresLevel()
    {
        CapturingStudentRepository repo = new();
        StudentCommandService commands = new(repo);
        ActorContext actor = new(7, TestCycle, new HashSet<string> { "admin" });
        await commands.CreateAsync(
            new CreateStudentRequest("M1", "Name", null, null, null, null, "S1", "L9", null, Year, null, null),
            actor);
        Assert.NotNull(repo.Inserted);
        Assert.Equal(string.Empty, repo.Inserted.Level);
    }

    [Fact]
    public async Task BulkUpsertAsyncIgnoresLevel()
    {
        CapturingStudentRepository repo = new();
        StudentCommandService commands = new(repo);
        ActorContext actor = new(7, TestCycle, new HashSet<string> { "admin" });
        await commands.BulkUpsertAsync(
        [
            new CreateStudentRequest("M1", "Name", null, null, null, null, "S1", "L9", null, Year, null, null),
        ],
            actor);
        Assert.NotNull(repo.Upserted);
        Assert.All(repo.Upserted, s => Assert.Equal(string.Empty, s.Student.Level));
    }
}
