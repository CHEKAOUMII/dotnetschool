using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.Students;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Pencil2.Infrastructure.Tests.ImportCenter;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class StudentMovementCorrectionIntegrationTests
{
    private const string HistoricalYear = "2024/2025";
    private const string Cycle = "qualifiant";
    private const string BeforeCompletionReason = "Authorized historical latest movement correction - Before completion audit tamper test";

    private sealed class TickingClock : TimeProvider
    {
        private DateTimeOffset _now;
        private readonly TimeSpan _step;

        public TickingClock(DateTimeOffset? initial = null, TimeSpan? step = null)
        {
            _now = initial ?? new DateTimeOffset(2026, 11, 5, 12, 0, 0, TimeSpan.Zero);
            _step = step ?? TimeSpan.FromSeconds(1);
        }

        public void Advance(TimeSpan delta) => _now = _now.Add(delta);

        public override DateTimeOffset GetUtcNow()
        {
            DateTimeOffset current = _now;
            _now = _now.Add(_step);
            return current;
        }

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class HookClock : TimeProvider
    {
        private readonly TimeProvider _inner;

        public HookClock(TimeProvider inner) => _inner = inner;

        public Action? OnRead { get; set; }

        public override DateTimeOffset GetUtcNow()
        {
            OnRead?.Invoke();
            return _inner.GetUtcNow();
        }

        public override TimeZoneInfo LocalTimeZone => _inner.LocalTimeZone;
    }

    private sealed class Session : ICorrectionSession
    {
        public ActorContext Current { get; set; } = new(7, Cycle, new HashSet<string> { Roles.Admin });
        public CorrectionSessionStamp CorrectionStamp { get; set; } = new(1, 1, HistoricalYear);
    }

    private sealed class ClosedCalendar : ISchoolYearCalendarSnapshot
    {
        public bool IsClosed(string schoolYear) => schoolYear == HistoricalYear;
    }

    private sealed class Harness
    {
        public Harness(ImportBatchTestDatabase database, bool closed = false, TimeProvider? clock = null)
        {
            Clock = clock ?? new TickingClock();
            ISchoolYearCalendarSnapshot calendar = closed
                ? new ClosedCalendar()
                : PermissiveSchoolYearCalendarSnapshot.Instance;

            Factory = new Pencil2DbContextFactory(
                database.DbPath,
                () => (byte[])database.Key.Clone(),
                true,
                Clock,
                new TestCurrentUser(),
                snapshotAccessor: () => calendar);

            Scope = new AmbientDbScope(Factory);
            Unit = new EfUnitOfWork(Scope);
            Store = new EfStudentMovementCorrectionStore(Scope, Unit, Clock);
            Repo = new EfStudentRepository(Factory, ambient: Scope);
            Guard = new AcademicWriteGuard(Actor, () => calendar, Clock);
            Service = new StudentMovementCorrectionService(Store, Guard, Actor, Clock);
        }

        public TimeProvider Clock { get; }
        public Session Actor { get; } = new();
        public Pencil2DbContextFactory Factory { get; }
        public AmbientDbScope Scope { get; }
        public EfUnitOfWork Unit { get; }
        public EfStudentMovementCorrectionStore Store { get; }
        public EfStudentRepository Repo { get; }
        public AcademicWriteGuard Guard { get; }
        public StudentMovementCorrectionService Service { get; }
        public CorrectionExecution Execution => new(Actor, Clock);

        public async Task<StudentMovementCorrectionRequest> CaptureLatestAsync(int movementId)
        {
            StudentMovementCorrectionSnapshot? snapshot = await Store.ReadSnapshotAsync(movementId);
            Assert.NotNull(snapshot);
            Assert.True(snapshot.IsLatestMovement);

            return new StudentMovementCorrectionRequest(
                snapshot.MovementId,
                snapshot.StudentId,
                snapshot.StudentCode,
                snapshot.SchoolYear,
                snapshot.CycleCode,
                snapshot.MovementType,
                snapshot.FromSection,
                snapshot.ToSection,
                snapshot.MovementDate,
                snapshot.Notes,
                snapshot.MovementUpdatedAt,
                snapshot.MovementType,
                snapshot.FromSection,
                snapshot.ToSection,
                snapshot.MovementDate,
                snapshot.Notes,
                snapshot.StudentSection,
                snapshot.StudentStatus,
                snapshot.StudentUpdatedAt,
                snapshot.StudentSection,
                snapshot.StudentStatus,
                EnrollmentExplicitlyReviewed: true,
                snapshot.TimelineHash,
                snapshot.MovementStateHash,
                snapshot.StudentStateHash,
                Reason: "Authorized historical latest movement correction");
        }

        public async Task CorrectAsync(StudentMovementCorrectionRequest request)
        {
            using PendingCorrection pending = Execution.Prepare(StudentMovementCorrection.For(request, request.CycleCode));
            using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
            await confirmed.ExecuteAsync(ct => Service.CorrectHistoricalMovementAsync(request, ct));
        }
    }

    private static async Task<(int StudentId, int MovementId, long PriorAuditId)> SeedAsync(ImportBatchTestDatabase database)
    {
        await using Pencil2DbContext seed = database.Open();

        // Seed real EducationLevel and Section with LevelCode (sections.level_code NOT NULL)
        seed.EducationLevels.Add(new EducationLevel
        {
            LevelCode = "1BAC",
            CycleCode = Cycle,
            LabelAr = "1BAC Level",
        });

        seed.Sections.Add(new Section
        {
            SectionCode = "1BAC-1",
            SchoolYear = HistoricalYear,
            CycleCode = Cycle,
            LevelCode = "1BAC",
        });

        seed.Sections.Add(new Section
        {
            SectionCode = "1BAC-2",
            SchoolYear = HistoricalYear,
            CycleCode = Cycle,
            LevelCode = "1BAC",
        });

        var student = new Student
        {
            Code = "C1001",
            FullName = "Ahmed Test",
            SchoolYear = HistoricalYear,
            CycleCode = Cycle,
            Section = "1BAC-1",
            Status = StudentStatus.Active,
            Level = "1BAC",
            SchoolName = "Lycee",
        };
        seed.Students.Add(student);
        await seed.SaveChangesAsync();

        // Unreviewed targets for schema-valid hostile mutations (FK-satisfying,
        // not referenced by the legitimate correction).
        await using (Pencil2DbContext catalog = database.Open())
        {
            if (await catalog.Cycles.FindAsync("college") is null)
            {
                catalog.Cycles.Add(new Cycle { Code = "college", LabelAr = "كوليج" });
            }

            if (!await catalog.Sections.AnyAsync(s =>
                s.SectionCode == "OTHER" && s.CycleCode == Cycle && s.SchoolYear == HistoricalYear))
            {
                catalog.Sections.Add(new Section
                {
                    SectionCode = "OTHER",
                    SchoolYear = HistoricalYear,
                    CycleCode = Cycle,
                    LevelCode = "1BAC",
                });
            }

            await catalog.SaveChangesAsync();
        }

        var movement = new StudentMovement
        {
            StudentId = student.Id,
            MovementType = MovementType.Arrival,
            FromSection = null,
            ToSection = "1BAC-1",
            MovementDate = new DateOnly(2024, 9, 10),
            Notes = "Arrival raw note",
            SchoolYear = HistoricalYear,
            CycleCode = Cycle,
        };
        seed.StudentMovements.Add(movement);

        await seed.SaveChangesAsync();

        var priorAudit = new AuditLogEntry
        {
            UtcAt = new DateTime(2024, 9, 10, 8, 0, 0, DateTimeKind.Utc),
            ActorUserId = 7,
            Action = AuditAction.Created,
            EntityType = nameof(StudentMovement),
            EntityId = movement.Id.ToString(CultureInfo.InvariantCulture),
            CycleCode = Cycle,
            Reason = "Initial creation",
            BeforeJson = "{}",
            AfterJson = "{}",
        };
        seed.AuditLog.Add(priorAudit);
        await seed.SaveChangesAsync();

        return (student.Id, movement.Id, priorAudit.Id);
    }

    [Fact]
    public async Task CorrectUpdatesLatestMovementAndStudentWithSingleCompactAudit()
    {
        await using var db = await ImportBatchTestDatabase.CreateAsync();
        var (studentId, movementId, priorAuditId) = await SeedAsync(db);
        var harness = new Harness(db);

        List<int> priorAuditIds;
        await using (Pencil2DbContext before = db.Open())
        {
            priorAuditIds = await before.AuditLog
                .Where(a => a.EntityType == nameof(StudentMovement)
                    && a.EntityId == movementId.ToString(CultureInfo.InvariantCulture))
                .Select(a => a.Id).ToListAsync();
        }

        StudentMovementCorrectionRequest request = await harness.CaptureLatestAsync(movementId);

        request = request with
        {
            ProposedMovementType = MovementType.Internal,
            ProposedFromSection = "1BAC-1",
            ProposedToSection = "1BAC-2",
            ProposedMovementDate = new DateOnly(2024, 9, 25),
            ProposedNotes = "Corrected transfer note",
            ProposedStudentSection = "1BAC-2",
            ProposedStudentStatus = StudentStatus.Active,
            EnrollmentExplicitlyReviewed = true,
            Reason = "Admin correction of misclassified arrival",
        };

        CorrectionOperation op = StudentMovementCorrection.For(request, Cycle);
        using PendingCorrection pending = harness.Execution.Prepare(op);
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);

        await confirmed.ExecuteAsync(token => harness.Service.CorrectHistoricalMovementAsync(request, token));

        await using (var lease = harness.Scope.Lease())
        {
            StudentMovement? m = await lease.Context.StudentMovements.FindAsync(movementId);
            Assert.NotNull(m);
            Assert.Equal(MovementType.Internal, m.MovementType);
            Assert.Equal("1BAC-1", m.FromSection);
            Assert.Equal("1BAC-2", m.ToSection);
            Assert.Equal(new DateOnly(2024, 9, 25), m.MovementDate);
            Assert.Equal("Corrected transfer note", m.Notes);

            Student? s = await lease.Context.Students.FindAsync(studentId);
            Assert.NotNull(s);
            Assert.Equal("1BAC-2", s.Section);
            Assert.Equal(StudentStatus.Active, s.Status);

            var audits = await lease.Context.AuditLog
                .Where(a => a.EntityType == nameof(StudentMovement) && a.EntityId == movementId.ToString(CultureInfo.InvariantCulture))
                .OrderBy(a => a.Id)
                .ToListAsync();

            Assert.Equal(priorAuditIds.Count + 1, audits.Count);
            Assert.All(priorAuditIds, id => Assert.Contains(audits, row => row.Id == id));
            Assert.Contains(audits, row => row.Id == priorAuditId && row.Reason == "Initial creation");
            AuditLogEntry audit = Assert.Single(audits, row => !priorAuditIds.Contains(row.Id));
            Assert.DoesNotContain("Arrival raw note", audit.BeforeJson);
            Assert.DoesNotContain("Corrected transfer note", audit.AfterJson);
            Assert.Contains("NotesSha256", audit.BeforeJson);
            Assert.Contains("NotesSha256", audit.AfterJson);
            Assert.Contains("FullStateEvidenceSha256", audit.BeforeJson);
            Assert.Contains("FullStateEvidenceSha256", audit.AfterJson);
            using JsonDocument beforeEvidence = JsonDocument.Parse(audit.BeforeJson!);
            using JsonDocument afterEvidence = JsonDocument.Parse(audit.AfterJson!);
            Assert.Equal(StudentMovementCorrection.ComputePairedEvidenceHash(
                    request.ExpectedMovementHash, request.ExpectedStudentHash),
                beforeEvidence.RootElement.GetProperty("FullStateEvidenceSha256").GetString());
            Assert.Equal(StudentMovementCorrection.ComputePairedEvidenceHash(
                    StudentMovementCorrection.ComputeMovementStateHash(m),
                    StudentMovementCorrection.ComputeStudentStateHash(s)),
                afterEvidence.RootElement.GetProperty("FullStateEvidenceSha256").GetString());
            Assert.Contains(op.Name, audit.Reason);
            Assert.True(audit.UtcAt >= new DateTime(2026, 11, 5, 0, 0, 0, DateTimeKind.Utc));
        }
    }

    [Fact]
    public async Task CorrectPreservesRetainedRawLegacySectionOnStatusOnlyCorrection()
    {
        await using var db = await ImportBatchTestDatabase.CreateAsync();
        var harness = new Harness(db);

        int studentId;
        int movementId;
        const string rawLegacySection = "  RAW_LEGACY_SECTION  ";

        await using Pencil2DbContext seed = db.Open();
        {
            seed.EducationLevels.Add(new EducationLevel
            {
                LevelCode = "1BAC",
                CycleCode = Cycle,
                LabelAr = "1BAC Level",
            });

            seed.Sections.Add(new Section
            {
                SectionCode = rawLegacySection,
                SchoolYear = HistoricalYear,
                CycleCode = Cycle,
                LevelCode = "1BAC",
            });

            var student = new Student
            {
                Code = "C1002_LEGACY",
                FullName = "Legacy Student",
                SchoolYear = HistoricalYear,
                CycleCode = Cycle,
                Section = rawLegacySection, // Uncanonical, untrimmed legacy section
                Status = StudentStatus.Inactive,
                Level = "1BAC",
                SchoolName = "Lycee",
            };
            seed.Students.Add(student);
            await seed.SaveChangesAsync();

            var movement = new StudentMovement
            {
                StudentId = student.Id,
                MovementType = MovementType.Departure,
                FromSection = rawLegacySection,
                ToSection = null,
                MovementDate = new DateOnly(2024, 9, 10),
                Notes = "Departure note",
                SchoolYear = HistoricalYear,
                CycleCode = Cycle,
            };
            seed.StudentMovements.Add(movement);

            await seed.SaveChangesAsync();
            studentId = student.Id;
            movementId = movement.Id;
        }

        StudentMovementCorrectionRequest request = await harness.CaptureLatestAsync(movementId);

        // Change only status (Inactive -> Active), retaining exact legacy section
        request = request with
        {
            ProposedMovementType = MovementType.Arrival,
            ProposedToSection = rawLegacySection,
            ProposedStudentSection = rawLegacySection, // Retained raw legacy section verbatim
            ProposedStudentStatus = StudentStatus.Active,
            EnrollmentExplicitlyReviewed = true,
            Reason = "Re-enrollment status correction preserving legacy section",
        };

        CorrectionOperation op = StudentMovementCorrection.For(request, Cycle);
        using PendingCorrection pending = harness.Execution.Prepare(op);
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);

        await confirmed.ExecuteAsync(token => harness.Service.CorrectHistoricalMovementAsync(request, token));

        await using (var lease = harness.Scope.Lease())
        {
            Student? s = await lease.Context.Students.FindAsync(studentId);
            Assert.NotNull(s);
            Assert.Equal(rawLegacySection, s.Section); // Preserved raw untrimmed!
            Assert.Equal(StudentStatus.Active, s.Status);
        }
    }

    [Fact]
    public async Task CorrectRequiresCanonicalSectionWhenSectionIsChanged()
    {
        await using var db = await ImportBatchTestDatabase.CreateAsync();
        var (studentId, movementId, _) = await SeedAsync(db);
        var harness = new Harness(db);

        StudentMovementCorrectionRequest request = await harness.CaptureLatestAsync(movementId);

        // Deliberate section change to non-existent section
        request = request with
        {
            ProposedStudentSection = "NON-EXISTENT-SEC",
            EnrollmentExplicitlyReviewed = true,
            Reason = "Transfer to unknown section",
        };

        CorrectionOperation op = StudentMovementCorrection.For(request, Cycle);
        using PendingCorrection pending = harness.Execution.Prepare(op);
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);

        var ex = await Assert.ThrowsAsync<StudentValidationException>(
            () => confirmed.ExecuteAsync(token => harness.Service.CorrectHistoricalMovementAsync(request, token)));

        Assert.Contains("غير موجود في الأقسام الرسمية", ex.Message);
    }

    [Fact]
    public async Task CorrectUnchangedStudentDoesNotUpdateStudentRow()
    {
        await using var db = await ImportBatchTestDatabase.CreateAsync();
        var (studentId, movementId, _) = await SeedAsync(db);
        var harness = new Harness(db);
        DateTime originalStudentUpdatedAt;

        await using (var lease = harness.Scope.Lease())
        {
            var student = await lease.Context.Students.FindAsync(studentId);
            originalStudentUpdatedAt = student!.UpdatedAt;
        }

        StudentMovementCorrectionRequest request = await harness.CaptureLatestAsync(movementId);

        // Change only notes on movement; student section & status explicitly confirmed unchanged
        request = request with
        {
            ProposedNotes = "Updated clarification note",
            EnrollmentExplicitlyReviewed = true,
            Reason = "Clarified movement note",
        };

        CorrectionOperation op = StudentMovementCorrection.For(request, Cycle);
        using PendingCorrection pending = harness.Execution.Prepare(op);
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);

        await confirmed.ExecuteAsync(token => harness.Service.CorrectHistoricalMovementAsync(request, token));

        await using (var lease = harness.Scope.Lease())
        {
            Student? s = await lease.Context.Students.FindAsync(studentId);
            Assert.NotNull(s);
            Assert.Equal(originalStudentUpdatedAt, s.UpdatedAt); // Student timestamp untouched!
        }
    }

    [Fact]
    public async Task CorrectUnchangedMovementDoesNotUpdateMovementRow()
    {
        await using var db = await ImportBatchTestDatabase.CreateAsync();
        var harness = new Harness(db);

        int studentId;
        int movementId;
        DateTime originalMovementUpdatedAt;

        await using Pencil2DbContext seed = db.Open();
        {
            seed.EducationLevels.Add(new EducationLevel
            {
                LevelCode = "1BAC",
                CycleCode = Cycle,
                LabelAr = "1BAC Level",
            });

            seed.Sections.Add(new Section
            {
                SectionCode = "1BAC-1",
                SchoolYear = HistoricalYear,
                CycleCode = Cycle,
                LevelCode = "1BAC",
            });

            var student = new Student
            {
                Code = "C1005_UNCH_M",
                FullName = "Said Test",
                SchoolYear = HistoricalYear,
                CycleCode = Cycle,
                Section = "1BAC-1",
                Status = StudentStatus.Active,
                Level = "1BAC",
                SchoolName = "Lycee",
            };
            seed.Students.Add(student);
            await seed.SaveChangesAsync();

            var movement = new StudentMovement
            {
                StudentId = student.Id,
                MovementType = MovementType.Dropout,
                FromSection = "1BAC-1",
                ToSection = null,
                MovementDate = new DateOnly(2024, 9, 10),
                Notes = "Dropout note",
                SchoolYear = HistoricalYear,
                CycleCode = Cycle,
            };
            seed.StudentMovements.Add(movement);

            await seed.SaveChangesAsync();
            studentId = student.Id;
            movementId = movement.Id;
            originalMovementUpdatedAt = movement.UpdatedAt;
        }

        StudentMovementCorrectionRequest request = await harness.CaptureLatestAsync(movementId);

        // Change only student status (Dropout requires Inactive, but student was erroneously Active)
        request = request with
        {
            ProposedStudentStatus = StudentStatus.Inactive,
            EnrollmentExplicitlyReviewed = true,
            Reason = "Align student status with dropout movement",
        };

        CorrectionOperation op = StudentMovementCorrection.For(request, Cycle);
        using PendingCorrection pending = harness.Execution.Prepare(op);
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);

        await confirmed.ExecuteAsync(token => harness.Service.CorrectHistoricalMovementAsync(request, token));

        await using (var lease = harness.Scope.Lease())
        {
            StudentMovement? m = await lease.Context.StudentMovements.FindAsync(movementId);
            Assert.NotNull(m);
            Assert.Equal(originalMovementUpdatedAt, m.UpdatedAt); // Movement timestamp untouched!

            Student? s = await lease.Context.Students.FindAsync(studentId);
            Assert.NotNull(s);
            Assert.Equal(StudentStatus.Inactive, s.Status);
        }
    }

    [Fact]
    public async Task CorrectRefusesNonLatestMovement()
    {
        await using var db = await ImportBatchTestDatabase.CreateAsync();
        var harness = new Harness(db);

        int olderMovementId;

        await using Pencil2DbContext seed = db.Open();
        {
            seed.EducationLevels.Add(new EducationLevel
            {
                LevelCode = "1BAC",
                CycleCode = Cycle,
                LabelAr = "1BAC Level",
            });

            seed.Sections.Add(new Section
            {
                SectionCode = "1BAC-1",
                SchoolYear = HistoricalYear,
                CycleCode = Cycle,
                LevelCode = "1BAC",
            });

            var student = new Student
            {
                Code = "C1006_NON_LATEST",
                FullName = "Karim Test",
                SchoolYear = HistoricalYear,
                CycleCode = Cycle,
                Section = "1BAC-1",
                Status = StudentStatus.Active,
                Level = "1BAC",
                SchoolName = "Lycee",
            };
            seed.Students.Add(student);
            await seed.SaveChangesAsync();

            var m1 = new StudentMovement
            {
                StudentId = student.Id,
                MovementType = MovementType.Arrival,
                MovementDate = new DateOnly(2024, 9, 1),
                SchoolYear = HistoricalYear,
                CycleCode = Cycle,
            };
            var m2 = new StudentMovement
            {
                StudentId = student.Id,
                MovementType = MovementType.Internal,
                MovementDate = new DateOnly(2024, 10, 1), // Newer
                SchoolYear = HistoricalYear,
                CycleCode = Cycle,
            };
            seed.StudentMovements.AddRange(m1, m2);
            await seed.SaveChangesAsync();

            olderMovementId = m1.Id;
        }

        StudentMovementCorrectionSnapshot? snapshot = await harness.Store.ReadSnapshotAsync(olderMovementId);
        Assert.NotNull(snapshot);
        Assert.False(snapshot.IsLatestMovement);

        var request = new StudentMovementCorrectionRequest(
            snapshot.MovementId,
            snapshot.StudentId,
            snapshot.StudentCode,
            snapshot.SchoolYear,
            snapshot.CycleCode,
            snapshot.MovementType,
            snapshot.FromSection,
            snapshot.ToSection,
            snapshot.MovementDate,
            snapshot.Notes,
            snapshot.MovementUpdatedAt,
            ProposedMovementType: MovementType.Dropout,
            ProposedFromSection: null,
            ProposedToSection: null,
            ProposedMovementDate: snapshot.MovementDate,
            ProposedNotes: "Attempt non-latest edit",
            snapshot.StudentSection,
            snapshot.StudentStatus,
            snapshot.StudentUpdatedAt,
            ProposedStudentSection: snapshot.StudentSection,
            ProposedStudentStatus: StudentStatus.Inactive,
            EnrollmentExplicitlyReviewed: true,
            snapshot.TimelineHash,
            snapshot.MovementStateHash,
            snapshot.StudentStateHash,
            Reason: "Attempt non-latest edit");

        CorrectionOperation op = StudentMovementCorrection.For(request, Cycle);
        using PendingCorrection pending = harness.Execution.Prepare(op);
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(
            () => confirmed.ExecuteAsync(token => harness.Service.CorrectHistoricalMovementAsync(request, token)));

        Assert.Equal("CONCURRENT_CHANGE", ex.Code);
        Assert.Contains("أحدث حركة نشطة", ex.Message);
    }

    [Fact]
    public async Task CorrectRefusesProposedDateCrossingOlderMovementOrder()
    {
        await using var db = await ImportBatchTestDatabase.CreateAsync();
        var harness = new Harness(db);

        int latestMovementId;

        await using Pencil2DbContext seed = db.Open();
        {
            seed.EducationLevels.Add(new EducationLevel
            {
                LevelCode = "1BAC",
                CycleCode = Cycle,
                LabelAr = "1BAC Level",
            });

            seed.Sections.Add(new Section
            {
                SectionCode = "1BAC-1",
                SchoolYear = HistoricalYear,
                CycleCode = Cycle,
                LevelCode = "1BAC",
            });

            var student = new Student
            {
                Code = "C1007_DATE_CROSS",
                FullName = "Zineb Test",
                SchoolYear = HistoricalYear,
                CycleCode = Cycle,
                Section = "1BAC-1",
                Status = StudentStatus.Active,
                Level = "1BAC",
                SchoolName = "Lycee",
            };
            seed.Students.Add(student);
            await seed.SaveChangesAsync();

            var m1 = new StudentMovement
            {
                StudentId = student.Id,
                MovementType = MovementType.Arrival,
                MovementDate = new DateOnly(2024, 9, 15),
                SchoolYear = HistoricalYear,
                CycleCode = Cycle,
            };
            var m2 = new StudentMovement
            {
                StudentId = student.Id,
                MovementType = MovementType.Internal,
                MovementDate = new DateOnly(2024, 10, 15),
                ToSection = "1BAC-1",
                SchoolYear = HistoricalYear,
                CycleCode = Cycle,
            };
            seed.StudentMovements.AddRange(m1, m2);
            await seed.SaveChangesAsync();

            latestMovementId = m2.Id;
        }

        StudentMovementCorrectionRequest request = await harness.CaptureLatestAsync(latestMovementId);

        // Propose date 2024-09-01, earlier than m1 (2024-09-15) -> rank inversion!
        request = request with
        {
            ProposedMovementDate = new DateOnly(2024, 9, 1),
            EnrollmentExplicitlyReviewed = true,
            Reason = "Backdating movement crossing earlier movement",
        };

        CorrectionOperation op = StudentMovementCorrection.For(request, Cycle);
        using PendingCorrection pending = harness.Execution.Prepare(op);
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);

        var ex = await Assert.ThrowsAsync<StudentValidationException>(
            () => confirmed.ExecuteAsync(token => harness.Service.CorrectHistoricalMovementAsync(request, token)));

        Assert.Contains("يغير ترتيب الحركات ويجعلها غير أحدث حركة", ex.Message);
    }

    [Fact]
    public async Task ContradictoryExpectedStatusRefusesCorrectionWithoutMovementOrAuditEffects()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int studentId, int movementId, _) = await SeedAsync(database);
        var harness = new Harness(database);
        StudentMovementCorrectionRequest request = await harness.CaptureLatestAsync(movementId);
        Assert.Equal(StudentStatus.Active, request.ExpectedStudentStatus);
        request = request with
        {
            ExpectedStudentStatus = StudentStatus.Inactive,
            ProposedStudentStatus = StudentStatus.Inactive,
            ProposedMovementType = MovementType.Departure,
        };

        // Keep the genuine reviewed hashes: contradictory descriptors must not decide which rows are saved.
        BusinessRuleException statusEx = await Assert.ThrowsAsync<BusinessRuleException>(() => harness.CorrectAsync(request));
        Assert.Equal("CONCURRENT_CHANGE", statusEx.Code);

        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        Assert.Equal(StudentStatus.Active, (await check.Students.SingleAsync(s => s.Id == studentId)).Status);
        Assert.Equal(MovementType.Arrival, (await check.StudentMovements.SingleAsync(m => m.Id == movementId)).MovementType);
        Assert.Empty(await check.AuditLog.Where(a => a.Reason == request.Reason).ToListAsync());
    }

    [Theory]
    [InlineData("MovementType")]
    [InlineData("FromSection")]
    [InlineData("ToSection")]
    [InlineData("MovementDate")]
    [InlineData("Notes")]
    [InlineData("StudentSection")]
    public async Task ContradictoryExpectedDescriptorRefusesCorrectionWithoutEffects(string forgedField)
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int studentId, int movementId, _) = await SeedAsync(database);
        var harness = new Harness(database);
        StudentMovementCorrectionRequest baseRequest = await harness.CaptureLatestAsync(movementId);
        // Every case keeps the genuine reviewed hashes and proposes only a
        // real notes change, so a store that trusts caller Expected values
        // would commit instead of refusing.
        StudentMovementCorrectionRequest request = forgedField switch
        {
            "MovementType" => baseRequest with
            {
                ExpectedMovementType = MovementType.Internal,
                ProposedNotes = "Reviewed latest movement correction",
            },
            "FromSection" => baseRequest with
            {
                ExpectedFromSection = "1BAC-1",
                ProposedNotes = "Reviewed latest movement correction",
            },
            "ToSection" => baseRequest with
            {
                ExpectedToSection = "1BAC-2",
                ProposedNotes = "Reviewed latest movement correction",
            },
            "MovementDate" => baseRequest with
            {
                ExpectedMovementDate = new DateOnly(2024, 9, 11),
                ProposedNotes = "Reviewed latest movement correction",
            },
            "Notes" => baseRequest with
            {
                ExpectedNotes = "Forged note",
                ProposedNotes = "Reviewed latest movement correction",
            },
            "StudentSection" => baseRequest with
            {
                ExpectedStudentSection = "1BAC-2",
                ProposedStudentSection = "1BAC-2",
                ProposedNotes = "Reviewed latest movement correction",
            },
            _ => throw new InvalidOperationException($"Unknown forged field {forgedField}"),
        };

        BusinessRuleException forgedEx = await Assert.ThrowsAsync<BusinessRuleException>(() => harness.CorrectAsync(request));
        Assert.Equal("CONCURRENT_CHANGE", forgedEx.Code);

        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        StudentMovement row = await check.StudentMovements.SingleAsync(m => m.Id == movementId);
        Assert.Equal(MovementType.Arrival, row.MovementType);
        Assert.Equal("Arrival raw note", row.Notes);
        Student student = await check.Students.SingleAsync(s => s.Id == studentId);
        Assert.Equal("1BAC-1", student.Section);
        Assert.Equal(StudentStatus.Active, student.Status);
        Assert.Empty(await check.AuditLog.Where(a => a.Reason == request.Reason).ToListAsync());
    }

    [Theory]
    [InlineData("UPDATE student_movements SET created_at = {0} WHERE id = {1}", "2024-08-20T08:00:00.000Z")]
    [InlineData("UPDATE student_movements SET updated_at = {0} WHERE id = {1}", "2026-11-06T08:00:00.000Z")]
    [InlineData("UPDATE student_movements SET notes = {0} WHERE id = {1}", "")]
    [InlineData("UPDATE student_movements SET from_section = {0} WHERE id = {1}", "")]
    [InlineData("UPDATE student_movements SET to_section = {0} WHERE id = {1}", "")]
    public async Task OlderMovementScalarDriftRefusesStaleReviewWithoutCorrectionEffects(string hostileSql, string changedValue)
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int studentId, int movementId, _) = await SeedAsync(database);
        int olderId;
        await using (Pencil2DbContext seed = database.Open())
        {
            var older = new StudentMovement
            {
                StudentId = studentId,
                MovementType = MovementType.Arrival,
                MovementDate = new DateOnly(2024, 9, 1),
                SchoolYear = HistoricalYear,
                CycleCode = Cycle,
            };
            seed.StudentMovements.Add(older);
            await seed.SaveChangesAsync();
            olderId = older.Id;
        }

        var harness = new Harness(database);
        StudentMovementCorrectionRequest request = (await harness.CaptureLatestAsync(movementId)) with
        {
            ProposedNotes = "Reviewed latest movement correction",
        };
        await using (Pencil2DbContext drift = database.Open())
        {
            // Raw SQL preserves every other scalar, isolating omissions in the reviewed timeline fingerprint.
            int affected = await drift.Database.ExecuteSqlRawAsync(hostileSql, changedValue, olderId);
            Assert.Equal(1, affected);
        }

        BusinessRuleException scalarEx = await Assert.ThrowsAsync<BusinessRuleException>(() => harness.CorrectAsync(request));
        Assert.Equal("CONCURRENT_CHANGE", scalarEx.Code);

        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        Assert.Equal("Arrival raw note", (await check.StudentMovements.SingleAsync(m => m.Id == movementId)).Notes);
        Assert.Equal(StudentStatus.Active, (await check.Students.SingleAsync(s => s.Id == studentId)).Status);
        Assert.Empty(await check.AuditLog.Where(a => a.Reason == request.Reason).ToListAsync());
    }

    [Fact]
    public async Task OlderDeletedMovementExactTimestampDriftRefusesStaleReviewWithoutCorrectionEffects()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int studentId, int movementId, _) = await SeedAsync(database);
        int olderId;
        await using (Pencil2DbContext seed = database.Open())
        {
            var older = new StudentMovement
            {
                StudentId = studentId,
                MovementType = MovementType.Arrival,
                MovementDate = new DateOnly(2024, 9, 1),
                SchoolYear = HistoricalYear,
                CycleCode = Cycle,
                DeletedAt = new DateTime(2025, 1, 1, 8, 0, 0, DateTimeKind.Utc),
            };
            seed.StudentMovements.Add(older);
            await seed.SaveChangesAsync();
            olderId = older.Id;
        }

        var harness = new Harness(database);
        StudentMovementCorrectionRequest request = (await harness.CaptureLatestAsync(movementId)) with
        {
            ProposedNotes = "Reviewed latest movement correction",
        };

        // The deleted flag stays true, so only an exact DeletedAt fingerprint
        // can reject this stale review.
        await using (Pencil2DbContext drift = database.Open())
        {
            int affected = await drift.Database.ExecuteSqlRawAsync(
                "UPDATE student_movements SET deleted_at = {0} WHERE id = {1}",
                "2025-02-02T09:00:00.000Z",
                olderId);
            Assert.Equal(1, affected);
        }

        BusinessRuleException deletedDriftEx = await Assert.ThrowsAsync<BusinessRuleException>(() => harness.CorrectAsync(request));
        Assert.Equal("CONCURRENT_CHANGE", deletedDriftEx.Code);

        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        Assert.Equal("Arrival raw note", (await check.StudentMovements.SingleAsync(m => m.Id == movementId)).Notes);
        Assert.Equal(StudentStatus.Active, (await check.Students.SingleAsync(s => s.Id == studentId)).Status);
        Assert.Empty(await check.AuditLog.Where(a => a.Reason == request.Reason).ToListAsync());
    }

    [Fact]
    public async Task TargetMovementNullToEmptySectionDriftRefusesStaleReviewWithoutCorrectionEffects()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int studentId, int movementId, _) = await SeedAsync(database);
        var harness = new Harness(database);
        StudentMovementCorrectionRequest request = (await harness.CaptureLatestAsync(movementId)) with
        {
            ProposedNotes = "Reviewed latest movement correction",
        };
        Assert.Null(request.ExpectedFromSection);

        await using (Pencil2DbContext drift = database.Open())
        {
            int affected = await drift.Database.ExecuteSqlRawAsync(
                "UPDATE student_movements SET from_section = {0} WHERE id = {1}",
                string.Empty,
                movementId);
            Assert.Equal(1, affected);
        }

        BusinessRuleException sectionDriftEx = await Assert.ThrowsAsync<BusinessRuleException>(() => harness.CorrectAsync(request));
        Assert.Equal("CONCURRENT_CHANGE", sectionDriftEx.Code);

        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        Assert.Equal("Arrival raw note", (await check.StudentMovements.SingleAsync(m => m.Id == movementId)).Notes);
        Assert.Equal(StudentStatus.Active, (await check.Students.SingleAsync(s => s.Id == studentId)).Status);
        Assert.Empty(await check.AuditLog.Where(a => a.Reason == request.Reason).ToListAsync());
    }

    [Fact]
    public async Task CorrectRefusesConcurrentModificationOfStudent()
    {
        await using var db = await ImportBatchTestDatabase.CreateAsync();
        var (studentId, movementId, _) = await SeedAsync(db);
        var harness = new Harness(db);

        StudentMovementCorrectionRequest request = await harness.CaptureLatestAsync(movementId);

        // Independent DB drift via the seed context (no snapshot accessor),
        // simulating a valid concurrent write that bypasses the ordinary
        // historical guard. Executing the same update through the harness
        // scope would instead refuse with a guard error before reaching the
        // concurrent-change check.
        await using (Pencil2DbContext drift = db.Open())
        {
            var s = await drift.Students.FindAsync(studentId);
            s!.FullName = "Concurrent Changed Name";
            await drift.SaveChangesAsync();
        }

        request = request with
        {
            ProposedNotes = "Updated note",
            EnrollmentExplicitlyReviewed = true,
            Reason = "Attempt correction on concurrently modified student",
        };

        CorrectionOperation op = StudentMovementCorrection.For(request, Cycle);
        using PendingCorrection pending = harness.Execution.Prepare(op);
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(
            () => confirmed.ExecuteAsync(token => harness.Service.CorrectHistoricalMovementAsync(request, token)));

        Assert.Equal("CONCURRENT_CHANGE", ex.Code);
        Assert.Contains("تم تعديل سجل التلميذ", ex.Message);
    }

    [Fact]
    public async Task CorrectRefusesTimelineDriftWithAddedMovement()
    {
        await using var db = await ImportBatchTestDatabase.CreateAsync();
        var (studentId, movementId, _) = await SeedAsync(db);
        var harness = new Harness(db);

        StudentMovementCorrectionRequest request = await harness.CaptureLatestAsync(movementId);

        // Independent DB drift via the seed context: an older movement
        // inserted concurrently. The harness-scope ordinary save would be
        // refused by the historical guard before the timeline check.
        await using (Pencil2DbContext drift = db.Open())
        {
            var older = new StudentMovement
            {
                StudentId = studentId,
                MovementType = MovementType.Internal,
                MovementDate = new DateOnly(2024, 9, 1),
                SchoolYear = HistoricalYear,
                CycleCode = Cycle,
            };
            drift.StudentMovements.Add(older);
            await drift.SaveChangesAsync();
        }

        request = request with
        {
            ProposedNotes = "Updated note",
            EnrollmentExplicitlyReviewed = true,
            Reason = "Attempt correction with drifted timeline",
        };

        CorrectionOperation op = StudentMovementCorrection.For(request, Cycle);
        using PendingCorrection pending = harness.Execution.Prepare(op);
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(
            () => confirmed.ExecuteAsync(token => harness.Service.CorrectHistoricalMovementAsync(request, token)));

        Assert.Equal("CONCURRENT_CHANGE", ex.Code);
        Assert.Contains("تم تعديل سجل حركات التلميذ", ex.Message);
    }

    [Fact]
    public async Task DirectStoreRefusesCurrentOrFutureSchoolYear()
    {
        await using var db = await ImportBatchTestDatabase.CreateAsync();
        var (studentId, movementId, _) = await SeedAsync(db);
        var harness = new Harness(db);

        StudentMovementCorrectionRequest baseRequest = await harness.CaptureLatestAsync(movementId);
        // The injected clock authority (TickingClock, Nov 2026) determines
        // the current school year; the stale 2025/2026 literal would be a
        // past year and would not exercise this refusal.
        string currentYear = SchoolYearCalendar.FromTimeProvider(harness.Clock);
        (int startYear, _) = SchoolYearCalendar.ParseYears(currentYear);
        var currentDate = new DateOnly(startYear, 9, 15);

        var currentRequest = baseRequest with
        {
            SchoolYear = currentYear,
            ProposedMovementDate = currentDate,
            ProposedNotes = "Updated notes in current year",
            Reason = "Attempt direct store execution in current year",
        };

        BusinessRuleException currentEx = await Assert.ThrowsAsync<BusinessRuleException>(
            () => harness.Store.CorrectAsync(currentRequest));
        Assert.Equal(AcademicWriteGuardErrorCodes.NonCurrentYear, currentEx.Code);

        string futureYear = SchoolYearCalendar.GetFollowingYear(currentYear);
        (int futureStart, _) = SchoolYearCalendar.ParseYears(futureYear);
        var futureDate = new DateOnly(futureStart, 9, 15);

        var futureRequest = baseRequest with
        {
            SchoolYear = futureYear,
            ProposedMovementDate = futureDate,
            ProposedNotes = "Updated notes in future year",
            Reason = "Attempt direct store execution in future year",
        };

        BusinessRuleException futureEx = await Assert.ThrowsAsync<BusinessRuleException>(
            () => harness.Store.CorrectAsync(futureRequest));
        Assert.Equal(AcademicWriteGuardErrorCodes.NonCurrentYear, futureEx.Code);
    }

    [Fact]
    public async Task ForgedTrackerOriginalsAreRefusedAndRolledBack()
    {
        await using var db = await ImportBatchTestDatabase.CreateAsync();
        var (studentId, movementId, _) = await SeedAsync(db);
        var harness = new Harness(db);
        StudentMovementCorrectionRequest request = await harness.CaptureLatestAsync(movementId);

        request = request with
        {
            ProposedNotes = "Tampered notes",
            EnrollmentExplicitlyReviewed = true,
            Reason = "Forged tracker test",
        };

        using PendingCorrection pending = harness.Execution.Prepare(StudentMovementCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);

        var ex = await Record.ExceptionAsync(() => confirmed.ExecuteAsync(ct => harness.Unit.ExecuteAsync(async token =>
        {
            await using DbContextLease lease = harness.Scope.Lease();
            StudentMovement row = await lease.Context.StudentMovements.SingleAsync(m => m.Id == movementId, token);
            row.Notes = "Forged Note Value";
            lease.Context.Entry(row).Property(m => m.Notes).OriginalValue = "Forged Note Value";
            await harness.Service.CorrectHistoricalMovementAsync(request, token);
        }, ct)));

        Assert.NotNull(ex);

        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        StudentMovement rowAfter = await check.StudentMovements.SingleAsync(m => m.Id == movementId);
        Assert.Equal("Arrival raw note", rowAfter.Notes);
    }

    [Fact]
    public async Task NestedSavepointFailurePreservesOuterCallerWorkAndAllowsRetry()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var (studentId, movementId, _) = await SeedAsync(database);
        var harness = new Harness(database);

        StudentMovementCorrectionRequest request = await harness.CaptureLatestAsync(movementId);
        request = request with
        {
            ProposedMovementType = MovementType.Internal,
            ProposedFromSection = "1BAC-1",
            ProposedToSection = "1BAC-2",
            ProposedStudentSection = "1BAC-2",
            ProposedStudentStatus = StudentStatus.Active,
            EnrollmentExplicitlyReviewed = true,
            Reason = "Nested savepoint retry test",
        };

        // Add SQLite trigger to abort audit insertion when reason contains 'FAIL_PHASE2'
        await using (Pencil2DbContext seed = database.Open())
        {
            await seed.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER fail_phase2_audit AFTER INSERT ON audit_log WHEN NEW.reason LIKE '%FAIL_PHASE2%' BEGIN SELECT RAISE(ABORT, 'audit-failed'); END;");
        }

        var failingRequest = request with { Reason = "FAIL_PHASE2 first attempt" };

        // Actual outer context + ambient transaction, mirroring the
        // GradeTeacher/Profile nested-savepoint pattern. The successful
        // confirmation stays alive through RequireValidCorrections and the
        // real transaction commit; caller work lives before confirmation,
        // never as unrelated work while the confirmation is active.
        await using Pencil2DbContext outer = harness.Factory.CreateDbContext();
        await using var transaction = await outer.Database.BeginTransactionAsync();
        await using (AmbientDbScope.UnitScope ambient = harness.Scope.Enter(outer, transaction))
        {
            // Caller work before any confirmation.
            outer.EducationSubjects.Add(new EducationSubject
            {
                SubjectCode = "PRE_SUBJECT",
                LabelAr = "Pre Subject",
                IsActive = true,
            });
            await outer.SaveChangesAsync();

            // Failed attempt after the phase-one entity updates: the real
            // audit trigger aborts the phase-two insert, so EF surfaces
            // DbUpdateException and the nested savepoint rolls the
            // phase-one movement/student updates back while preserving the
            // outer caller work.
            using (PendingCorrection pendingFail = harness.Execution.Prepare(
                StudentMovementCorrection.For(failingRequest, Cycle)))
            {
                using ConfirmedCorrection confirmedFail = pendingFail.Confirm(failingRequest.Reason);
                await Assert.ThrowsAsync<DbUpdateException>(() => confirmedFail.ExecuteAsync(
                    t => harness.Service.CorrectHistoricalMovementAsync(failingRequest, t)));
            }

            // Retry with a fresh confirmation inside the same real ambient
            // transaction, committed while the confirmation is still active.
            using (PendingCorrection pendingRetry = harness.Execution.Prepare(
                StudentMovementCorrection.For(request, Cycle)))
            {
                using ConfirmedCorrection confirmedRetry = pendingRetry.Confirm(request.Reason);
                await confirmedRetry.ExecuteAsync(async token =>
                {
                    await harness.Service.CorrectHistoricalMovementAsync(request, token);
                    outer.RequireValidCorrections();
                    await transaction.CommitAsync(token);
                });
            }
        }

        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        Assert.NotNull(await check.EducationSubjects.SingleOrDefaultAsync(s => s.SubjectCode == "PRE_SUBJECT"));
        Assert.Null(await check.EducationSubjects.SingleOrDefaultAsync(s => s.SubjectCode == "POST_SUBJECT"));

        StudentMovement? m = await check.StudentMovements.FindAsync(movementId);
        Assert.NotNull(m);
        Assert.Equal(MovementType.Internal, m.MovementType);
        Assert.Equal("1BAC-2", m.ToSection);
        Assert.Single(await check.AuditLog
            .Where(a => a.Reason == $"تصحيح تاريخي {request.SchoolYear} ({StudentMovementCorrection.Operation}): {request.Reason}")
            .ToListAsync());
    }

    [Fact]
    public async Task ReusingConsumedConfirmationFails()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var (studentId, movementId, _) = await SeedAsync(database);
        var harness = new Harness(database);

        StudentMovementCorrectionRequest request = await harness.CaptureLatestAsync(movementId);
        request = request with
        {
            ProposedNotes = "First attempt",
            EnrollmentExplicitlyReviewed = true,
            Reason = "Single use confirmation test",
        };

        using PendingCorrection pending = harness.Execution.Prepare(StudentMovementCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);

        await confirmed.ExecuteAsync(ct => harness.Service.CorrectHistoricalMovementAsync(request, ct));

        // Replay attempt fails
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            confirmed.ExecuteAsync(ct => harness.Service.CorrectHistoricalMovementAsync(request, ct)));
    }

    [Fact]
    public async Task NestedActiveConfirmationIsRefused()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var (studentId, movementId, _) = await SeedAsync(database);
        var harness = new Harness(database);

        StudentMovementCorrectionRequest request = await harness.CaptureLatestAsync(movementId);
        request = request with
        {
            ProposedNotes = "Nested test",
            EnrollmentExplicitlyReviewed = true,
            Reason = "Outer confirmation",
        };

        using PendingCorrection pending1 = harness.Execution.Prepare(StudentMovementCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed1 = pending1.Confirm(request.Reason);

        using PendingCorrection pending2 = harness.Execution.Prepare(StudentMovementCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed2 = pending2.Confirm(request.Reason);

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await confirmed1.ExecuteAsync(async ct =>
            {
                // Attempt to nest another confirmed correction while first is active
                await confirmed2.ExecuteAsync(token => Task.CompletedTask, ct);
            });
        });
    }

    private static async Task<(InvalidOperationException Ex, int MovementId, int StudentId)> PostCompletionMutationFailsAtFinalCommitAsync(
        ImportBatchTestDatabase database, string hostileSql)
    {
        var (studentId, movementId, _) = await SeedAsync(database);
        var harness = new Harness(database);
        StudentMovementCorrectionRequest request = await harness.CaptureLatestAsync(movementId);
        request = request with
        {
            ProposedMovementType = MovementType.Internal,
            ProposedFromSection = "1BAC-1",
            ProposedToSection = "1BAC-2",
            ProposedStudentSection = "1BAC-2",
            ProposedStudentStatus = StudentStatus.Active,
            EnrollmentExplicitlyReviewed = true,
            Reason = "Authorized historical latest movement correction - Post completion tamper test",
        };

        using PendingCorrection pending = harness.Execution.Prepare(StudentMovementCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
        bool hostileReached = false;

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await confirmed.ExecuteAsync(async ct =>
            {
                await harness.Unit.ExecuteAsync(async token =>
                {
                    await harness.Service.CorrectHistoricalMovementAsync(request, token);

                    await using DbContextLease lease = harness.Scope.Lease();
                    await lease.Context.Database.ExecuteSqlRawAsync(
                        hostileSql.Replace("{MOVEMENT_ID}", movementId.ToString(CultureInfo.InvariantCulture))
                            .Replace("{STUDENT_ID}", studentId.ToString(CultureInfo.InvariantCulture)),
                        token);
                    hostileReached = true;
                }, ct);
            });
        });

        Assert.True(hostileReached, "Hostile mutation must reach the post-completion phase.");
        return (ex, movementId, studentId);
    }

    [Theory]
    [InlineData("UPDATE student_movements SET movement_type = 'departure' WHERE id = {MOVEMENT_ID}")]
    [InlineData("UPDATE student_movements SET from_section = 'OTHER' WHERE id = {MOVEMENT_ID}")]
    [InlineData("UPDATE student_movements SET to_section = 'OTHER' WHERE id = {MOVEMENT_ID}")]
    [InlineData("UPDATE student_movements SET movement_date = '2024-09-01' WHERE id = {MOVEMENT_ID}")]
    [InlineData("UPDATE student_movements SET notes = 'Hacked note' WHERE id = {MOVEMENT_ID}")]
    [InlineData("UPDATE student_movements SET cycle_code = 'college' WHERE id = {MOVEMENT_ID}")]
    [InlineData("UPDATE student_movements SET created_at = '2024-01-01T00:00:00.000Z' WHERE id = {MOVEMENT_ID}")]
    [InlineData("UPDATE student_movements SET updated_at = '2026-11-06T05:00:00.000Z' WHERE id = {MOVEMENT_ID}")]
    [InlineData("UPDATE student_movements SET deleted_at = '2026-11-06T01:00:00.000Z' WHERE id = {MOVEMENT_ID}")]
    public async Task PostCompletionTargetMovementMutationsFailAtFinalCommitAndRollBack(string hostileSql)
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var (ex, movementId, _) = await PostCompletionMutationFailsAtFinalCommitAsync(database, hostileSql);
        Assert.Contains("movement", ex.Message, StringComparison.OrdinalIgnoreCase);

        var harness = new Harness(database);
        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        StudentMovement row = await check.StudentMovements.SingleAsync(m => m.Id == movementId);
        Assert.Equal("Arrival raw note", row.Notes);
    }

    [Fact]
    public async Task PostCompletionTargetMovementSchoolYearMutationFailsAtCompositeFkAndRollsBack()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var (_, movementId, _) = await SeedAsync(database);
        var harness = new Harness(database);
        StudentMovementCorrectionRequest request = await harness.CaptureLatestAsync(movementId);
        request = request with
        {
            ProposedMovementType = MovementType.Internal,
            ProposedFromSection = "1BAC-1",
            ProposedToSection = "1BAC-2",
            ProposedStudentSection = "1BAC-2",
            ProposedStudentStatus = StudentStatus.Active,
            EnrollmentExplicitlyReviewed = true,
            Reason = "Authorized historical latest movement correction - Post completion FK tamper test",
        };

        using PendingCorrection pending = harness.Execution.Prepare(StudentMovementCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);

        Microsoft.Data.Sqlite.SqliteException ex = await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(async () =>
        {
            await confirmed.ExecuteAsync(async ct =>
            {
                await harness.Unit.ExecuteAsync(async token =>
                {
                    await harness.Service.CorrectHistoricalMovementAsync(request, token);
                    await using DbContextLease lease = harness.Scope.Lease();
                    await lease.Context.Database.ExecuteSqlInterpolatedAsync(
                        $"UPDATE student_movements SET school_year = '2023/2024' WHERE id = {movementId}",
                        token);
                }, ct);
            });
        });

        Assert.Contains("FOREIGN KEY constraint failed", ex.Message, StringComparison.OrdinalIgnoreCase);

        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        StudentMovement row = await check.StudentMovements.SingleAsync(m => m.Id == movementId);
        Assert.Equal("Arrival raw note", row.Notes);
        Assert.Equal(HistoricalYear, row.SchoolYear);
    }

    [Theory]
    [InlineData("UPDATE students SET full_name = 'Hacked Name' WHERE id = {STUDENT_ID}")]
    [InlineData("UPDATE students SET section = 'OTHER' WHERE id = {STUDENT_ID}")]
    [InlineData("UPDATE students SET status = 'dropout' WHERE id = {STUDENT_ID}")]
    [InlineData("UPDATE students SET updated_at = '2026-11-06T05:00:00.000Z' WHERE id = {STUDENT_ID}")]
    [InlineData("UPDATE students SET deleted_at = '2026-11-06T01:00:00.000Z' WHERE id = {STUDENT_ID}")]
    public async Task PostCompletionTargetStudentMutationsFailAtFinalCommitAndRollBack(string hostileSql)
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var (ex, _, studentId) = await PostCompletionMutationFailsAtFinalCommitAsync(database, hostileSql);
        Assert.Contains("student", ex.Message, StringComparison.OrdinalIgnoreCase);

        var harness = new Harness(database);
        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        Student row = await check.Students.SingleAsync(s => s.Id == studentId);
        Assert.Equal("Ahmed Test", row.FullName);
    }

    [Fact]
    public async Task PostCompletionAuditTamperingFailsAtFinalCommit()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var (ex, _, _) = await PostCompletionMutationFailsAtFinalCommitAsync(
            database,
            "UPDATE audit_log SET reason = 'TAMPERED' WHERE entity_type = 'StudentMovement' AND reason LIKE '%Authorized%'");
        Assert.Contains("audit", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PostCompletionAuditTimeMutationFailsAtFinalCommit()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var (ex, _, _) = await PostCompletionMutationFailsAtFinalCommitAsync(
            database,
            "UPDATE audit_log SET utc_at = '2024-01-01T00:00:00.000Z' WHERE entity_type = 'StudentMovement' AND reason LIKE '%Authorized%'");
        Assert.Contains("audit", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PostCompletionExtraAuditFailsAtFinalCommit()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var (ex, movementId, _) = await PostCompletionMutationFailsAtFinalCommitAsync(
            database,
            "INSERT INTO audit_log (utc_at, actor_user_id, action, entity_type, entity_id, cycle_code, reason) VALUES ('2026-11-06T01:00:00.000Z', 7, 'Updated', 'StudentMovement', '{MOVEMENT_ID}', 'qualifiant', 'Hostile extra audit')");
        Assert.Contains("audit", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<(InvalidOperationException Ex, int MovementId, int StudentId)> BeforeCompletionAuditTamperFailsAsync(
        ImportBatchTestDatabase database, string hostileSql, params object[] hostileParameters)
    {
        var (studentId, movementId, _) = await SeedAsync(database);
        var hookClock = new HookClock(new TickingClock(
            new DateTimeOffset(2026, 11, 5, 12, 0, 0, TimeSpan.Zero), TimeSpan.FromSeconds(1)));
        var harness = new Harness(database, clock: hookClock);
        StudentMovementCorrectionRequest request = await harness.CaptureLatestAsync(movementId);
        request = request with
        {
            ProposedMovementType = MovementType.Internal,
            ProposedFromSection = "1BAC-1",
            ProposedToSection = "1BAC-2",
            ProposedStudentSection = "1BAC-2",
            ProposedStudentStatus = StudentStatus.Active,
            EnrollmentExplicitlyReviewed = true,
            Reason = BeforeCompletionReason,
        };

        bool hostileReached = false;
        hookClock.OnRead = () =>
        {
            if (hostileReached || !harness.Scope.HasActiveUnit)
            {
                return;
            }

            using DbContextLease lease = harness.Scope.Lease();
            Pencil2DbContext context = lease.Context;
            EntityEntry<AuditLogEntry>? auditEntry = context.ChangeTracker.Entries<AuditLogEntry>()
                .FirstOrDefault(e => e.State == EntityState.Unchanged
                    && e.Entity.Id > 0
                    && e.Entity.EntityType == nameof(StudentMovement));
            if (auditEntry is null)
            {
                return;
            }

            object[] parameters = new object[hostileParameters.Length + 1];
            parameters[0] = auditEntry.Entity.Id;
            hostileParameters.CopyTo(parameters, 1);
            context.Database.ExecuteSqlRaw(hostileSql.Replace("{AUDIT_ID}", "{0}"), parameters);
            auditEntry.Reload();
            hostileReached = true;
        };

        InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.CorrectAsync(request));
        Assert.True(hostileReached, "The hostile audit tamper must reach before completion.");
        return (ex, movementId, studentId);
    }

    [Fact]
    public async Task BeforeCompletionAuditPayloadTamperCannotRedefineExpectations()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var (ex, movementId, _) = await BeforeCompletionAuditTamperFailsAsync(
            database,
            "UPDATE audit_log SET before_json = {1}, after_json = {1} WHERE id = {AUDIT_ID}",
            "{\"forged\":true}");
        Assert.Contains("audit", ex.Message, StringComparison.OrdinalIgnoreCase);

        var harness = new Harness(database);
        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        StudentMovement row = await check.StudentMovements.SingleAsync(m => m.Id == movementId);
        Assert.Equal("Arrival raw note", row.Notes);
        Assert.Equal(MovementType.Arrival, row.MovementType);
        Assert.Empty(await check.AuditLog
            .Where(a => a.Reason == $"تصحيح تاريخي {HistoricalYear} ({StudentMovementCorrection.Operation}): {BeforeCompletionReason}")
            .ToListAsync());
    }

    [Fact]
    public async Task BeforeCompletionAuditTimeTamperCannotRedefineExpectations()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var (ex, movementId, _) = await BeforeCompletionAuditTamperFailsAsync(
            database,
            "UPDATE audit_log SET utc_at = '2024-01-01T00:00:00.000Z' WHERE id = {AUDIT_ID}");
        Assert.Contains("audit", ex.Message, StringComparison.OrdinalIgnoreCase);

        var harness = new Harness(database);
        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        StudentMovement row = await check.StudentMovements.SingleAsync(m => m.Id == movementId);
        Assert.Equal("Arrival raw note", row.Notes);
        Assert.Empty(await check.AuditLog
            .Where(a => a.Reason == $"تصحيح تاريخي {HistoricalYear} ({StudentMovementCorrection.Operation}): {BeforeCompletionReason}")
            .ToListAsync());
    }

    [Fact]
    public async Task BeforeCompletionAuditIdentityTamperCannotRedefineExpectations()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var (ex, movementId, _) = await BeforeCompletionAuditTamperFailsAsync(
            database,
            "UPDATE audit_log SET entity_id = '99999' WHERE id = {AUDIT_ID}");
        Assert.Contains("audit", ex.Message, StringComparison.OrdinalIgnoreCase);

        var harness = new Harness(database);
        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        StudentMovement row = await check.StudentMovements.SingleAsync(m => m.Id == movementId);
        Assert.Equal("Arrival raw note", row.Notes);
        Assert.Empty(await check.AuditLog
            .Where(a => a.Reason == $"تصحيح تاريخي {HistoricalYear} ({StudentMovementCorrection.Operation}): {BeforeCompletionReason}")
            .ToListAsync());
    }
}
