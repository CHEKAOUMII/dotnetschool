using Pencil2.App.StudentProfile;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Issuance;
using Pencil2.Application.Auth;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Issuance;
using Xunit;

namespace Pencil2.App.Tests.StudentProfile;

public sealed class StudentProfileIssuanceHistoryTests
{
    private sealed class ActorProvider : IActorProvider
    {
        public ActorContext Current { get; } = new(7, CycleCodes.Qualifiant, new HashSet<string> { Roles.Directeur }, "history-reader");
    }

    private sealed class StubIssuanceStore(IReadOnlyList<CalculationIssuanceRecord> records) : ICalculationIssuanceStore
    {
        public int AuthorizedListCallCount { get; private set; }
        public Task<CalculationIssuanceRecord> PrepareAsync(CalculationIssuanceRecord record, CancellationToken ct = default) =>
            Task.FromResult(record);

        public Task<CalculationIssuanceRecord> MarkSubmittedAsync(int id, string? destination = null, CancellationToken ct = default) =>
            Task.FromResult(records.Single(r => r.Id == id));

        public Task<CalculationIssuanceRecord> MarkCancelledAsync(int id, CancellationToken ct = default) =>
            Task.FromResult(records.Single(r => r.Id == id));

        public Task<CalculationIssuanceRecord> MarkFailedAsync(int id, string failureReason, CancellationToken ct = default) =>
            Task.FromResult(records.Single(r => r.Id == id));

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

        public Task<CalculationIssuanceRecord?> AuthorizedGetByIdAsync(int id, Pencil2.Application.Auth.ActorContext? actor, string? expectedCycleCode = null, CancellationToken ct = default)
        {
            if (actor is null)
            {
                return Task.FromResult<CalculationIssuanceRecord?>(null);
            }

            CalculationIssuanceRecord? record = records.FirstOrDefault(r => r.Id == id);
            if (record is null || !string.Equals(record.CycleCode, actor.CycleCode, StringComparison.Ordinal))
            {
                return Task.FromResult<CalculationIssuanceRecord?>(null);
            }

            return Task.FromResult<CalculationIssuanceRecord?>(record);
        }

        public Task<CalculationIssuanceRecord?> AuthorizedGetByKeyAsync(string issuanceKey, Pencil2.Application.Auth.ActorContext? actor, string? expectedCycleCode = null, CancellationToken ct = default)
        {
            if (actor is null)
            {
                return Task.FromResult<CalculationIssuanceRecord?>(null);
            }

            CalculationIssuanceRecord? record = records.FirstOrDefault(r => r.IssuanceKey == issuanceKey);
            if (record is null || !string.Equals(record.CycleCode, actor.CycleCode, StringComparison.Ordinal))
            {
                return Task.FromResult<CalculationIssuanceRecord?>(null);
            }

            return Task.FromResult<CalculationIssuanceRecord?>(record);
        }

        public Task<IReadOnlyList<CalculationIssuanceRecord>> AuthorizedListByStudentAsync(string studentCode, Pencil2.Application.Auth.ActorContext? actor, string? documentSchoolYear = null, CancellationToken ct = default)
        {
            AuthorizedListCallCount++;
            if (actor is null)
            {
                return Task.FromResult<IReadOnlyList<CalculationIssuanceRecord>>([]);
            }

            IEnumerable<CalculationIssuanceRecord> query = records.Where(r =>
                r.StudentCode == studentCode && string.Equals(r.CycleCode, actor.CycleCode, StringComparison.Ordinal));
            if (!string.IsNullOrWhiteSpace(documentSchoolYear))
            {
                query = query.Where(r => r.DocumentSchoolYear == documentSchoolYear);
            }

            return Task.FromResult<IReadOnlyList<CalculationIssuanceRecord>>(query.OrderByDescending(r => r.PreparedAt).ToList());
        }

        public Task<CalculationIssuanceRecord> AuthorizedPrepareAsync(CalculationIssuanceRecord record, Pencil2.Application.Auth.ActorContext? actor, CancellationToken ct = default) =>
            Task.FromResult(record);

        public Task<CalculationIssuanceRecord> AuthorizedMarkSubmittedAsync(int id, string? destination, Pencil2.Application.Auth.ActorContext? actor, CancellationToken ct = default) =>
            MarkSubmittedAsync(id, destination, ct);

