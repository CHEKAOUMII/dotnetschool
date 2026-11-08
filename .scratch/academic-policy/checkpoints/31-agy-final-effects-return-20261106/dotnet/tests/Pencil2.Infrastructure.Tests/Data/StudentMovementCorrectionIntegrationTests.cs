using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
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
    private const string CurrentSchoolYear = "2025/2026";
    private const string Cycle = "qualifiant";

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
    }

    [Fact]
    public async Task CorrectUpdatesLatestMovementAndStudentWithSingleCompactAudit()
    {
        await using var db = await ImportBatchTestDatabase.CreateAsync();
        var harness = new Harness(db);

        int studentId;
        int movementId;

        await using (var lease = harness.Scope.Lease())
        {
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
            lease.Context.Students.Add(student);

            lease.Context.Sections.Add(new Section { SectionCode = "1BAC-1", SchoolYear = HistoricalYear, CycleCode = Cycle });
            lease.Context.Sections.Add(new Section { SectionCode = "1BAC-2", SchoolYear = HistoricalYear, CycleCode = Cycle });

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
            lease.Context.StudentMovements.Add(movement);

            await lease.Context.SaveChangesAsync();
            studentId = student.Id;
            movementId = movement.Id;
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
                .ToListAsync();

            Assert.Single(audits);
            AuditLogEntry audit = audits[0];
            Assert.DoesNotContain("Arrival raw note", audit.BeforeJson);
            Assert.DoesNotContain("Corrected transfer note", audit.AfterJson);
            Assert.Contains("NotesSha256", audit.BeforeJson);
            Assert.Contains("NotesSha256", audit.AfterJson);
            Assert.Contains("FullStateEvidenceSha256", audit.BeforeJson);
            Assert.Contains("FullStateEvidenceSha256", audit.AfterJson);
            Assert.Contains(op.Name, audit.Reason);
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

        await using (var lease = harness.Scope.Lease())
        {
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
            lease.Context.Students.Add(student);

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
            lease.Context.StudentMovements.Add(movement);

            await lease.Context.SaveChangesAsync();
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
        var harness = new Harness(db);

        int movementId;

        await using (var lease = harness.Scope.Lease())
        {
            var student = new Student
            {
                Code = "C1003_SEC",
                FullName = "Section Check Student",
                SchoolYear = HistoricalYear,
                CycleCode = Cycle,
                Section = "1BAC-1",
                Status = StudentStatus.Active,
                Level = "1BAC",
                SchoolName = "Lycee",
            };
            lease.Context.Students.Add(student);

            var m = new StudentMovement
            {
                StudentId = student.Id,
                MovementType = MovementType.Arrival,
                MovementDate = new DateOnly(2024, 9, 10),
                SchoolYear = HistoricalYear,
                CycleCode = Cycle,
            };
            lease.Context.StudentMovements.Add(m);
            await lease.Context.SaveChangesAsync();

            movementId = m.Id;
        }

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
        var harness = new Harness(db);

        int studentId;
        int movementId;
        DateTime originalStudentUpdatedAt;

        await using (var lease = harness.Scope.Lease())
        {
            var student = new Student
            {
                Code = "C1004_UNCH",
                FullName = "Fatima Test",
                SchoolYear = HistoricalYear,
                CycleCode = Cycle,
                Section = "1BAC-1",
                Status = StudentStatus.Active,
                Level = "1BAC",
                SchoolName = "Lycee",
            };
            lease.Context.Students.Add(student);

            var movement = new StudentMovement
            {
                StudentId = student.Id,
                MovementType = MovementType.Internal,
                FromSection = "1BAC-A",
                ToSection = "1BAC-1",
                MovementDate = new DateOnly(2024, 9, 10),
                Notes = "Old note",
                SchoolYear = HistoricalYear,
                CycleCode = Cycle,
            };
            lease.Context.StudentMovements.Add(movement);

            await lease.Context.SaveChangesAsync();
            studentId = student.Id;
            movementId = movement.Id;
            originalStudentUpdatedAt = student.UpdatedAt;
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

        await using (var lease = harness.Scope.Lease())
        {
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
            lease.Context.Students.Add(student);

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
            lease.Context.StudentMovements.Add(movement);

            await lease.Context.SaveChangesAsync();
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

        await using (var lease = harness.Scope.Lease())
        {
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
            lease.Context.Students.Add(student);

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
            lease.Context.StudentMovements.AddRange(m1, m2);
            await lease.Context.SaveChangesAsync();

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

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => confirmed.ExecuteAsync(token => harness.Service.CorrectHistoricalMovementAsync(request, token)));

        Assert.Contains("not the latest live movement", ex.Message);
    }

    [Fact]
    public async Task CorrectRefusesProposedDateCrossingOlderMovementOrder()
    {
        await using var db = await ImportBatchTestDatabase.CreateAsync();
        var harness = new Harness(db);

        int latestMovementId;

        await using (var lease = harness.Scope.Lease())
        {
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
            lease.Context.Students.Add(student);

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
                SchoolYear = HistoricalYear,
                CycleCode = Cycle,
            };
            lease.Context.StudentMovements.AddRange(m1, m2);
            await lease.Context.SaveChangesAsync();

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
    public async Task CorrectRefusesConcurrentModificationOfStudent()
    {
        await using var db = await ImportBatchTestDatabase.CreateAsync();
        var harness = new Harness(db);

        int studentId;
        int movementId;

        await using (var lease = harness.Scope.Lease())
        {
            var student = new Student
            {
                Code = "C1008_TAMPER",
                FullName = "Original Name",
                SchoolYear = HistoricalYear,
                CycleCode = Cycle,
                Section = "1BAC-1",
                Status = StudentStatus.Active,
                Level = "1BAC",
                SchoolName = "Lycee",
            };
            lease.Context.Students.Add(student);

            var movement = new StudentMovement
            {
                StudentId = student.Id,
                MovementType = MovementType.Arrival,
                MovementDate = new DateOnly(2024, 9, 10),
                SchoolYear = HistoricalYear,
                CycleCode = Cycle,
            };
            lease.Context.StudentMovements.Add(movement);

            await lease.Context.SaveChangesAsync();
            studentId = student.Id;
            movementId = movement.Id;
        }

        StudentMovementCorrectionRequest request = await harness.CaptureLatestAsync(movementId);

        // Concurrent update to student full name
        await using (var lease = harness.Scope.Lease())
        {
            var s = await lease.Context.Students.FindAsync(studentId);
            s!.FullName = "Concurrent Changed Name";
            await lease.Context.SaveChangesAsync();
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

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => confirmed.ExecuteAsync(token => harness.Service.CorrectHistoricalMovementAsync(request, token)));

        Assert.Contains("student record was modified concurrently", ex.Message);
    }

    [Fact]
    public async Task CorrectRefusesTimelineDriftWithAddedMovement()
    {
        await using var db = await ImportBatchTestDatabase.CreateAsync();
        var harness = new Harness(db);

        int studentId;
        int movementId;

        await using (var lease = harness.Scope.Lease())
        {
            var student = new Student
            {
                Code = "C1009_TIMELINE",
                FullName = "Timeline Test",
                SchoolYear = HistoricalYear,
                CycleCode = Cycle,
                Section = "1BAC-1",
                Status = StudentStatus.Active,
                Level = "1BAC",
                SchoolName = "Lycee",
            };
            lease.Context.Students.Add(student);

            var movement = new StudentMovement
            {
                StudentId = student.Id,
                MovementType = MovementType.Arrival,
                MovementDate = new DateOnly(2024, 9, 10),
                SchoolYear = HistoricalYear,
                CycleCode = Cycle,
            };
            lease.Context.StudentMovements.Add(movement);

            await lease.Context.SaveChangesAsync();
            studentId = student.Id;
            movementId = movement.Id;
        }

        StudentMovementCorrectionRequest request = await harness.CaptureLatestAsync(movementId);

        // Concurrently insert an older movement for the same student
        await using (var lease = harness.Scope.Lease())
        {
            var older = new StudentMovement
            {
                StudentId = studentId,
                MovementType = MovementType.Internal,
                MovementDate = new DateOnly(2024, 9, 1),
                SchoolYear = HistoricalYear,
                CycleCode = Cycle,
            };
            lease.Context.StudentMovements.Add(older);
            await lease.Context.SaveChangesAsync();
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

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => confirmed.ExecuteAsync(token => harness.Service.CorrectHistoricalMovementAsync(request, token)));

        Assert.Contains("timeline was modified concurrently", ex.Message);
    }
}
