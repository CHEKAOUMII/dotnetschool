using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Absences;
using Pencil2.Application.Students;
using Pencil2.Application.Tests.Auth;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Common;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter;

public sealed class AbsencesValidatorClosedYearTests
{
    private const string ActiveYear = "2026/2027";
    private const string ClosedYear = "2025/2026";
    private const string ActorCycle = "C";

    private static readonly ActorContext Principal =
        new(10, ActorCycle, new HashSet<string>(StringComparer.Ordinal) { Roles.Directeur });

    private sealed class ClosedCalendarSnapshot : ISchoolYearCalendarSnapshot
    {
        public bool IsClosed(string schoolYear) =>
            string.Equals(schoolYear, ClosedYear, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class StubStudentRepository : IStudentRepository
    {
        public Task<IReadOnlyList<Student>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Student>>([
                new Student { Code = "ST-1", FullName = "Karim", Section = "1A" }
            ]);

        public Task<IReadOnlyDictionary<string, string>> ListCodeCyclesAsync(string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string> { ["ST-1"] = ActorCycle });

        public Task<(IReadOnlyList<Student> Rows, int Total)> ListPagedAsync(string schoolYear, string cycleCode, int pageSize, int offset, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<Student>> GetActiveCodesAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<Student?> GetByCodeAsync(string code, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<Student?> GetByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<Student>> SearchAsync(string schoolYear, string cycleCode, string name, string className, string code, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<long> InsertAsync(Student student, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<BulkUpsertResult> UpsertBulkAsync(IReadOnlyList<StudentBulkUpsert> items, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateFieldsAsync(long id, string cycleCode, IReadOnlyDictionary<string, object?> fields, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> SoftDeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> SoftDeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<string>> ListSchoolYearsAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<StudentsByStatusResult> GetByStatusAsync(string schoolYear, string cycleCode, string status, string section, string searchTerm, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateStatusBulkAsync(IReadOnlyList<(long StudentId, string Status)> items, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<CodeIndexEntry>> ListCodeIndexAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<StudentMovementRow>> ListMovementsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<MovementStats> GetMovementStatsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<bool> ExistsInAnyCycleAsync(string studentCode, string schoolYear, CancellationToken ct = default) => throw new NotImplementedException();
        public Task InsertMovementAsync(StudentMovement movement, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateSectionAsync(long id, string cycleCode, string section, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateStatusAsync(long id, string cycleCode, StudentStatus status, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<StudentFileRow>> ListFilesByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task SetDocumentStatusAsync(string studentCode, string schoolYear, string cycleCode, string docKey, bool isPresent, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<FilesBulkResult> UpsertFilesBulkAsync(IReadOnlyList<FileUpsertItem> items, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> CountTotalAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string? Gender, int Count)>> CountByGenderAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string? Section, int Count)>> CountBySectionAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string Section, string? Level)>> ListSectionLevelsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
    }

    private sealed class StubAbsenceRepository : IAbsenceRepository
    {
        public Task<IReadOnlyList<AbsenceDto>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AbsenceDto>>([]);
        public Task<IReadOnlyList<AbsenceDto>> GetByStudentIdAsync(long studentId, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<AbsenceDto>> GetByStudentCodeAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<AbsenceDto>> GetBySectionAsync(string section, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpsertAsync(Absence row, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> DeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> DeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<AbsenceStatsDto> GetStatsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<StudentAbsenceSummaryDto>> GetSummaryByStudentAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string StudentCode, string Month, string AbsenceType)>> DistinctKeysByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
    }

    [Fact]
    public async Task ValidateAsyncRejectsRowsWhenYearIsClosed()
    {
        var actor = new StubActorProvider(Principal);
        var guard = new AcademicWriteGuard(actor, new ClosedCalendarSnapshot());
        var validator = new AbsencesValidator(new StubStudentRepository(), new StubAbsenceRepository(), guard);

        var rows = new[]
        {
            new ImportRow(1, new Dictionary<string, string?>
            {
                ["code"] = "ST-1",
                ["full_name"] = "Karim",
                ["month"] = "2025-10",
                ["absence_type"] = "unjustified",
                ["hours"] = "2",
            }),
        };

        var context = new ImportContext(ClosedYear, ActorCycle, "Principal", 10);
        ImportReviewReport report = await validator.ValidateAsync(rows, "absences.xlsx", context);

        Assert.False(report.CanCommit);
        RowReject reject = Assert.Single(report.Rejects);
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, reject.Code);
    }
}