        public Task<CalculationIssuanceRecord> AuthorizedMarkCancelledAsync(int id, Pencil2.Application.Auth.ActorContext? actor, CancellationToken ct = default) =>
            MarkCancelledAsync(id, ct);

        public Task<CalculationIssuanceRecord> AuthorizedMarkFailedAsync(int id, string failureReason, Pencil2.Application.Auth.ActorContext? actor, CancellationToken ct = default) =>
            MarkFailedAsync(id, failureReason, ct);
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
            RuleSetId = 5,
            RuleRevision = 1,
            Algorithm = "default",
            ReferenceDate = new DateOnly(2025, 7, 31),
            ReferenceDateSource = "year_end_default",
            ReferenceDateLabel = "31/07/2025 (افتراضي)",
            PassingText = "ناجح بميزة حسن جدا",
            Mention = "حسن جدا",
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
        StudentProfileIssuanceHistoryViewModel vm = new(store, new RecordingErrorSink(), "ST_HIST_1", "2024/2025", "التلميذ المرجعي", actor: new ActorProvider());

        await vm.LoadAsync();

        Assert.Single(vm.Records);
        Assert.Equal(1, store.AuthorizedListCallCount);
        Assert.NotNull(vm.SelectedRecord);
        Assert.Equal("ISS-2024-2025-ABC12345", vm.SelectedRecord.IssuanceKey);
        Assert.NotNull(vm.SelectedSnapshot);
        Assert.True(vm.IsSnapshotVerified);
        Assert.Equal(16.5, vm.SelectedSnapshot.GeneralAverage);
        Assert.Equal(2, vm.StoredSubjectAverages.Count);
        Assert.Equal(18.0, vm.StoredSubjectAverages.First(x => x.Key == "الرياضيات").Value);
        Assert.Equal("تم الإرسال للطابعة", StudentProfileIssuanceHistoryViewModel.FormatStatusLabel(vm.SelectedRecord.Status));
    }

