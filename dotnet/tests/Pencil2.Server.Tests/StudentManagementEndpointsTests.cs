using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Students;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Identity;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Endpoints;
using Pencil2.Server.Persistence;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class StudentManagementEndpointsTests : IAsyncLifetime
{
    private const string CurrentYear = "2025/2026";
    private const string HistoricalYear = "2024/2025";
    private const string OtherClosedYear = "2023/2024";

    private StudentManagementTestHost _host = null!;

    public async Task InitializeAsync()
    {
        _host = await StudentManagementTestHost.StartAsync();
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task RegisterCrudConcurrencyCycleIsolationArchiveConflictAndIdempotency()
    {
        StudentManagementClient client = _host.CreateClient();
        StudentManagementCallScope principalCollegial = StudentManagementTestHost.Scope(Roles.Directeur, CycleCodes.Collegial, CurrentYear);
        StudentManagementCallScope principalQualifiant = StudentManagementTestHost.Scope(Roles.Directeur, CycleCodes.Qualifiant, CurrentYear);

        // 1. Create student in Collegial
        string createOp = "op-create-" + Guid.NewGuid().ToString("N");
        var createFields = new Dictionary<string, string?>
        {
            ["code"] = "REG-100",
            ["full_name"] = "سلمى العلمي",
            ["family_name"] = "العلمي",
            ["birth_date"] = "2012-05-14",
            ["birth_place"] = "الرباط",
            ["gender"] = "F",
            ["section"] = "1AC-1",
            ["school_name"] = "إعدادية النور",
            ["status"] = StudentStatusCodes.Active,
            ["registration_type"] = "new",
        };
        StudentRegisterSaveRequest createReq = new(CurrentYear, null, createFields);
        StudentRegisterSaveResponse created = await client.SaveStudentAsync(createReq, createOp, principalCollegial);
        Assert.True(created.Success);
        Assert.True(created.StudentId > 0);
        Assert.NotNull(created.UpdatedAt);

        // Idempotent replay with same X-Operation-Id + payload returns same ID without duplicate insert
        StudentRegisterSaveResponse replayed = await client.SaveStudentAsync(createReq, createOp, principalCollegial);
        Assert.Equal(created.StudentId, replayed.StudentId);

        // Reusing X-Operation-Id with different payload -> 409 OPERATION_ID_PAYLOAD_MISMATCH
        Pencil2ApiException mismatchEx = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.SaveStudentAsync(
                new StudentRegisterSaveRequest(CurrentYear, null, new Dictionary<string, string?>(createFields) { ["full_name"] = "اسم مختلف" }),
                createOp,
                principalCollegial));
        Assert.Equal(HttpStatusCode.Conflict, mismatchEx.StatusCode);
        Assert.Equal("OPERATION_ID_PAYLOAD_MISMATCH", mismatchEx.ErrorCode);

        // 2. Detail & CodeIndex in Collegial
        StudentRegisterDetailResponse detail = await client.GetRegisterDetailAsync(CurrentYear, created.StudentId, null, principalCollegial);
        Assert.True(detail.Found);
        Assert.NotNull(detail.Student);
        Assert.Equal("REG-100", detail.Student.Code);
        Assert.Equal("سلمى العلمي", detail.Student.FullName);
        Assert.Equal("العلمي", detail.Student.FamilyName);
        Assert.Equal("2012-05-14", detail.Student.BirthDate);
        Assert.Equal("الرباط", detail.Student.BirthPlace);
        Assert.Equal("F", detail.Student.Gender);
        Assert.Equal("1AC-1", detail.Student.Section);
        Assert.NotNull(detail.Student.UpdatedAt);

        StudentCodeIndexResponse codeIndex = await client.GetCodeIndexAsync(CurrentYear, "REG-100", principalCollegial);
        Assert.Contains(codeIndex.Entries, e => e.Id == created.StudentId && e.Code == "REG-100");
        Assert.True(codeIndex.StudentExistsInAnyCycle);

        // 3. Cycle isolation: invisible in Qualifiant detail and code index, ExistsInAnyCycle = true
        StudentRegisterDetailResponse wrongCycleDetail = await client.GetRegisterDetailAsync(CurrentYear, created.StudentId, "REG-100", principalQualifiant);
        Assert.False(wrongCycleDetail.Found);
        Assert.Null(wrongCycleDetail.Student);
        Assert.True(wrongCycleDetail.ExistsInAnyCycle);

        StudentCodeIndexResponse wrongCycleIndex = await client.GetCodeIndexAsync(CurrentYear, "REG-100", principalQualifiant);
        Assert.DoesNotContain(wrongCycleIndex.Entries, e => e.Code == "REG-100");
        Assert.True(wrongCycleIndex.StudentExistsInAnyCycle);

        // 4. Optimistic concurrency check
        DateTime? staleUpdatedAt = created.UpdatedAt!.Value.AddSeconds(-5);
        Pencil2ApiException concurrentEx = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.SaveStudentAsync(
                new StudentRegisterSaveRequest(
                    CurrentYear,
                    created.StudentId,
                    new Dictionary<string, string?> { ["full_name"] = "تحديث متعارض" },
                    ExpectedUpdatedAt: staleUpdatedAt),
                "op-stale-" + Guid.NewGuid().ToString("N"),
                principalCollegial));
        Assert.Equal("CONCURRENT_CHANGE", concurrentEx.ErrorCode);

        // Valid update with current UpdatedAt succeeds
        StudentRegisterSaveResponse updated = await client.SaveStudentAsync(
            new StudentRegisterSaveRequest(
                CurrentYear,
                created.StudentId,
                new Dictionary<string, string?> { ["full_name"] = "سلمى العلمي المحدثة", ["section"] = "1AC-2" },
                ExpectedUpdatedAt: created.UpdatedAt),
            "op-update-" + Guid.NewGuid().ToString("N"),
            principalCollegial);
        Assert.True(updated.Success);
        Assert.Equal(1, updated.Updated);

        // 5. Archived identity conflict surfaces ARCHIVED_IDENTITY with MatchId
        Pencil2ApiException archiveConflict = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.SaveStudentAsync(
                new StudentRegisterSaveRequest(
                    CurrentYear,
                    null,
                    new Dictionary<string, string?>
                    {
                        ["code"] = StudentManagementTestHost.ArchivedStudentCode,
                        ["full_name"] = "محاولة تعارض الأرشيف",
                    }),
                "op-arch-" + Guid.NewGuid().ToString("N"),
                principalCollegial));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, archiveConflict.StatusCode);
        Assert.Equal(RosterArchiveCodes.IdentityConflict, archiveConflict.ErrorCode);
        Assert.Equal((long)_host.ArchivedStudentId, archiveConflict.Data[StudentManagementClient.ArchiveMatchIdDataKey]);

        // 6. Soft delete removes student from live queries
        StudentRegisterDeleteResponse deleted = await client.DeleteStudentAsync(
            new StudentRegisterDeleteRequest(CurrentYear, created.StudentId),
            "op-del-" + Guid.NewGuid().ToString("N"),
            principalCollegial);
        Assert.True(deleted.Success);
        Assert.Equal(1, deleted.Deleted);

        StudentRegisterDetailResponse afterDelete = await client.GetRegisterDetailAsync(CurrentYear, created.StudentId, null, principalCollegial);
        Assert.False(afterDelete.Found);
    }

    [Fact]
    public async Task RegisterClosedYearRejectsNormalWritesAndAllowsConfirmedHistoricalCorrection()
    {
        StudentManagementClient client = _host.CreateClient();
        StudentManagementCallScope principalHistorical = StudentManagementTestHost.Scope(Roles.Directeur, CycleCodes.Collegial, HistoricalYear);

        // 1. Normal save in closed historical year is refused
        Pencil2ApiException closedSave = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.SaveStudentAsync(
                new StudentRegisterSaveRequest(
                    HistoricalYear,
                    _host.HistoricalStudentId,
                    new Dictionary<string, string?> { ["full_name"] = "تعديل غير مؤكد" },
                    ExpectedUpdatedAt: _host.HistoricalStudentUpdatedAt),
                "op-hist-normal-" + Guid.NewGuid().ToString("N"),
                principalHistorical));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, closedSave.ErrorCode);

        // 2. Normal delete in closed historical year is refused
        Pencil2ApiException closedDel = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.DeleteStudentAsync(
                new StudentRegisterDeleteRequest(HistoricalYear, _host.HistoricalStudentId),
                "op-hist-del-" + Guid.NewGuid().ToString("N"),
                principalHistorical));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, closedDel.ErrorCode);

        // 3. Confirmed historical correction succeeds with single-use token
        Dictionary<string, string?> correctionFields = new(StringComparer.Ordinal)
        {
            ["code"] = StudentManagementTestHost.HistoricalStudentCode,
            ["full_name"] = "التلميذ التاريخي المصحح",
            ["section"] = "1AC-1",
            ["school_year"] = HistoricalYear,
        };
        Dictionary<string, object?> fieldsObj = correctionFields.ToDictionary(kv => kv.Key, kv => (object?)kv.Value, StringComparer.Ordinal);
        CorrectionOperation op = StudentCommandService.CorrectionFor(
            new StudentCorrectionRequest(_host.HistoricalStudentId, HistoricalYear, fieldsObj, _host.HistoricalStudentUpdatedAt, "تصحيح الاسم"),
            CycleCodes.Collegial);

        CorrectionPrepareResponse prepared = await client.PrepareCorrectionAsync(
            new CorrectionPrepareRequest(
                op.Name,
                op.SchoolYear,
                op.CycleCode,
                nameof(Capability.StudentsWrite),
                op.Target.EntityType,
                op.Target.EntityId,
                op.Target.RelatedSection,
                op.Target.InputDigest,
                op.Target.SectionSpecified,
                "تصحيح الاسم"),
            principalHistorical);

        StudentRegisterSaveResponse corrected = await client.SaveStudentAsync(
            new StudentRegisterSaveRequest(
                HistoricalYear,
                _host.HistoricalStudentId,
                correctionFields,
                ExpectedUpdatedAt: _host.HistoricalStudentUpdatedAt,
                ConfirmedCorrection: new ConfirmedCorrectionEnvelope(prepared.Token, "تصحيح الاسم")),
            "op-hist-correct-" + Guid.NewGuid().ToString("N"),
            principalHistorical);
        Assert.True(corrected.Success);
        Assert.Equal(1, corrected.Updated);

        // Token replay with a different X-Operation-Id must fail
        Pencil2ApiException replayEx = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.SaveStudentAsync(
                new StudentRegisterSaveRequest(
                    HistoricalYear,
                    _host.HistoricalStudentId,
                    correctionFields,
                    ExpectedUpdatedAt: _host.HistoricalStudentUpdatedAt,
                    ConfirmedCorrection: new ConfirmedCorrectionEnvelope(prepared.Token, "تصحيح الاسم")),
                "op-hist-replay-" + Guid.NewGuid().ToString("N"),
                principalHistorical));
        Assert.Equal("CORRECTION_TOKEN_REPLAYED", replayEx.ErrorCode);
    }

    [Fact]
    public async Task Neon03StudentCodeIndexDoesNotExposeYearWideCycleData()
    {
        StudentManagementClient client = _host.CreateClient();
        StudentManagementCallScope scope = StudentManagementTestHost.Scope(
            Roles.Directeur, CycleCodes.Collegial, CurrentYear);

        StudentCodeIndexResponse response = await client.GetCodeIndexAsync(
            CurrentYear, StudentManagementTestHost.QualifiantStudentCode, scope);

        Assert.True(response.StudentExistsInAnyCycle);
        Assert.DoesNotContain(response.Entries, entry =>
            entry.Code == StudentManagementTestHost.QualifiantStudentCode);
        Assert.Empty(response.CodeCycles);
    }

    [Fact]
    public async Task Neon03MassarCodeCycleLookupReturnsOnlyRequestedSyntheticCodes()
    {
        StudentManagementClient client = _host.CreateClient();
        StudentManagementCallScope scope = StudentManagementTestHost.Scope(
            Roles.Directeur, CycleCodes.Collegial, CurrentYear);
        StudentCodeCycleLookupRequest request = new(
            CurrentYear,
            [StudentManagementTestHost.QualifiantStudentCode, StudentManagementTestHost.CurrentStudent1Code, "NEON-UNKNOWN-SYNTHETIC"]);

        StudentCodeCycleLookupResponse response =
            await client.GetCodeCycleLookupAsync(request, scope);

        Assert.Equal(StudentManagementTestHost.QualifiantStudentCode, Assert.Single(response.CodesInOtherCycles));
    }

    [Fact]
    public async Task MovementsRecordAtomicUpdatesStudentAndSupportsHistoricalCorrection()
    {
        StudentManagementClient client = _host.CreateClient();
        StudentManagementCallScope principalCurrent = StudentManagementTestHost.Scope(Roles.Directeur, CycleCodes.Collegial, CurrentYear);
        StudentManagementCallScope principalHistorical = StudentManagementTestHost.Scope(Roles.Directeur, CycleCodes.Collegial, HistoricalYear);

        // 1. Atomic internal movement updates student section in same transaction
        StudentMovementRecordResponse recordResp = await client.RecordMovementAsync(
            new StudentMovementRecordRequest(
                CurrentYear,
                StudentManagementTestHost.CurrentStudent1Code,
                MovementTypeCodes.Internal,
                "1AC-1",
                "1AC-2",
                "2026-02-10",
                "انتقال داخلي"),
            "op-mov-" + Guid.NewGuid().ToString("N"),
            principalCurrent);
        Assert.True(recordResp.Success);

        StudentMovementsResponse movements = await client.GetMovementsAsync(CurrentYear, principalCurrent);
        Assert.Contains(movements.Rows, r => r.StudentCode == StudentManagementTestHost.CurrentStudent1Code && r.ToSection == "1AC-2");
        Assert.True(movements.Stats.Internal >= 1);

        StudentRegisterDetailResponse movedStudent = await client.GetRegisterDetailAsync(
            CurrentYear, null, StudentManagementTestHost.CurrentStudent1Code, principalCurrent);
        Assert.Equal("1AC-2", movedStudent.Student?.Section);

        // 2. Foreign-cycle code on record -> 403 Forbidden
        Pencil2ApiException foreignEx = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.RecordMovementAsync(
                new StudentMovementRecordRequest(
                    CurrentYear,
                    StudentManagementTestHost.QualifiantStudentCode,
                    MovementTypeCodes.Internal,
                    "2BAC-1",
                    "2BAC-2",
                    "2026-02-10",
                    null),
                "op-mov-foreign-" + Guid.NewGuid().ToString("N"),
                principalCurrent));
        Assert.Equal(HttpStatusCode.Forbidden, foreignEx.StatusCode);

        // 3. Closed year record refused
        Pencil2ApiException closedEx = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.RecordMovementAsync(
                new StudentMovementRecordRequest(
                    HistoricalYear,
                    StudentManagementTestHost.HistoricalStudentCode,
                    MovementTypeCodes.Departure,
                    "1AC-1",
                    null,
                    "2025-03-01",
                    null),
                "op-mov-closed-" + Guid.NewGuid().ToString("N"),
                principalHistorical));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, closedEx.ErrorCode);

        // 4. Historical movement correction
        StudentMovementCorrectionSnapshotResponse snapResp = await client.GetMovementCorrectionSnapshotAsync(
            _host.HistoricalMovementId, HistoricalYear, principalHistorical);
        StudentMovementCorrectionSnapshot snap = snapResp.Snapshot;
        Assert.True(snap.IsLatestMovement);
        Assert.Contains("1AC-1", snapResp.CanonicalSections);
        Assert.Contains("1AC-2", snapResp.CanonicalSections);

        StudentMovementCorrectionRequest corrReq = new(
            MovementId: snap.MovementId,
            StudentId: snap.StudentId,
            StudentCode: snap.StudentCode,
            SchoolYear: snap.SchoolYear,
            CycleCode: snap.CycleCode,
            ExpectedMovementType: snap.MovementType,
            ExpectedFromSection: snap.FromSection,
            ExpectedToSection: snap.ToSection,
            ExpectedMovementDate: snap.MovementDate,
            ExpectedNotes: snap.Notes,
            ExpectedMovementUpdatedAt: snap.MovementUpdatedAt,
            ProposedMovementType: MovementType.Internal,
            ProposedFromSection: "1AC-1",
            ProposedToSection: "1AC-2",
            ProposedMovementDate: new DateOnly(2025, 2, 15),
            ProposedNotes: "تصحيح حركة تاريخية",
            ExpectedStudentSection: snap.StudentSection,
            ExpectedStudentStatus: snap.StudentStatus,
            ExpectedStudentUpdatedAt: snap.StudentUpdatedAt,
            ProposedStudentSection: "1AC-2",
            ProposedStudentStatus: StudentStatus.Active,
            EnrollmentExplicitlyReviewed: true,
            ExpectedTimelineHash: snap.TimelineHash,
            ExpectedMovementHash: snap.MovementStateHash,
            ExpectedStudentHash: snap.StudentStateHash,
            Reason: "تصحيح قرار القسم");

        CorrectionOperation op = StudentMovementCorrection.For(corrReq, snap.CycleCode);
        CorrectionPrepareResponse prepared = await client.PrepareCorrectionAsync(
            new CorrectionPrepareRequest(
                op.Name,
                op.SchoolYear,
                op.CycleCode,
                nameof(Capability.StudentsWrite),
                op.Target.EntityType,
                op.Target.EntityId,
                op.Target.RelatedSection,
                op.Target.InputDigest,
                op.Target.SectionSpecified,
                corrReq.Reason),
            principalHistorical);

        // Stale hash fails with CONCURRENT_CHANGE
        Pencil2ApiException staleMove = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.CorrectMovementAsync(
                ToMovementHttpRequest(corrReq with { ExpectedMovementHash = "BAD_HASH" }, new ConfirmedCorrectionEnvelope(prepared.Token, corrReq.Reason)),
                "op-mov-stale-" + Guid.NewGuid().ToString("N"),
                principalHistorical));
        Assert.Equal("CORRECTION_TOKEN_MISMATCH", staleMove.ErrorCode);

        StudentMovementCorrectResponse corrResp = await client.CorrectMovementAsync(
            ToMovementHttpRequest(corrReq, new ConfirmedCorrectionEnvelope(prepared.Token, corrReq.Reason)),
            "op-mov-corr-" + Guid.NewGuid().ToString("N"),
            principalHistorical);
        Assert.True(corrResp.Success);

        // Verify persisted movement + student section
        StudentMovementsResponse histMovements = await client.GetMovementsAsync(HistoricalYear, principalHistorical);
        StudentMovementRow updatedRow = Assert.Single(histMovements.Rows, r => r.Id == _host.HistoricalMovementId);
        Assert.Equal("1AC-2", updatedRow.ToSection);
        Assert.Equal("1AC-2", updatedRow.CurrentSection);
    }

    [Fact]
    public async Task StatusQueryBulkUpdateIdempotencyAndClosedYearGuard()
    {
        StudentManagementClient client = _host.CreateClient();
        StudentManagementCallScope principalCurrent = StudentManagementTestHost.Scope(Roles.Directeur, CycleCodes.Collegial, CurrentYear);
        StudentManagementCallScope principalHistorical = StudentManagementTestHost.Scope(Roles.Directeur, CycleCodes.Collegial, HistoricalYear);

        StudentsByStatusResult statusResult = await client.QueryStatusAsync(
            new StudentStatusQueryRequest(CurrentYear, CycleCodes.Collegial),
            principalCurrent);
        Assert.True(statusResult.Summary.Dropouts >= 1);
        Assert.Contains(statusResult.Rows, r => r.Student.Code == StudentManagementTestHost.CurrentDropoutStudentCode);

        string bulkOp = "op-status-" + Guid.NewGuid().ToString("N");
        StudentStatusBulkUpdateRequest bulkReq = new(
            CurrentYear,
            [new StudentStatusBulkItemDto(_host.CurrentDropoutStudentId, StudentStatusCodes.Active)]);

        StudentStatusBulkUpdateResponse updated = await client.BulkUpdateStatusAsync(bulkReq, bulkOp, principalCurrent);
        Assert.Equal(1, updated.Updated);

        // Replay returns cached response
        StudentStatusBulkUpdateResponse replayed = await client.BulkUpdateStatusAsync(bulkReq, bulkOp, principalCurrent);
        Assert.Equal(1, replayed.Updated);

        StudentsByStatusResult afterBulk = await client.QueryStatusAsync(
            new StudentStatusQueryRequest(CurrentYear, CycleCodes.Collegial),
            principalCurrent);
        Assert.DoesNotContain(afterBulk.Rows, r => r.Student.Id == _host.CurrentDropoutStudentId);

        // Closed year bulk update rejected
        Pencil2ApiException closedBulk = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.BulkUpdateStatusAsync(
                new StudentStatusBulkUpdateRequest(
                    HistoricalYear,
                    [new StudentStatusBulkItemDto(_host.HistoricalStudentId, StudentStatusCodes.Dropout)]),
                "op-status-closed-" + Guid.NewGuid().ToString("N"),
                principalHistorical));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, closedBulk.ErrorCode);
    }

    [Fact]
    public async Task FilesListToggleBulkHistoricalCorrectionAndRoleGuards()
    {
        StudentManagementClient client = _host.CreateClient();
        // The former teacher scope is now Spécialiste (full student-management
        // editing, including register, movements and status); retired role slugs
        // carried by a forged session token are denied outright.
        StudentManagementCallScope specialisteCurrent = StudentManagementTestHost.Scope(Roles.Specialiste, CycleCodes.Collegial, CurrentYear);
        StudentManagementCallScope retiredTeacherCurrent = StudentManagementTestHost.Scope("teacher", CycleCodes.Collegial, CurrentYear);
        StudentManagementCallScope retiredViewerCurrent = StudentManagementTestHost.Scope("viewer", CycleCodes.Collegial, CurrentYear);
        StudentManagementCallScope principalHistorical = StudentManagementTestHost.Scope(Roles.Directeur, CycleCodes.Collegial, HistoricalYear);

        // 1. Spécialiste CAN read & write student files
        StudentFilesResponse initialFiles = await client.GetFilesAsync(CurrentYear, specialisteCurrent);
        Assert.Contains(initialFiles.Rows, r => r.Student.Code == StudentManagementTestHost.CurrentStudent1Code);

        StudentFileMutationResponse toggleResp = await client.ToggleFileAsync(
            new StudentFileToggleRequest(CurrentYear, StudentManagementTestHost.CurrentStudent1Code, "birth_cert", true),
            "op-file-toggle-" + Guid.NewGuid().ToString("N"),
            specialisteCurrent);
        Assert.True(toggleResp.Success);

        FilesBulkResult bulkResp = await client.BulkUpsertFilesAsync(
            new StudentFileBulkUpsertRequest(
                CurrentYear,
                [new FileUpsertItem(StudentManagementTestHost.CurrentStudent1Code, CurrentYear, "photos", true)]),
            "op-file-bulk-" + Guid.NewGuid().ToString("N"),
            specialisteCurrent);
        Assert.Equal(1, bulkResp.Applied);

        StudentFilesResponse reloadedFiles = await client.GetFilesAsync(CurrentYear, specialisteCurrent);
        StudentFileRow row = Assert.Single(reloadedFiles.Rows, r => r.Student.Code == StudentManagementTestHost.CurrentStudent1Code);
        Assert.True(row.Docs["birth_cert"]);
        Assert.True(row.Docs["photos"]);
        Assert.Equal(2, row.DocsCount);

        // 1b. Spécialiste also reads the register and movement screens the former
        //     teacher role was denied (full تدبير التلاميذ editing).
        StudentRegisterDetailResponse specialisteDetail = await client.GetRegisterDetailAsync(
            CurrentYear, null, StudentManagementTestHost.CurrentStudent1Code, specialisteCurrent);
        Assert.True(specialisteDetail.Found);
        _ = await client.GetMovementsAsync(CurrentYear, specialisteCurrent);

        // 2. Retired "teacher"/"viewer" role slugs are FORBIDDEN everywhere,
        //    including students-register, students-movement, students-status and file writes.
        Pencil2ApiException teacherRegister = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.GetRegisterDetailAsync(CurrentYear, null, StudentManagementTestHost.CurrentStudent1Code, retiredTeacherCurrent));
        Assert.Equal(HttpStatusCode.Forbidden, teacherRegister.StatusCode);

        Pencil2ApiException teacherMovements = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.GetMovementsAsync(CurrentYear, retiredTeacherCurrent));
        Assert.Equal(HttpStatusCode.Forbidden, teacherMovements.StatusCode);

        Pencil2ApiException teacherStatus = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.QueryStatusAsync(new StudentStatusQueryRequest(CurrentYear), retiredTeacherCurrent));
        Assert.Equal(HttpStatusCode.Forbidden, teacherStatus.StatusCode);

        Pencil2ApiException viewerWrite = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.ToggleFileAsync(
                new StudentFileToggleRequest(CurrentYear, StudentManagementTestHost.CurrentStudent1Code, "birth_cert", false),
                "op-file-viewer-" + Guid.NewGuid().ToString("N"),
                retiredViewerCurrent));
        Assert.Equal(HttpStatusCode.Forbidden, viewerWrite.StatusCode);

        // 4. Historical file correction
        StudentFileCorrectionSnapshot snap = await client.GetFileCorrectionSnapshotAsync(
            HistoricalYear, StudentManagementTestHost.HistoricalStudentCode, "cin_copy", principalHistorical);
        Assert.False(snap.Exists);

        StudentFileCorrectionRequest fileCorrReq = new(
            snap.StudentId,
            snap.StudentCode,
            snap.SchoolYear,
            snap.CycleCode,
            snap.DocKey,
            ProposedIsPresent: true,
            ExpectedUpdatedAt: snap.UpdatedAt,
            ExpectedStateHash: snap.StateHash,
            Reason: "تصحيح وثيقة ملف تلميذ");

        CorrectionOperation op = StudentFileCorrection.For(fileCorrReq, snap.CycleCode);
        CorrectionPrepareResponse prepared = await client.PrepareCorrectionAsync(
            new CorrectionPrepareRequest(
                op.Name,
                op.SchoolYear,
                op.CycleCode,
                nameof(Capability.StudentFilesWrite),
                op.Target.EntityType,
                op.Target.EntityId,
                op.Target.RelatedSection,
                op.Target.InputDigest,
                op.Target.SectionSpecified,
                fileCorrReq.Reason),
            principalHistorical);

        StudentFileMutationResponse fileCorrResp = await client.CorrectFileAsync(
            new StudentFileCorrectHttpRequest(
                fileCorrReq.StudentId,
                fileCorrReq.StudentCode,
                fileCorrReq.SchoolYear,
                fileCorrReq.CycleCode,
                fileCorrReq.DocKey,
                fileCorrReq.ProposedIsPresent,
                fileCorrReq.ExpectedUpdatedAt,
                fileCorrReq.ExpectedStateHash,
                new ConfirmedCorrectionEnvelope(prepared.Token, fileCorrReq.Reason)),
            "op-file-corr-" + Guid.NewGuid().ToString("N"),
            principalHistorical);
        Assert.True(fileCorrResp.Success);

        StudentFileCorrectionSnapshot afterSnap = await client.GetFileCorrectionSnapshotAsync(
            HistoricalYear, StudentManagementTestHost.HistoricalStudentCode, "cin_copy", principalHistorical);
        Assert.True(afterSnap.Exists);
        Assert.True(afterSnap.IsPresent);

        // 5. Session school year mismatch returns SESSION_SCHOOL_YEAR_MISMATCH
        StudentManagementCallScope mismatchScope = StudentManagementTestHost.Scope(Roles.Directeur, CycleCodes.Collegial, OtherClosedYear);
        Pencil2ApiException mismatch = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.GetFilesAsync(CurrentYear, mismatchScope));
        Assert.Equal("SESSION_SCHOOL_YEAR_MISMATCH", mismatch.ErrorCode);
    }

    private static StudentMovementCorrectHttpRequest ToMovementHttpRequest(
        StudentMovementCorrectionRequest r,
        ConfirmedCorrectionEnvelope envelope) =>
        new(
            r.MovementId,
            r.StudentId,
            r.StudentCode,
            r.SchoolYear,
            r.CycleCode,
            r.ExpectedMovementType,
            r.ExpectedFromSection,
            r.ExpectedToSection,
            r.ExpectedMovementDate,
            r.ExpectedNotes,
            r.ExpectedMovementUpdatedAt,
            r.ProposedMovementType,
            r.ProposedFromSection,
            r.ProposedToSection,
            r.ProposedMovementDate,
            r.ProposedNotes,
            r.ExpectedStudentSection,
            r.ExpectedStudentStatus,
            r.ExpectedStudentUpdatedAt,
            r.ProposedStudentSection,
            r.ProposedStudentStatus,
            r.EnrollmentExplicitlyReviewed,
            r.ExpectedTimelineHash,
            r.ExpectedMovementHash,
            r.ExpectedStudentHash,
            envelope);

    private sealed class StudentManagementTestHost : IAsyncDisposable
    {
        public const string CurrentStudent1Code = "STU-CUR-1";
        public const string CurrentDropoutStudentCode = "STU-CUR-DROP";
        public const string ArchivedStudentCode = "STU-CUR-ARCH";
        public const string HistoricalStudentCode = "STU-HIST-1";
        public const string QualifiantStudentCode = "STU-QUAL-1";

        private readonly string _dbPath;
        private readonly WebApplication _app;
        private readonly HttpClient _httpClient;

        private StudentManagementTestHost(string dbPath, WebApplication app, HttpClient httpClient)
        {
            _dbPath = dbPath;
            _app = app;
            _httpClient = httpClient;
        }

        public int CurrentDropoutStudentId { get; private set; }
        public int ArchivedStudentId { get; private set; }
        public int HistoricalStudentId { get; private set; }
        public DateTime HistoricalStudentUpdatedAt { get; private set; }
        public int HistoricalMovementId { get; private set; }

        public StudentManagementClient CreateClient() => new(_httpClient);

        public static StudentManagementCallScope Scope(string role, string cycleCode, string schoolYear) =>
            new(SessionToken: role + "-token", CycleCode: cycleCode, SchoolYear: schoolYear, AppVersion: "0.1.0");

        public static async Task<StudentManagementTestHost> StartAsync()
        {
            string dbPath = Path.Combine(Path.GetTempPath(), $"pencil2-student-mgmt-{Guid.NewGuid():N}.db");
            WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                EnvironmentName = "Development",
                ContentRootPath = AppContext.BaseDirectory,
                ApplicationName = "Pencil2.Server.Tests",
            });
            builder.Logging.SetMinimumLevel(LogLevel.Warning);
            builder.WebHost.UseTestServer();

            builder.Services.Configure<ServerOptions>(options =>
            {
                options.CorrectionSigningKey = "test-signing-key-32-bytes-minimum-len!!";
                options.CorrectionTokenLifetimeMinutes = 10;
            });
            builder.Services.AddSingleton<TimeProvider>(new FixedClock());
            builder.Services.AddSingleton<AmbientCurrentUser>();
            builder.Services.AddSingleton<ICurrentUser>(sp => sp.GetRequiredService<AmbientCurrentUser>());
            builder.Services.AddPencil2Data(dbPath, static () => null, encryptionEnabled: false);
            builder.Services.AddPencil2ServerOperationalPersistence(new StructuredDatabaseOptions
            {
                Provider = DatabaseProvider.Sqlite,
                ConnectionString = dbPath,
            });
            builder.Services.AddSingleton<ISchoolCalendar>(sp => new SchoolCalendar(
                () => sp.GetRequiredService<ISchoolYearCalendarRepository>(),
                sp.GetService<TimeProvider>()));
            builder.Services.AddSingleton<ServerRequestContextAccessor>();
            builder.Services.AddSingleton<ServerActorProvider>();
            builder.Services.AddSingleton<IActorProvider>(sp => sp.GetRequiredService<ServerActorProvider>());
            builder.Services.AddSingleton<ICorrectionSession>(sp => sp.GetRequiredService<ServerActorProvider>());
            builder.Services.AddTransient<IAcademicWriteGuard>(sp => new AcademicWriteGuard(
                sp.GetRequiredService<IActorProvider>(),
                sp.GetRequiredService<ISchoolCalendar>(),
                sp.GetService<TimeProvider>()));
            builder.Services.AddStudentManagementServerServices();
            builder.Services.AddSingleton<IServerCorrectionTokenService, ServerCorrectionTokenService>();
            builder.Services.AddTransient<IdempotencyEndpointFilter>();
            builder.Services.AddExceptionHandler<ApiExceptionHandler>();
            builder.Services.AddProblemDetails();

            WebApplication app = builder.Build();
            app.UseExceptionHandler();
            app.Use(async (context, next) =>
            {
                ServerRequestContextAccessor accessor = context.RequestServices.GetRequiredService<ServerRequestContextAccessor>();
                AmbientCurrentUser ambient = context.RequestServices.GetRequiredService<AmbientCurrentUser>();
                string? token = context.Request.Headers[Pencil2HttpHeaders.SessionToken].FirstOrDefault();
                if (string.IsNullOrWhiteSpace(token))
                {
                    await next(context);
                    return;
                }

                string role = token.EndsWith("-token", StringComparison.Ordinal)
                    ? token[..^"-token".Length]
                    : Roles.Directeur;
                long userId = role switch
                {
                    Roles.Directeur => 10,
                    Roles.Censeur => 11,
                    Roles.Surveillant => 12,
                    Roles.Specialiste => 13,
                    _ => 10,
                };
                string? cycle = context.Request.Headers[Pencil2HttpHeaders.CycleCode].FirstOrDefault();
                string? year = context.Request.Headers[Pencil2HttpHeaders.SchoolYear].FirstOrDefault();
                string? opId = context.Request.Headers[Pencil2HttpHeaders.OperationId].FirstOrDefault();

                OpaqueSessionRecord session = new(
                    token,
                    userId,
                    role,
                    null,
                    role,
                    [CycleCodes.Collegial, CycleCodes.Qualifiant],
                    1,
                    DateTimeOffset.UtcNow,
                    DateTimeOffset.UtcNow.AddHours(1),
                    DateTimeOffset.UtcNow.AddHours(1));

                using IDisposable userScope = ambient.BeginScope(new RequestCurrentUser(userId, role));
                using IDisposable reqScope = accessor.BeginScope(new ServerRequestContext(session, cycle, year, opId));
                await next(context);
            });

            app.MapStudentManagementEndpoints();
            app.MapPost("/api/v1/corrections/prepare", (
                CorrectionPrepareRequest request,
                ServerRequestContextAccessor accessor,
                IServerCorrectionTokenService tokenService) =>
            {
                if (accessor.Current is null)
                {
                    throw new AuthorizationException(AuthorizationErrorCodes.AuthRequired, "Authentication is required.");
                }

                Capability cap = request.CapabilityName switch
                {
                    nameof(Capability.StudentsWrite) => Capability.StudentsWrite,
                    nameof(Capability.StudentFilesWrite) => Capability.StudentFilesWrite,
                    _ => throw new BusinessRuleException("Unsupported capability.", "INVALID_CAPABILITY"),
                };
                CorrectionOperation op = new(
                    request.OperationName.Trim(),
                    request.SchoolYear.Trim(),
                    request.CycleCode.Trim(),
                    cap,
                    new CorrectionTarget(
                        request.EntityType.Trim(),
                        request.EntityId.Trim(),
                        string.IsNullOrWhiteSpace(request.RelatedSection) ? null : request.RelatedSection.Trim(),
                        string.IsNullOrWhiteSpace(request.InputDigest) ? null : request.InputDigest.Trim(),
                        request.SectionSpecified));
                return Results.Ok(tokenService.Prepare(op, request.Reason ?? string.Empty));
            });

            await app.StartAsync();
            StudentManagementTestHost host = new(dbPath, app, app.GetTestClient());
            await host.SeedAsync();
            return host;
        }

        private async Task SeedAsync()
        {
            DbContextOptions<Pencil2DbContext> unguardedOptions = new DbContextOptionsBuilder<Pencil2DbContext>()
                .UseSqlite($"Data Source={_dbPath}")
                .Options;
            await using (Pencil2DbContext db = new(unguardedOptions, _app.Services.GetRequiredService<TimeProvider>(), SystemCurrentUser.Instance))
            {
                await db.Database.EnsureCreatedAsync();

                IDbContextFactory<ServerOperationalDbContext> opFactory = _app.Services.GetRequiredService<IDbContextFactory<ServerOperationalDbContext>>();
                await using (ServerOperationalDbContext opDb = await opFactory.CreateDbContextAsync())
                {
                    await opDb.EnsureOperationalSchemaAsync();
                }

                db.Cycles.AddRange(
                    new Cycle { Code = CycleCodes.Collegial, LabelAr = "الثانوي الإعدادي", SortOrder = 1, IsActive = true },
                    new Cycle { Code = CycleCodes.Qualifiant, LabelAr = "الثانوي التأهيلي", SortOrder = 2, IsActive = true });
                db.EducationLevels.AddRange(
                    new EducationLevel { LevelCode = "1AC", CycleCode = CycleCodes.Collegial, LabelAr = "الأولى إعدادي", SortOrder = 1, IsActive = true },
                    new EducationLevel { LevelCode = "2BAC", CycleCode = CycleCodes.Qualifiant, LabelAr = "الثانية بكالوريا", SortOrder = 1, IsActive = true });
                db.Sections.AddRange(
                    SectionRow("1AC-1", CurrentYear, CycleCodes.Collegial, "1AC"),
                    SectionRow("1AC-2", CurrentYear, CycleCodes.Collegial, "1AC"),
                    SectionRow("2BAC-1", CurrentYear, CycleCodes.Qualifiant, "2BAC"),
                    SectionRow("1AC-1", HistoricalYear, CycleCodes.Collegial, "1AC"),
                    SectionRow("1AC-2", HistoricalYear, CycleCodes.Collegial, "1AC"));
                db.SchoolYears.AddRange(
                    new SchoolYearRow
                    {
                        SchoolYear = CurrentYear,
                        StartDate = new DateOnly(2025, 8, 1),
                        EndDate = new DateOnly(2026, 7, 31),
                        State = SchoolYearState.Active,
                    },
                    new SchoolYearRow
                    {
                        SchoolYear = HistoricalYear,
                        StartDate = new DateOnly(2024, 8, 1),
                        EndDate = new DateOnly(2025, 7, 31),
                        State = SchoolYearState.Closed,
                        ClosedAt = new DateTime(2025, 8, 1, 0, 0, 0, DateTimeKind.Utc),
                    });

                Student cur1 = StudentRow(CurrentStudent1Code, "أحمد الحالي", CurrentYear, CycleCodes.Collegial, "1AC-1", StudentStatus.Active);
                Student curDrop = StudentRow(CurrentDropoutStudentCode, "كريم المنقطع", CurrentYear, CycleCodes.Collegial, "1AC-1", StudentStatus.Dropout);
                Student curArch = StudentRow(ArchivedStudentCode, "سعيد المؤرشف", CurrentYear, CycleCodes.Collegial, "1AC-1", StudentStatus.Active);
                curArch.ArchivedAt = new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc);
                Student qual1 = StudentRow(QualifiantStudentCode, "نادية التأهيلي", CurrentYear, CycleCodes.Qualifiant, "2BAC-1", StudentStatus.Active);
                Student hist1 = StudentRow(HistoricalStudentCode, "يوسف التاريخي", HistoricalYear, CycleCodes.Collegial, "1AC-1", StudentStatus.Active);

                db.Students.AddRange(cur1, curDrop, curArch, qual1, hist1);
                await db.SaveChangesAsync();

                CurrentDropoutStudentId = curDrop.Id;
                ArchivedStudentId = curArch.Id;
                HistoricalStudentId = hist1.Id;
                HistoricalStudentUpdatedAt = hist1.UpdatedAt;

                StudentMovement histMov = new()
                {
                    StudentId = hist1.Id,
                    MovementType = MovementType.Internal,
                    FromSection = "1AC-1",
                    ToSection = "1AC-1",
                    MovementDate = new DateOnly(2025, 2, 10),
                    Notes = "حركة أولية",
                    SchoolYear = HistoricalYear,
                    CycleCode = CycleCodes.Collegial,
                };
                db.StudentMovements.Add(histMov);
                await db.SaveChangesAsync();
                HistoricalMovementId = histMov.Id;
            }

            ISchoolCalendar calendar = _app.Services.GetRequiredService<ISchoolCalendar>();
            await calendar.RefreshAsync();
        }

        public async ValueTask DisposeAsync()
        {
            _httpClient.Dispose();
            await _app.DisposeAsync();
            SqliteConnection.ClearAllPools();
            if (File.Exists(_dbPath))
            {
                File.Delete(_dbPath);
            }
        }

        private static Section SectionRow(string code, string year, string cycle, string level) => new()
        {
            SectionCode = code,
            RawName = code,
            NormalizedName = code.ToLowerInvariant(),
            CycleCode = cycle,
            LevelCode = level,
            SchoolYear = year,
            IsActive = true,
        };

        private static Student StudentRow(string code, string name, string year, string cycle, string section, StudentStatus status) => new()
        {
            Code = code,
            FullName = name,
            NormalizedFullName = LookupNormalizer.Normalize(name),
            Section = section,
            Level = cycle == CycleCodes.Qualifiant ? "2BAC" : "1AC",
            SchoolName = "Test School",
            SchoolYear = year,
            Status = status,
            RegistrationType = "new",
            CycleCode = cycle,
        };

        private sealed class FixedClock : TimeProvider
        {
            public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

            public override DateTimeOffset GetUtcNow() => new(2026, 3, 15, 12, 0, 0, TimeSpan.Zero);
        }
    }
}
