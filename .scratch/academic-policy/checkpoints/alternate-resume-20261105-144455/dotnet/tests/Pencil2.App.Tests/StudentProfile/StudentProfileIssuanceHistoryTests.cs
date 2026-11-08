using Pencil2.App.StudentProfile;
using Pencil2.Application.Issuance;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Issuance;
using Xunit;

namespace Pencil2.App.Tests.StudentProfile;

public sealed class StudentProfileIssuanceHistoryTests
{
    private sealed class StubIssuanceStore(IReadOnlyList<CalculationIssuanceRecord> records) : ICalculationIssuanceStore
    {
        public Task<CalculationIssuanceRecord> PrepareAsync(CalculationIssuanceRecord record, CancellationToken ct = default) =>
            Task.FromResult(record);

        public Task MarkSubmittedAsync(int id, string? destination = null, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task MarkCancelledAsync(int id, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task MarkFailedAsync(int id, string failureReason, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task<CalculationIssuanceRecord?> GetByIdAsync(int id, CancellationToken ct = default) =>
            Task.FromResult(records.FirstOrDefault(r => r.Id == id));

        public Task<CalculationIssuanceRecord?> GetByKeyAsync(string issuanceKey, CancellationToken ct = default) =>
            Task.FromResult(records.FirstOrDefault(r => r.IssuanceKey == issuanceKey));

        public Task<IReadOnlyList<CalculationIssuanceRecord>> ListByStudentAsync(string studentCode, string? documentSchoolYear = null, CancellationToken ct = default)
        {
            IEnumerable<CalculationIssuanceRecord> query = records.Where(r => r.StudentCode == studentCode);
            if (!string.IsNullOrWhiteSpace(documentSchoolYear))
            {
                query = query.Where(r => r.DocumentSchoolYear == documentSchoolYear);
            }
            return Task.FromResult<IReadOnlyList<CalculationIssuanceRecord>>(query.OrderByDescending(r => r.PreparedAt).ToList());
        }
    }

    [Fact]
    public async Task LoadPopulatesRecordsAndExtractsStoredSnapshotDetails()
    {
        AcademicGradingSnapshot snapshot = new(
            DocumentSchoolYear: "2024/2025",
            DataSchoolYear: "2024/2025",
            CycleCode: CycleCodes.Qualifiant,
            StudentCode: "ST_HIST_1",
            StudentName: "التلميذ المرجعي",
            RuleSetId: 5,
            RuleRevision: 1,
            Algorithm: "default",
            ReferenceDate: "2025-07-31",
            ReferenceDateSource: "year_end_default",
            ReferenceDateLabel: "31/07/2025 (افتراضي)",
            GeneralAverage: 16.5,
            Term1Average: 16.0,
            Term2Average: 17.0,
            SubjectCount: 2,
            SubjectAverages: new Dictionary<string, double> { ["الرياضيات"] = 18.0, ["الفيزياء"] = 15.0 },
            PassingText: "ناجح بميزة حسن جدا",
            Mention: "حسن جدا",
            IsBlank: false,
            IsLegacy: false,
            Incomplete: false,
            OfficialExportBlocked: false,
            MetadataStatus: "complete",
            MetadataCode: null);

        var (json, hash) = AcademicGradingSnapshot.SerializeAndHash(snapshot);

        CalculationIssuanceRecord record = new()
        {
            Id = 1,
            IssuanceKey = "ISS-2024-2025-ABC12345",
            DocumentSchoolYear = "2024/2025",
            DataSchoolYear = "2024/2025",
            CycleCode = CycleCodes.Qualifiant,
            StudentCode = "ST_HIST_1",
            StudentName = "التلميذ المرجعي",
            GeneralAverage = 16.5,
            Term1Average = 16.0,
            Term2Average = 17.0,
            RuleRevision = 1,
            Algorithm = "default",
            Status = CalculationIssuanceStatus.Submitted,
            Destination = "Printer_Room_1",
            GradingSnapshotJson = json,
            GradingSnapshotHash = hash,
            ActorUserId = "1",
            ActorName = "admin",
            PreparedAt = new DateTime(2025, 7, 31, 10, 0, 0, DateTimeKind.Utc),
            SubmittedAt = new DateTime(2025, 7, 31, 10, 0, 5, DateTimeKind.Utc),
        };

        StubIssuanceStore store = new([record]);
        StudentProfileIssuanceHistoryViewModel vm = new(store, "ST_HIST_1", "2024/2025", "التلميذ المرجعي");

        await vm.LoadAsync();

        Assert.Single(vm.Records);
        Assert.NotNull(vm.SelectedRecord);
        Assert.Equal("ISS-2024-2025-ABC12345", vm.SelectedRecord.IssuanceKey);
        Assert.NotNull(vm.SelectedSnapshot);
        Assert.Equal(16.5, vm.SelectedSnapshot.GeneralAverage);
        Assert.Equal(2, vm.StoredSubjectAverages.Count);
        Assert.Equal(18.0, vm.StoredSubjectAverages.First(x => x.Key == "الرياضيات").Value);
        Assert.Equal("تم الإرسال للطابعة", StudentProfileIssuanceHistoryViewModel.FormatStatusLabel(vm.SelectedRecord.Status));
    }

    [Fact]
    public async Task EmptyHistoryDisplaysHelpfulMessage()
    {
        StubIssuanceStore store = new([]);
        StudentProfileIssuanceHistoryViewModel vm = new(store, "ST_NO_RECORDS", "2025/2026");

        await vm.LoadAsync();

        Assert.Empty(vm.Records);
        Assert.Null(vm.SelectedRecord);
        Assert.Null(vm.SelectedSnapshot);
        Assert.Contains("لا توجد سجلات", vm.StatusMessage);
    }
}