    [Fact]
    public void HashMismatchOrMismatchedHeaderIsNotShownAsVerifiedEvidence()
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
            SubjectAverages: new Dictionary<string, double> { ["الرياضيات"] = 18.0 },
            PassingText: "ناجح",
            Mention: "حسن",
            IsBlank: false,
            IsLegacy: false,
            Incomplete: false,
            OfficialExportBlocked: false,
            MetadataStatus: "complete",
            MetadataCode: null);

        var (json, hash) = AcademicGradingSnapshot.SerializeAndHash(snapshot);

        // Tampered hash
        CalculationIssuanceRecord tamperedHash = new()
        {
            Id = 1,
            IssuanceKey = "ISS-TAMPERED",
            DocumentSchoolYear = "2024/2025",
            DataSchoolYear = "2024/2025",
            CycleCode = CycleCodes.Qualifiant,
            StudentCode = "ST_HIST_1",
            StudentName = "التلميذ المرجعي",
            GeneralAverage = 16.5,
            Term1Average = 16.0,
            Term2Average = 17.0,
            RuleSetId = 5,
            RuleRevision = 1,
            Algorithm = "default",
            ReferenceDate = new DateOnly(2025, 7, 31),
            ReferenceDateSource = "year_end_default",
            ReferenceDateLabel = "31/07/2025 (افتراضي)",
            PassingText = "ناجح",
            Mention = "حسن",
            Status = CalculationIssuanceStatus.Submitted,
            GradingSnapshotJson = json,
            GradingSnapshotHash = "0000000000000000000000000000000000000000000000000000000000000000",
            ActorUserId = "1",
            PreparedAt = new DateTime(2025, 7, 31, 10, 0, 0, DateTimeKind.Utc),
        };

        StubIssuanceStore store = new([tamperedHash]);
        StudentProfileIssuanceHistoryViewModel vm = new(store, new RecordingErrorSink(), "ST_HIST_1", "2024/2025", "التلميذ المرجعي", actor: new ActorProvider());
        vm.SelectedRecord = tamperedHash;
        Assert.Null(vm.SelectedSnapshot);
        Assert.False(vm.IsSnapshotVerified);
        Assert.NotNull(vm.SnapshotErrorMessage);
        Assert.Contains("بصمة", vm.SnapshotErrorMessage, StringComparison.Ordinal);

        // Mismatched header (record claims different general average than snapshot)
        CalculationIssuanceRecord mismatched = new()
        {
            Id = 2,
            IssuanceKey = "ISS-MISMATCHED",
            DocumentSchoolYear = "2024/2025",
            DataSchoolYear = "2024/2025",
            CycleCode = CycleCodes.Qualifiant,
            StudentCode = "ST_HIST_1",
            StudentName = "التلميذ المرجعي",
            GeneralAverage = 5.0,
            Term1Average = 16.0,
            Term2Average = 17.0,
            RuleSetId = 5,
            RuleRevision = 1,
            Algorithm = "default",
            ReferenceDate = new DateOnly(2025, 7, 31),
            ReferenceDateSource = "year_end_default",
            ReferenceDateLabel = "31/07/2025 (افتراضي)",
            PassingText = "ناجح",
            Mention = "حسن",
            Status = CalculationIssuanceStatus.Submitted,
            GradingSnapshotJson = json,
            GradingSnapshotHash = hash,
            ActorUserId = "1",
            PreparedAt = new DateTime(2025, 7, 31, 10, 0, 0, DateTimeKind.Utc),
        };

        vm.SelectedRecord = mismatched;
        Assert.Null(vm.SelectedSnapshot);
        Assert.False(vm.IsSnapshotVerified);
        Assert.NotNull(vm.SnapshotErrorMessage);
        Assert.Contains("لا تطابق", vm.SnapshotErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EmptyHistoryDisplaysHelpfulMessage()
    {
        StubIssuanceStore store = new([]);
        StudentProfileIssuanceHistoryViewModel vm = new(store, new RecordingErrorSink(), "ST_NO_RECORDS", "2025/2026", actor: new ActorProvider());

        await vm.LoadAsync();

        Assert.Empty(vm.Records);
        Assert.Null(vm.SelectedRecord);
        Assert.Null(vm.SelectedSnapshot);
        Assert.Contains("لا توجد سجلات", vm.StatusMessage);
    }

    [Fact]
    public void CorruptSnapshotPayloadWithMatchingCorruptHashIsNotVerified()
    {
        string corruptJson = "{ corrupt json payload";
        string corruptHash = Convert.ToHexStringLower(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(corruptJson)));
        CalculationIssuanceRecord record = new()
        {
            Id = 3,
            IssuanceKey = "ISS-CORRUPT",
            DocumentSchoolYear = "2024/2025",
            DataSchoolYear = "2024/2025",
            CycleCode = CycleCodes.Qualifiant,
            StudentCode = "ST_HIST_1",
            StudentName = "التلميذ المرجعي",
            Status = CalculationIssuanceStatus.Submitted,
            GradingSnapshotJson = corruptJson,
            GradingSnapshotHash = corruptHash,
            ActorUserId = "1",
            PreparedAt = new DateTime(2025, 7, 31, 10, 0, 0, DateTimeKind.Utc),
        };

        StubIssuanceStore store = new([record]);
        StudentProfileIssuanceHistoryViewModel vm = new(store, new RecordingErrorSink(), "ST_HIST_1", "2024/2025", "التلميذ المرجعي", actor: new ActorProvider());
        vm.SelectedRecord = record;

        Assert.Null(vm.SelectedSnapshot);
        Assert.False(vm.IsSnapshotVerified);
        Assert.Empty(vm.StoredSubjectAverages);
        Assert.Contains("فك ترميز", vm.SnapshotErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void BlankRecordSelectedShowsNoAcademicEvidence()
    {
        CalculationIssuanceRecord blank = new()
        {
            Id = 4,
            IssuanceKey = "ISS-BLANK-01",
            DocumentSchoolYear = "2024/2025",
            DataSchoolYear = "2024/2025",
            CycleCode = CycleCodes.Qualifiant,
            StudentCode = "ST_HIST_1",
            IsBlank = true,
            Status = CalculationIssuanceStatus.Prepared,
            ActorUserId = "1",
            PreparedAt = new DateTime(2025, 7, 31, 10, 0, 0, DateTimeKind.Utc),
        };

        StubIssuanceStore store = new([blank]);
        StudentProfileIssuanceHistoryViewModel vm = new(store, new RecordingErrorSink(), "ST_HIST_1", "2024/2025", "التلميذ المرجعي", actor: new ActorProvider());
        vm.SelectedRecord = blank;

        Assert.Null(vm.SelectedSnapshot);
        Assert.False(vm.IsSnapshotVerified);
        Assert.Empty(vm.StoredSubjectAverages);
        Assert.Null(vm.SnapshotErrorMessage);
    }
}
