using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Profile;
using Pencil2.Application.SettingsMin;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Identity;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Profile;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class EfOrientationRepositoryTests
{
    private const string Year = "2026/2027";
    private const string Collegial = CycleCodes.Collegial;
    private const string Qualifiant = CycleCodes.Qualifiant;
    private const string CurrentSchool = "الثانوية الإعدادية الأمل";

    [Fact]
    public async Task SaveChoicesApproveProtectReopenAndIsolateByCycle()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        await SeedBaselineAsync(db.Factory);

        var repo = new EfOrientationRepository(db.Factory, db.Scope);

        // 1. Load workspace for collegial: includes active collegial students with NoRequest, excludes qualifiant.
        OrientationRepositorySnapshot initial = await repo.LoadWorkspaceAsync(Year, Collegial);
        Assert.Equal(CurrentSchool, initial.CurrentSchoolName);
        Assert.Equal(2, initial.Cases.Count);
        Assert.All(initial.Cases, c => Assert.Equal(OrientationDecisionStatus.NoRequest, c.DecisionStatus));
        Assert.DoesNotContain(initial.Cases, c => c.StudentCode == "Q100");
        Assert.Contains(initial.StreamOptions, s => s.Code == "TCS");

        // 2. Save ranked choices for C100.
        OrientationOperationOutcome saved = await repo.SaveChoicesAsync(
            Year,
            Collegial,
            new SaveOrientationChoicesRequest(
                "C100",
                Year,
                "3APIC",
                [
                    new OrientationChoiceEntry(1, "TCS", "الثانوية التأهيلية ابن خلدون"),
                    new OrientationChoiceEntry(2, "TCLSH", CurrentSchool),
                ],
                Average: 14.75,
                RankNum: 3,
                Notes: "رغبات موثقة"),
            actorName: "counselor");

        Assert.True(saved.Ok);
        Assert.NotNull(saved.UpdatedCase);
        Assert.Equal(OrientationDecisionStatus.UnderReview, saved.UpdatedCase!.DecisionStatus);
        Assert.Equal("TCS", saved.UpdatedCase.Choice1);
        Assert.Equal("الثانوية التأهيلية ابن خلدون", saved.UpdatedCase.Choice1Institution);
        Assert.Equal("TCLSH", saved.UpdatedCase.Choice2);

        // 3. Approving with a different stream without deviation reason fails.
        OrientationOperationOutcome missingDeviation = await repo.ApproveDecisionAsync(
            Year,
            Collegial,
            new ApproveOrientationDecisionRequest(
                "C100",
                Year,
                "TCLSH",
                "الثانوية التأهيلية الفارابي",
                DeviationReason: null,
                Notes: null,
                ExpectedUpdatedAt: saved.UpdatedCase.UpdatedAt),
            actorUserId: 10,
            actorName: "principal",
            approvedAtUtc: new DateTime(2027, 6, 15, 10, 0, 0, DateTimeKind.Utc));

        Assert.False(missingDeviation.Ok);
        Assert.Equal(OrientationWorkflowErrorCodes.DeviationReasonRequired, missingDeviation.ErrorCode);

        // 4. Approving with deviation reason succeeds and does NOT create StudentMovement rows.
        OrientationOperationOutcome approved = await repo.ApproveDecisionAsync(
            Year,
            Collegial,
            new ApproveOrientationDecisionRequest(
                "C100",
                Year,
                "TCLSH",
                "الثانوية التأهيلية الفارابي",
                DeviationReason: "قرار مجلس التوجيه بناءً على المؤهلات",
                Notes: "تمت المصادقة",
                ExpectedUpdatedAt: saved.UpdatedCase.UpdatedAt),
            actorUserId: 10,
            actorName: "principal",
            approvedAtUtc: new DateTime(2027, 6, 15, 10, 0, 0, DateTimeKind.Utc));

        Assert.True(approved.Ok);
        Assert.Equal(OrientationDecisionStatus.Approved, approved.UpdatedCase!.DecisionStatus);
        Assert.True(approved.UpdatedCase.DiffersFromChoices);
        Assert.True(approved.UpdatedCase.IsTransferred);
        Assert.Equal("TCS", approved.UpdatedCase.Choice1);

        await using (Pencil2DbContext checkDb = db.Factory.CreateDbContext())
        {
            Assert.Equal(0, await checkDb.StudentMovements.CountAsync());
        }

        // 5. Approved decision is protected against SaveChoicesAsync, ApplyChoicesBatchAsync, and BulkUpsert.
        OrientationOperationOutcome blockedEdit = await repo.SaveChoicesAsync(
            Year,
            Collegial,
            new SaveOrientationChoicesRequest(
                "C100",
                Year,
                "3APIC",
                [new OrientationChoiceEntry(1, "TCS", CurrentSchool)]),
            actorName: "counselor");

        Assert.False(blockedEdit.Ok);
        Assert.Equal(OrientationWorkflowErrorCodes.ApprovedProtected, blockedEdit.ErrorCode);

        // Direct re-approval over an already-Approved decision is also blocked until ReopenDecisionAsync!
        OrientationOperationOutcome blockedReapprove = await repo.ApproveDecisionAsync(
            Year,
            Collegial,
            new ApproveOrientationDecisionRequest(
                "C100",
                Year,
                "TCS",
                CurrentSchool,
                ExpectedUpdatedAt: approved.UpdatedCase.UpdatedAt),
            actorUserId: 10,
            actorName: "principal",
            approvedAtUtc: new DateTime(2027, 6, 15, 11, 0, 0, DateTimeKind.Utc));

        Assert.False(blockedReapprove.Ok);
        Assert.Equal(OrientationWorkflowErrorCodes.ApprovedProtected, blockedReapprove.ErrorCode);

        OrientationBatchApplyResult batchResult = await repo.ApplyChoicesBatchAsync(
            Year,
            Collegial,
            [
                new OrientationChoiceImportRow(
                    1, "C100", Year, "3APIC",
                    [new OrientationChoiceEntry(1, "TCS", CurrentSchool)]),
                new OrientationChoiceImportRow(
                    2, "C101", Year, "3APIC",
                    [new OrientationChoiceEntry(1, "TCS", "الثانوية التأهيلية ابن خلدون")]),
            ],
            actorName: "importer");

        Assert.Equal(1, batchResult.InsertedCount);
        Assert.Equal(1, batchResult.ProtectedApprovedSkippedCount);

        // 6. Foreign-cycle student is refused when operating in collegial cycle.
        OrientationOperationOutcome foreignCycle = await repo.SaveChoicesAsync(
            Year,
            Collegial,
            new SaveOrientationChoicesRequest(
                "Q100",
                Year,
                "TC",
                [new OrientationChoiceEntry(1, "1BACSM", CurrentSchool)]),
            actorName: "counselor");

        Assert.False(foreignCycle.Ok);
        Assert.Equal(OrientationWorkflowErrorCodes.ForeignCycle, foreignCycle.ErrorCode);

        // 7. Reopen approved decision with reason, then concurrency-protected edit succeeds.
        OrientationOperationOutcome staleReopen = await repo.ReopenDecisionAsync(
            Year,
            Collegial,
            new ReopenOrientationDecisionRequest(
                "C100",
                Year,
                "مراجعة تظلم",
                ExpectedUpdatedAt: saved.UpdatedCase.UpdatedAt), // stale timestamp!
            actorUserId: 10,
            actorName: "principal");

        Assert.False(staleReopen.Ok);
        Assert.Equal(OrientationWorkflowErrorCodes.ConcurrencyConflict, staleReopen.ErrorCode);

        OrientationOperationOutcome reopened = await repo.ReopenDecisionAsync(
            Year,
            Collegial,
            new ReopenOrientationDecisionRequest(
                "C100",
                Year,
                "مراجعة تظلم",
                ExpectedUpdatedAt: approved.UpdatedCase.UpdatedAt),
            actorUserId: 10,
            actorName: "principal");

        Assert.True(reopened.Ok);
        Assert.Equal(OrientationDecisionStatus.UnderReview, reopened.UpdatedCase!.DecisionStatus);

        OrientationOperationOutcome editedAfterReopen = await repo.SaveChoicesAsync(
            Year,
            Collegial,
            new SaveOrientationChoicesRequest(
                "C100",
                Year,
                "3APIC",
                [new OrientationChoiceEntry(1, "TCS", "الثانوية التأهيلية ابن خلدون")],
                ExpectedUpdatedAt: reopened.UpdatedCase.UpdatedAt),
            actorName: "counselor");

        Assert.True(editedAfterReopen.Ok);

        await using (Pencil2DbContext auditDb = db.Factory.CreateDbContext())
        {
            List<AuditLogEntry> audits = await auditDb.AuditLog
                .AsNoTracking()
                .Where(a => a.EntityType == nameof(StudentOrientation))
                .ToListAsync();
            Assert.NotEmpty(audits);
            Assert.Contains(audits, a => (a.Reason ?? string.Empty).Contains("مراجعة تظلم"));
        }

        // 8. Legacy sync methods scope by actor cycle when IActorProvider is provided.
        var collegialActor = new Application.Auth.ActorContext(10, Collegial, new HashSet<string> { Application.Auth.Roles.Directeur }, "principal");
        var scopedRepo = new EfOrientationRepository(db.Factory, db.Scope, new FixedActorProvider(collegialActor));
        OrientationImportResult foreignReject = await scopedRepo.BulkUpsertAsync(Year, Collegial,
        [
            new OrientationRecord("Q100", Year, "TC", "1BACSM", 15.0, 1),
        ]);
        Assert.Equal(0, foreignReject.Inserted);
        Assert.Equal(1, foreignReject.Rejected);
        Assert.DoesNotContain(scopedRepo.List(Year, Collegial), r => r.StudentCode == "Q100");
    }

    [Fact]
    public async Task LegacyOperationsFailClosedOnMissingFailedCyclelessOrUnauthorizedActors()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        await SeedBaselineAsync(db.Factory);

        var collegialActor = new Application.Auth.ActorContext(
            10, Collegial, new HashSet<string> { Application.Auth.Roles.Directeur }, "principal");
        var qualifiantActor = new Application.Auth.ActorContext(
            11, Qualifiant, new HashSet<string> { Application.Auth.Roles.Directeur }, "principal-q");

        var collegialRepo = new EfOrientationRepository(db.Factory, db.Scope, new FixedActorProvider(collegialActor));
        var qualifiantRepo = new EfOrientationRepository(db.Factory, db.Scope, new FixedActorProvider(qualifiantActor));

        OrientationImportResult seedC = await collegialRepo.BulkUpsertAsync(
            Year, Collegial, [new OrientationRecord("C100", Year, "3APIC", "TCS", 14.5, 2)]);
        OrientationImportResult seedQ = await qualifiantRepo.BulkUpsertAsync(
            Year, Qualifiant, [new OrientationRecord("Q100", Year, "TC", "1BACSM", 15.0, 1)]);
        Assert.Equal(1, seedC.Inserted);
        Assert.Equal(1, seedQ.Inserted);

        EfOrientationRepository[] invalidRepos =
        [
            new EfOrientationRepository(db.Factory, db.Scope),
            new EfOrientationRepository(db.Factory, db.Scope, new ThrowingActorProvider()),
            new EfOrientationRepository(db.Factory, db.Scope, new NullActorProvider()),
            new EfOrientationRepository(
                db.Factory,
                db.Scope,
                new FixedActorProvider(new Application.Auth.ActorContext(
                    12, "   ", new HashSet<string> { Application.Auth.Roles.Directeur }, "blank-cycle"))),
            new EfOrientationRepository(
                db.Factory,
                db.Scope,
                new FixedActorProvider(new Application.Auth.ActorContext(
                    13, Collegial, new HashSet<string> { Application.Auth.Roles.Specialiste }, "specialiste"))),
            new EfOrientationRepository(
                db.Factory,
                db.Scope,
                new FixedActorProvider(new Application.Auth.ActorContext(
                    14, Collegial, new HashSet<string> { "viewer" }, "retired-viewer"))),
        ];

        OrientationRecord[] attempt = [new OrientationRecord("C101", Year, "3APIC", "TCS", 13.0, 4)];
        foreach (EfOrientationRepository invalidRepo in invalidRepos)
        {
            Assert.Throws<Application.Auth.AuthorizationException>(() => invalidRepo.List(Year, Collegial));
            await Assert.ThrowsAsync<Application.Auth.AuthorizationException>(() => invalidRepo.BulkUpsertAsync(Year, Collegial, attempt));
            await Assert.ThrowsAsync<Application.Auth.AuthorizationException>(() => invalidRepo.ClearYearAsync(Year, Collegial));
            await Assert.ThrowsAsync<Application.Auth.AuthorizationException>(() => invalidRepo.DeleteAsync("C100", Year, Collegial));
        }

        Assert.Throws<Application.Auth.AuthorizationException>(() => collegialRepo.List(Year, Qualifiant));
        await Assert.ThrowsAsync<Application.Auth.AuthorizationException>(() => collegialRepo.ClearYearAsync(Year, Qualifiant));

        // Neither cycle's orientation rows were modified or deleted by any rejected call.
        Assert.Single(collegialRepo.List(Year, Collegial), r => r.StudentCode == "C100");
        Assert.Single(qualifiantRepo.List(Year, Qualifiant), r => r.StudentCode == "Q100");
    }

    [Fact]
    public async Task LegacyOperationsIsolateListDeleteAndClearYearByActorCycle()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        await SeedBaselineAsync(db.Factory);

        var collegialActor = new Application.Auth.ActorContext(
            10, Collegial, new HashSet<string> { Application.Auth.Roles.Surveillant }, "surveillant");
        var qualifiantActor = new Application.Auth.ActorContext(
            11, Qualifiant, new HashSet<string> { Application.Auth.Roles.Surveillant }, "surveillant-q");

        var collegialRepo = new EfOrientationRepository(db.Factory, db.Scope, new FixedActorProvider(collegialActor));
        var qualifiantRepo = new EfOrientationRepository(db.Factory, db.Scope, new FixedActorProvider(qualifiantActor));

        Assert.Equal(2, (await collegialRepo.BulkUpsertAsync(Year, Collegial,
        [
            new OrientationRecord("C100", Year, "3APIC", "TCS", 15.0, 1),
            new OrientationRecord("C101", Year, "3APIC", "TCLSH", 14.0, 2),
        ])).Inserted);

        Assert.Equal(1, (await qualifiantRepo.BulkUpsertAsync(Year, Qualifiant,
        [
            new OrientationRecord("Q100", Year, "TC", "1BACSM", 16.0, 1),
        ])).Inserted);

        Assert.Equal(["C100", "C101"], collegialRepo.List(Year, Collegial).Select(r => r.StudentCode).ToArray());
        Assert.Equal(["Q100"], qualifiantRepo.List(Year, Qualifiant).Select(r => r.StudentCode).ToArray());

        // Foreign-cycle Delete is a no-op; own-cycle Delete removes only that row.
        Assert.False(await collegialRepo.DeleteAsync("Q100", Year, Collegial));
        Assert.True(await collegialRepo.DeleteAsync("C101", Year, Collegial));
        Assert.Equal(["C100"], collegialRepo.List(Year, Collegial).Select(r => r.StudentCode).ToArray());
        Assert.Equal(["Q100"], qualifiantRepo.List(Year, Qualifiant).Select(r => r.StudentCode).ToArray());

        // ClearYear deletes only the actor's cycle and leaves other cycles intact.
        Assert.Equal(1, await collegialRepo.ClearYearAsync(Year, Collegial));
        Assert.Empty(collegialRepo.List(Year, Collegial));
        Assert.Equal(["Q100"], qualifiantRepo.List(Year, Qualifiant).Select(r => r.StudentCode).ToArray());
    }

    private sealed class FixedActorProvider(Application.Auth.ActorContext actor) : Application.Auth.IActorProvider
    {
        public Application.Auth.ActorContext Current => actor;
    }

    private sealed class ThrowingActorProvider : Application.Auth.IActorProvider
    {
        public Application.Auth.ActorContext Current =>
            throw new Application.Auth.AuthorizationException(Application.Auth.AuthorizationErrorCodes.AuthRequired, string.Empty);
    }

    private sealed class NullActorProvider : Application.Auth.IActorProvider
    {
        public Application.Auth.ActorContext Current => null!;
    }

    private static async Task SeedBaselineAsync(Pencil2DbContextFactory factory)
    {
        await using Pencil2DbContext db = factory.CreateDbContext();

        db.SchoolIdentity.Add(new SchoolIdentityRow
        {
            Key = SchoolIdentityKeys.SchoolName,
            Value = CurrentSchool,
        });

        db.EducationLevels.AddRange(
            new EducationLevel { LevelCode = "3APIC", CycleCode = Collegial, LabelAr = "الثالثة إعدادي", IsActive = true },
            new EducationLevel { LevelCode = "TC", CycleCode = Qualifiant, LabelAr = "الجذع المشترك", IsActive = true });

        db.Sections.AddRange(
            new Section { SectionCode = "3APIC-1", RawName = "3APIC-1", NormalizedName = "3apic-1", CycleCode = Collegial, LevelCode = "3APIC", SchoolYear = Year },
            new Section { SectionCode = "3APIC-2", RawName = "3APIC-2", NormalizedName = "3apic-2", CycleCode = Collegial, LevelCode = "3APIC", SchoolYear = Year },
            new Section { SectionCode = "TCS-1", RawName = "TCS-1", NormalizedName = "tcs-1", CycleCode = Qualifiant, LevelCode = "TC", SchoolYear = Year });

        db.StreamMasters.AddRange(
            new StreamMaster { CycleCode = Qualifiant, StreamCode = "TCS", LabelAr = "الجذع المشترك العلمي", IsActive = true, IsWildcard = false },
            new StreamMaster { CycleCode = Qualifiant, StreamCode = "TCLSH", LabelAr = "الجذع المشترك للآداب والعلوم الإنسانية", IsActive = true, IsWildcard = false },
            new StreamMaster { CycleCode = Qualifiant, StreamCode = "1BACSM", LabelAr = "الأولى باكالوريا علوم رياضية", IsActive = true, IsWildcard = false });

        db.Students.AddRange(
            new Student
            {
                Code = "C100",
                FullName = "أمين العلمي",
                Section = "3APIC-1",
                Level = "3APIC",
                SchoolName = CurrentSchool,
                SchoolYear = Year,
                CycleCode = Collegial,
                Status = StudentStatus.Active,
            },
            new Student
            {
                Code = "C101",
                FullName = "سلمى الإدريسي",
                Section = "3APIC-2",
                Level = "3APIC",
                SchoolName = CurrentSchool,
                SchoolYear = Year,
                CycleCode = Collegial,
                Status = StudentStatus.Active,
            },
            new Student
            {
                Code = "Q100",
                FullName = "ياسين بنعلي",
                Section = "TCS-1",
                Level = "TC",
                SchoolName = "ثانوية أخرى",
                SchoolYear = Year,
                CycleCode = Qualifiant,
                Status = StudentStatus.Active,
            });

        await db.SaveChangesAsync();
    }

    private sealed class FixedUser : ICurrentUser
    {
        public long? UserId => 10;
        public string? UserName => "orientation-tests";
    }

    private sealed class TestDatabase : IAsyncDisposable
    {
        private TestDatabase(Pencil2DbContextFactory factory, AmbientDbScope scope, string dbPath)
        {
            Factory = factory;
            Scope = scope;
            DbPath = dbPath;
        }

        public Pencil2DbContextFactory Factory { get; }
        public AmbientDbScope Scope { get; }
        public string DbPath { get; }

        public static async Task<TestDatabase> CreateAsync()
        {
            byte[] key = RandomNumberGenerator.GetBytes(32);
            string dbPath = Path.Combine(
                Path.GetTempPath(), "pencil2-orientation-" + Guid.NewGuid().ToString("N") + ".db");
            var factory = new Pencil2DbContextFactory(
                dbPath, () => (byte[])key.Clone(), true, TimeProvider.System, new FixedUser());

            await using (Pencil2DbContext context = factory.CreateDbContext())
            {
                await context.Database.MigrateAsync();
                context.Cycles.AddRange(
                    new Cycle { Code = Collegial, LabelAr = "الثانوي الإعدادي", IsActive = true },
                    new Cycle { Code = Qualifiant, LabelAr = "الثانوي التأهيلي", IsActive = true });
                await context.SaveChangesAsync();
            }

            return new TestDatabase(factory, new AmbientDbScope(factory), dbPath);
        }

        public ValueTask DisposeAsync()
        {
            TestDb.ClearPool(DbPath);
            foreach (string suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
            {
                string path = DbPath + suffix;
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }

            return ValueTask.CompletedTask;
        }
    }
}
