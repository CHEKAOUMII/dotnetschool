using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Students;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Pencil2.Infrastructure.Tests.ImportCenter;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Students;

public sealed class RosterArchiveAndLetterCorrectionTests
{
    private const string Year = "2026/2027";
    private const string Cycle = "qualifiant";
    private static readonly DateOnly WrittenOn = new(2026, 9, 8);

    [Fact]
    public async Task Neon03ArchivedStudentLookupCannotCrossEducationCycle()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        var student = new Student
        {
            Code = "NEON-ARCHIVED-SYNTHETIC",
            FullName = "تلميذ مؤرشف اصطناعي",
            SchoolYear = Year,
            CycleCode = Cycle,
            BirthPlace = "فاس",
            ArchivedAt = new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc),
        };
        var currentStudent = new Student
        {
            Code = "NEON-CURRENT-SYNTHETIC",
            FullName = "تلميذ حالي اصطناعي",
            SchoolYear = Year,
            CycleCode = Cycle,
            BirthPlace = "مكناس",
        };
        await using (Pencil2DbContext seed = db.Open())
        {
            seed.Students.AddRange(student, currentStudent);
            await seed.SaveChangesAsync();
            await seed.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE students SET status = {" active "} WHERE id = {student.Id}");
        }

        RosterArchiveService archive = ArchiveService(db);

        RosterArchiveCandidate? sameCycle = await archive.FindStudentByCodeAsync(
            student.Code, Year, Cycle);
        RosterArchiveCandidate? otherCycle = await archive.FindStudentByCodeAsync(
            student.Code, Year, CycleCodes.Collegial);
        RosterArchiveCandidate? current = await archive.FindStudentByCodeAsync(
            currentStudent.Code, Year, Cycle);

        Assert.NotNull(sameCycle);
        Assert.Equal(student.Id, sameCycle!.Id);
        Assert.True(sameCycle.Active);
        Assert.Equal(sameCycle, Assert.Single((await archive.ListStudentsAsync(Year, Cycle, RosterListScope.Archived)).Rows));
        Assert.Null(otherCycle);
        Assert.Null(current);
    }

    [Fact]
    public async Task ArchivingHidesTheCurrentRosterAndKeepsHistoryAndIdentity()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        int studentId;
        int teacherId;
        await using (Pencil2DbContext seed = db.Open())
        {
            var student = new Student
            {
                Code = "A100", FullName = "تلميذ محفوظ", SchoolYear = Year, CycleCode = Cycle, BirthPlace = "فاس",
            };
            var teacher = new Teacher
            {
                FullName = "أستاذ محفوظ", Ppr = "123456", SchoolYear = Year, Active = true,
            };
            seed.Students.Add(student);
            seed.Teachers.Add(teacher);
            await seed.SaveChangesAsync();
            studentId = student.Id;
            teacherId = teacher.Id;
            seed.StudentMovements.Add(new StudentMovement
            {
                StudentId = studentId, SchoolYear = Year, CycleCode = Cycle,
                MovementType = MovementType.Arrival, MovementDate = WrittenOn,
            });
            await seed.SaveChangesAsync();
            seed.Absences.Add(new Absence
            {
                StudentId = studentId, StudentCode = "A100", SchoolYear = Year, CycleCode = Cycle,
                Month = "2026-10", AbsenceType = AbsenceType.Unjustified, Days = 2,
            });
            await seed.SaveChangesAsync();
            seed.Set<EducationSubject>().Add(new EducationSubject { SubjectCode = "MATH", LabelAr = "رياضيات", IsActive = true });
            await seed.SaveChangesAsync();
            seed.Set<GradeRecord>().Add(new GradeRecord
            {
                SchoolYear = Year, CycleCode = Cycle, StudentId = studentId, StudentCode = "A100",
                Subject = "MATH", Grade = 12, Semester = "1",
            });
            await seed.SaveChangesAsync();
            seed.TeacherCycleAffiliations.Add(new TeacherCycleAffiliation
            {
                TeacherId = teacherId, SchoolYear = Year, CycleCode = Cycle,
                Source = AffiliationSource.Manual, IsActive = true,
            });
            await seed.SaveChangesAsync();
            seed.Set<TeacherTeachingAssignment>().Add(new TeacherTeachingAssignment
            {
                TeacherId = teacherId, SchoolYear = Year, CycleCode = Cycle, Source = "manual",
                IsActive = true, Confidence = AssignmentConfidence.Confirmed,
                DecisionSource = AssignmentDecisionSource.ManualAssignment,
            });
            await seed.SaveChangesAsync();
        }

        RosterArchiveService archive = ArchiveService(db);
        RosterArchiveResult studentResult = await archive.ArchiveStudentAsync(new RosterArchiveRequest(studentId, Year, Cycle, null));
        RosterArchiveResult again = await archive.ArchiveStudentAsync(new RosterArchiveRequest(studentId, Year, Cycle, null));
        RosterArchiveResult teacherResult = await archive.ArchiveTeacherAsync(new RosterArchiveRequest(teacherId, Year, Cycle, null));

        Assert.Equal(RosterArchiveStatus.Archived, studentResult.Status);
        Assert.Equal(RosterArchiveStatus.AlreadyArchived, again.Status);
        Assert.Equal(RosterArchiveStatus.Archived, teacherResult.Status);
        Assert.Equal(RosterArchiveStatus.NotFound, (await archive.ArchiveStudentAsync(
            new RosterArchiveRequest(studentId, Year, "college", null))).Status);

        RosterArchiveCandidate archivedTeacher = Assert.Single(
            (await archive.ListTeachersAsync(Year, Cycle, RosterListScope.Archived)).Rows);
        Assert.Equal(teacherId, archivedTeacher.Id);
        Assert.Equal("123456", archivedTeacher.Identifier);
        Assert.True(archivedTeacher.Active);
        Assert.Empty((await archive.ListTeachersAsync(Year, Cycle, RosterListScope.Current)).Rows);
        Assert.Empty((await archive.ListTeachersAsync(Year, CycleCodes.Collegial, RosterListScope.Archived)).Rows);

        var students = new EfStudentRepository(db.Factory, ambient: db.Scope);
        Assert.DoesNotContain(await students.ListByYearAsync(Year, Cycle), row => row.Id == studentId);
        Student? stored = await students.GetByIdAsync(studentId, Cycle);
        Assert.NotNull(stored);
        Assert.Null(stored.DeletedAt);
        Assert.NotNull(stored.ArchivedAt);
        Assert.Equal("تلميذ محفوظ", stored.FullName);

        BulkUpsertResult skipped = await students.UpsertBulkAsync(
            [new StudentBulkUpsert(new Student
            {
                Code = "A100", FullName = "اسم جديد", SchoolYear = Year, CycleCode = Cycle,
            }, null)],
            Cycle);
        Assert.Equal(RosterArchiveCodes.IdentityConflict, Assert.Single(skipped.Skipped).Reason);
        Assert.Equal(studentId, Assert.Single(skipped.Skipped).MatchId);
        await Assert.ThrowsAsync<RosterArchiveException>(() => students.UpdateFieldsAsync(
            studentId, Cycle, new Dictionary<string, object?> { ["full_name"] = "صامت" }));
        await Assert.ThrowsAsync<RosterArchiveException>(() => new EfGradeStore(db.Factory, db.Scope).SaveManyAsync(
            [new GradeRecord
            {
                SchoolYear = Year, CycleCode = Cycle, StudentCode = "A100", Subject = "MATH", Grade = 15, Semester = "1",
            }],
            null));

        var teachers = new EfTeacherRepository(db.Factory, db.Scope);
        Assert.Empty(teachers.ListActiveForCycle(Year, Cycle));
        Teacher? teacherRow = teachers.Find(teacherId);
        Assert.NotNull(teacherRow);
        Assert.True(teacherRow.Active);
        Assert.Null(teacherRow.DeletedAt);
        Assert.NotNull(teacherRow.ArchivedAt);
        Assert.Equal("أستاذ محفوظ", Assert.Single(await new EfAssignmentReviewRepository(db.Factory, db.Scope)
            .ListForTeacherAsync(teacherId, Year)).TeacherName);
        var duplicate = new Teacher { FullName = "آخر", Ppr = "123456", SchoolYear = Year, Active = true };
        var conflict = Assert.Throws<RosterArchiveException>(() => teachers.Add(duplicate));
        Assert.Equal(teacherId, conflict.MatchId);
        Assert.NotNull(conflict.ArchivedAt);

        var imports = new EfTeacherImportStore(db.Factory, db.Scope);
        duplicate.Ppr = " 123456 ";
        var importConflict = await Assert.ThrowsAsync<RosterArchiveException>(() => imports.AddAsync(duplicate));
        Assert.Equal(conflict.MatchId, importConflict.MatchId);
        Assert.Equal(conflict.ArchivedAt, importConflict.ArchivedAt);
        Assert.Equal(conflict.Message, importConflict.Message);

        var archived = new Teacher { Id = teacherId, SchoolYear = Year, FullName = "Archived", Ppr = null };
        Assert.Throws<RosterArchiveException>(() => teachers.Update(archived));
        await Assert.ThrowsAsync<RosterArchiveException>(() => imports.UpdateAsync(archived));

        await using Pencil2DbContext read = db.Open();
        Assert.Null((await read.StudentMovements.SingleAsync()).DeletedAt);
        Assert.Equal(2, (await read.Absences.SingleAsync()).Days);
        Assert.Equal(12, (await read.Set<GradeRecord>().SingleAsync()).Grade);
        Assert.Equal("تلميذ محفوظ", (await read.Students.SingleAsync(row => row.Id == studentId)).FullName);
        var audit = await read.AuditLog.SingleAsync(row =>
            row.Action == AuditAction.Archived
            && row.EntityType == nameof(Student)
            && row.EntityId == studentId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(nameof(Student), audit.EntityType);
        Assert.Equal(Cycle, audit.CycleCode);
        Assert.DoesNotContain("تلميذ محفوظ", audit.AfterJson);
    }

    [Fact]
    public async Task CorrectionReplacesAuthorityAndKeepsTheOriginalDispatch()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        StudentTransfer transfer = LetterTransfer(MovementType.Arrival, "T000000001");
        await using (Pencil2DbContext seed = db.Open())
        {
            seed.StudentTransfers.Add(transfer);
            await seed.SaveChangesAsync();
        }

        SchoolFileCorrespondenceService service = Letters(db);
        Guid batch = await service.PrepareAsync(new SchoolFileLetterRequest(
            Year, MovementType.Arrival, [transfer.Id], "REQ-01", WrittenOn, false));
        DateOnly sent = WrittenOn.AddDays(1);
        await service.RecordDispatchAsync(Year, MovementType.Arrival, batch, "OUT-01", sent);
        SchoolFileLetter original = Assert.Single((await service.ListAsync(Year, MovementType.Arrival)).Letters);

        SchoolFileCorrectionResult corrected = await service.CorrectAsync(new SchoolFileCorrectionRequest(
            Year, MovementType.Arrival, original.Id, original.UpdatedAt, "REQ-02", WrittenOn.AddDays(2)));
        Assert.Equal(SchoolFileCorrectionStatus.Saved, corrected.Status);
        Assert.Equal(original.Id, corrected.SupersedesLetterId);

        SchoolFileCorrespondenceRegister register = await service.ListAsync(Year, MovementType.Arrival);
        SchoolFileLetter previous = Assert.Single(register.Letters, letter => letter.Id == original.Id);
        SchoolFileLetter successor = Assert.Single(register.Letters, letter => letter.Id == corrected.LetterId);
        Assert.False(previous.IsAuthoritative);
        Assert.Equal(sent, previous.DispatchedOn);
        Assert.Equal("OUT-01", previous.DispatchReference);
        Assert.Equal("REQ-01", previous.Reference);
        Assert.True(successor.IsAuthoritative);
        Assert.Equal(SchoolFileLetterIssuanceKind.Correction, successor.IssuanceKind);
        Assert.Equal(original.Id, successor.SupersedesLetterId);
        Assert.Equal("REQ-02", successor.Reference);
        Assert.Null(successor.DispatchedOn);
        Assert.Null(successor.ReceivedOn);
        Assert.Equal(SchoolFileLetterEdition.Correction, register.Versions.Single(version => version.LetterId == successor.Id).Edition);
        await Assert.ThrowsAsync<StudentValidationException>(() => service.RecordDispatchAsync(
            Year, MovementType.Arrival, batch, "OUT-02", sent.AddDays(1)));
        await Assert.ThrowsAsync<StudentValidationException>(() => service.RecordReceiptAsync(
            Year, original.Id, "IN-01", sent.AddDays(1)));

        await service.RecordDispatchAsync(Year, MovementType.Arrival, successor.BatchId, "OUT-02", WrittenOn.AddDays(3));
        Guid renewed = await service.PrepareAsync(new SchoolFileLetterRequest(
            Year, MovementType.Arrival, [transfer.Id], "REQ-03", WrittenOn.AddDays(4), true));
        SchoolFileLetter renewal = Assert.Single((await service.ListAsync(Year, MovementType.Arrival)).Letters, letter => letter.BatchId == renewed);
        Assert.True(renewal.IsAuthoritative);
        Assert.Equal(SchoolFileLetterIssuanceKind.Renewal, renewal.IssuanceKind);
        Assert.Equal(successor.Id, renewal.SupersedesLetterId);
        SchoolFileCorrespondenceRegister afterRenewal = await service.ListAsync(Year, MovementType.Arrival);
        Assert.False(afterRenewal.Letters.Single(letter => letter.Id == successor.Id).IsAuthoritative);
        Assert.Equal(sent, afterRenewal.Letters.Single(letter => letter.Id == original.Id).DispatchedOn);
        Assert.Equal("OUT-01", afterRenewal.Letters.Single(letter => letter.Id == original.Id).DispatchReference);
    }

    [Fact]
    public async Task RepeatedCorrectionConflictsAndAFailedInsertRestoresAuthority()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        StudentTransfer transfer = LetterTransfer(MovementType.Departure, "T000000009");
        await using (Pencil2DbContext seed = db.Open())
        {
            seed.StudentTransfers.Add(transfer);
            await seed.SaveChangesAsync();
        }

        SchoolFileCorrespondenceService first = Letters(db, new AmbientDbScope(db.Factory));
        Guid batch = await first.PrepareAsync(new SchoolFileLetterRequest(
            Year, MovementType.Departure, [transfer.Id], "SEND-01", WrittenOn, false, "EXT-01", WrittenOn.AddDays(-1)));
        int letterId = Assert.Single((await first.ListAsync(Year, MovementType.Departure)).Letters).Id;
        SchoolFileCorrespondenceService second = Letters(db, new AmbientDbScope(db.Factory));
        Task<SchoolFileCorrectionResult>[] races =
        [
            first.CorrectAsync(new SchoolFileCorrectionRequest(Year, MovementType.Departure, letterId, null, "SEND-02", WrittenOn.AddDays(1), "EXT-01", WrittenOn.AddDays(-1))),
            second.CorrectAsync(new SchoolFileCorrectionRequest(Year, MovementType.Departure, letterId, null, "SEND-03", WrittenOn.AddDays(1), "EXT-01", WrittenOn.AddDays(-1))),
        ];
        SchoolFileCorrectionResult[] results = await Task.WhenAll(races);
        Assert.Equal(1, results.Count(result => result.Status == SchoolFileCorrectionStatus.Saved));
        Assert.Equal(1, results.Count(result => result.Status == SchoolFileCorrectionStatus.Conflict));
        await using (Pencil2DbContext read = db.Open())
        {
            Assert.Equal(1, await read.SchoolFileLetters.CountAsync(letter => letter.TransferId == transfer.Id && letter.IsAuthoritative));
        }

        await using ImportBatchTestDatabase failed = await ImportBatchTestDatabase.CreateAsync();
        StudentTransfer other = LetterTransfer(MovementType.Arrival, "T000000010");
        await using (Pencil2DbContext seed = failed.Open())
        {
            seed.StudentTransfers.Add(other);
            await seed.SaveChangesAsync();
            await seed.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER fail_correction_insert BEFORE INSERT ON school_file_letters
                WHEN NEW.reference = 'FAIL-INSERT'
                BEGIN
                    SELECT RAISE(ABORT, 'forced insert failure');
                END;
                """);
        }

        SchoolFileCorrespondenceService service = Letters(failed);
        await service.PrepareAsync(new SchoolFileLetterRequest(
            Year, MovementType.Arrival, [other.Id], "KEEP-01", WrittenOn, false));
        await service.RecordDispatchAsync(Year, MovementType.Arrival,
            Assert.Single((await service.ListAsync(Year, MovementType.Arrival)).Letters).BatchId, "OUT-09", WrittenOn.AddDays(1));
        SchoolFileLetter kept = Assert.Single((await service.ListAsync(Year, MovementType.Arrival)).Letters);
        await Assert.ThrowsAnyAsync<DbUpdateException>(() => service.CorrectAsync(new SchoolFileCorrectionRequest(
            Year, MovementType.Arrival, kept.Id, kept.UpdatedAt, "FAIL-INSERT", WrittenOn.AddDays(2))));
        await using Pencil2DbContext after = failed.Open();
        SchoolFileLetter restored = await after.SchoolFileLetters.SingleAsync();
        Assert.True(restored.IsAuthoritative);
        Assert.Equal("KEEP-01", restored.Reference);
        Assert.Equal("OUT-09", restored.DispatchReference);
        Assert.Equal(WrittenOn.AddDays(1), restored.DispatchedOn);
    }

    [Fact]
    public async Task RenewalUsesTheAuthoritativeArrivalAndUnresolvedLettersStayUncorrected()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        StudentTransfer transfer = LetterTransfer(MovementType.Arrival, "T000000011");
        await using (Pencil2DbContext seed = db.Open())
        {
            seed.StudentTransfers.Add(transfer);
            await seed.SaveChangesAsync();
        }

        SchoolFileCorrespondenceService service = Letters(db);
        Guid batch = await service.PrepareAsync(new SchoolFileLetterRequest(
            Year, MovementType.Arrival, [transfer.Id], "ARR-01", WrittenOn, false));
        DateOnly sent = WrittenOn.AddDays(1);
        await service.RecordDispatchAsync(Year, MovementType.Arrival, batch, "OUT-11", sent);
        Guid renewed = await service.PrepareAsync(new SchoolFileLetterRequest(
            Year, MovementType.Arrival, [transfer.Id], "ARR-02", sent.AddDays(1), true));
        SchoolFileCorrespondenceRegister register = await service.ListAsync(Year, MovementType.Arrival);
        SchoolFileLetter current = Assert.Single(register.Letters, letter => letter.BatchId == renewed);
        SchoolFileLetter previous = Assert.Single(register.Letters, letter => letter.BatchId == batch);
        Assert.True(current.IsAuthoritative);
        Assert.Null(current.ReceivedOn);
        Assert.False(previous.IsAuthoritative);
        Assert.Equal(sent, previous.DispatchedOn);
        Assert.Empty((await service.ListUnresolvedAsync(Year, MovementType.Arrival)).Transfers);

        await using (Pencil2DbContext edit = db.Open())
        {
            SchoolFileLetter row = await edit.SchoolFileLetters.SingleAsync(letter => letter.Id == current.Id);
            row.IsAuthoritative = false;
            // Ambiguous legacy copies have no inferred predecessor.
            row.SupersedesLetterId = null;
            row.IssuanceKind = SchoolFileLetterIssuanceKind.Initial;
            await edit.SaveChangesAsync();
        }

        SchoolFileCorrectionResult unresolved = await service.CorrectAsync(new SchoolFileCorrectionRequest(
            Year, MovementType.Arrival, current.Id, null, "ARR-03", sent.AddDays(2)));
        Assert.Equal(SchoolFileCorrectionStatus.Unresolved, unresolved.Status);
        Assert.Equal(transfer.Id, Assert.Single((await service.ListUnresolvedAsync(Year, MovementType.Arrival)).Transfers).TransferId);
        Assert.False(await service.AdoptUnresolvedAsync(Year, MovementType.Departure, previous.Id, previous.UpdatedAt));
        Assert.False(await service.AdoptUnresolvedAsync(Year, MovementType.Arrival, previous.Id, previous.UpdatedAt.AddDays(-1)));
        Assert.True(await service.AdoptUnresolvedAsync(Year, MovementType.Arrival, previous.Id, previous.UpdatedAt));
        Assert.Empty((await service.ListUnresolvedAsync(Year, MovementType.Arrival)).Transfers);
        Assert.False(await service.AdoptUnresolvedAsync(Year, MovementType.Arrival, current.Id, current.UpdatedAt));
        Guid manualRenewal = await service.PrepareAsync(new SchoolFileLetterRequest(
            Year, MovementType.Arrival, [transfer.Id], "ARR-04", sent.AddDays(3), true));
        var updated = await service.ListAsync(Year, MovementType.Arrival);
        Assert.Equal(previous.Id, Assert.Single(updated.Letters, letter => letter.BatchId == manualRenewal).SupersedesLetterId);
    }

    private static RosterArchiveService ArchiveService(ImportBatchTestDatabase db)
    {
        var actor = new PrincipalActor();
        var guard = new AcademicWriteGuard(actor, () => PermissiveSchoolYearCalendarSnapshot.Instance, new FixedClock());
        return new RosterArchiveService(new EfRosterArchiveStore(db.Scope), db.Unit, actor, guard, new FixedClock());
    }

    private static SchoolFileCorrespondenceService Letters(ImportBatchTestDatabase db, AmbientDbScope? scope = null)
    {
        AmbientDbScope ambient = scope ?? db.Scope;
        var actor = new PrincipalActor();
        var guard = new AcademicWriteGuard(actor, () => PermissiveSchoolYearCalendarSnapshot.Instance, new FixedClock());
        return new SchoolFileCorrespondenceService(
            new EfSchoolFileLetterStore(ambient), new EfStudentTransferStore(ambient, new EfUnitOfWork(ambient)),
            new EfUnitOfWork(ambient), actor, guard);
    }

    private static StudentTransfer LetterTransfer(MovementType direction, string code) => new()
    {
        StudentCode = code, GivenName = "تلميذ", FamilyName = "تجريبي", CycleCode = Cycle, SchoolYear = Year,
        Direction = direction, TransferDate = WrittenOn.AddDays(-3), TransferType = "تحويل فردي",
        OriginSchool = direction == MovementType.Arrival ? "المؤسسة الأولى" : "مدرسة الاختبار",
        ReceivingSchool = direction == MovementType.Departure ? "مؤسسة الاستقبال" : "مدرسة الاختبار",
    };

    private sealed class PrincipalActor : IActorProvider
    {
        public ActorContext Current { get; } = new(7, Cycle, new HashSet<string> { Roles.Directeur });
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
    }
}
