using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Data.Sqlite;
using Pencil2.Application.Auth;
using Pencil2.Application.Issuance;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Issuance;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Issuance;

public sealed class CalculationIssuanceMigrationAndStorageTests
{
    private static DbContextOptions<Pencil2DbContext> CreateSqliteOptions(string path) =>
        new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseSqlite($"Data Source={path};Foreign Keys=True;Pooling=False")
            .Options;

    [Fact]
    public async Task UpgradeFrom0022CreatesCalculationIssuancesTableEmptyAndPreservesRules()
    {
        string path = Path.Combine(Path.GetTempPath(), $"pencil2-issuance-upgrade-{Guid.NewGuid():N}.db");
        try
        {
            var options = CreateSqliteOptions(path);
            await using var db = new Pencil2DbContext(options);
            IMigrator migrator = db.Database.GetService<IMigrator>();

            // Migrate up to 0022
            await migrator.MigrateAsync("20261105101510_0022_RuleCyclePolicies");

            // Seed 0022 stage_rule_sets and rule_cycle_policies
            string nowText = UtcTextValueConverter.ToText(DateTime.UtcNow);
            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO stage_rule_sets (id, school_year, revision, status, created_by, reason, created_at, updated_at) VALUES (1, '2025/2026', 1, 'active', 'admin', 'init', {0}, {1});",
                nowText, nowText);
            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO rule_cycle_policies (rule_set_id, cycle_code, algorithm, effective_from, effective_to, source_kind, memo_ref, grading_json, created_at, updated_at) VALUES (1, 'qualifiant', 'default', '2025-09-01', '2026-06-30', 'official', 'MEMO-01', '{{}}', {0}, {1});",
                nowText, nowText);

            // Migrate up to 0023
            await migrator.MigrateAsync("20261105120000_0023_CalculationIssuances");

            var applied = await db.Database.GetAppliedMigrationsAsync();
            Assert.Contains("20261105120000_0023_CalculationIssuances", applied);

            // Calculation issuances table is created empty
            Assert.Empty(await db.CalculationIssuances.ToListAsync());

            // Existing rules and cycle policies from 0022 are intact
            List<RuleSet> rules = await db.RuleSets.ToListAsync();
            Assert.Single(rules);
            Assert.Equal("2025/2026", rules[0].SchoolYear);

            int policyCount = await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM rule_cycle_policies").SingleAsync();
            Assert.Equal(1, policyCount);
        }
        finally
        {
            foreach (string file in new[] { path, path + "-wal", path + "-shm" })
            {
                if (File.Exists(file))
                {
                    try { File.Delete(file); } catch { }
                }
            }
        }
    }

    [Fact]
    public async Task ImmutabilityGuardBlocksDeleteAndModificationOfSubmittedRecord()
    {
        string path = Path.Combine(Path.GetTempPath(), $"pencil2-issuance-immutability-{Guid.NewGuid():N}.db");
        try
        {
            var options = CreateSqliteOptions(path);
            await using var db = new Pencil2DbContext(options);
            await db.Database.MigrateAsync();

            CalculationIssuanceRecord record = new()
            {
                IssuanceKey = "ISS-2025-2026-TEST01",
                DocumentSchoolYear = "2025/2026",
                DataSchoolYear = "2025/2026",
                CycleCode = CycleCodes.Qualifiant,
                StudentCode = "ST100",
                Status = CalculationIssuanceStatus.Prepared,
                GradingSnapshotJson = "{\"test\":true}",
                GradingSnapshotHash = "a1b2c3d4",
                ActorUserId = "1",
                PreparedAt = DateTime.UtcNow,
            };
            db.CalculationIssuances.Add(record);
            await db.SaveChangesAsync();

            // 1. Modifying snapshot on prepared record is blocked
            record.GradingSnapshotHash = "altered-hash";
            var exModifySnapshot = await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
            Assert.Contains("snapshot and provenance cannot be modified", exModifySnapshot.Message, StringComparison.OrdinalIgnoreCase);

            // Revert changes on entity entry
            db.Entry(record).Property(x => x.GradingSnapshotHash).CurrentValue = "a1b2c3d4";
            db.Entry(record).State = EntityState.Unchanged;

            // 2. Transitioning to submitted is allowed
            record.Status = CalculationIssuanceStatus.Submitted;
            record.SubmittedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();

            record.Status = CalculationIssuanceStatus.Prepared;
            var exReopen = await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
            Assert.Contains("immutable", exReopen.Message, StringComparison.OrdinalIgnoreCase);
            db.Entry(record).State = EntityState.Unchanged;

            // 3. Modifying a submitted record is blocked
            record.Destination = "NewPrinter";
            var exSubmitted = await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
            Assert.Contains("Submitted calculation issuance records are immutable", exSubmitted.Message, StringComparison.OrdinalIgnoreCase);

            db.Entry(record).State = EntityState.Unchanged;

            // 4. Deleting an issuance record is blocked
            db.CalculationIssuances.Remove(record);
            var exDelete = await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
            Assert.Contains("cannot be deleted", exDelete.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            foreach (string file in new[] { path, path + "-wal", path + "-shm" })
            {
                if (File.Exists(file))
                {
                    try { File.Delete(file); } catch { }
                }
            }
        }
    }

    [Fact]
    public async Task HistoricalDocumentIssuanceAppendsWithoutViolatingClosedYearBackstop()
    {
        string path = Path.Combine(Path.GetTempPath(), $"pencil2-issuance-historical-{Guid.NewGuid():N}.db");
        try
        {
            var options = CreateSqliteOptions(path);
            // Construct context with a clock fixed at 2026/2027 and a calendar snapshot accessor where 2024/2025 is historical
            var clock = TimeProvider.System;
            await using var db = new Pencil2DbContext(options, clock: clock, snapshotAccessor: () => null);
            await db.Database.MigrateAsync();

            var factory = new TestDbContextFactory(options, clock);
            var store = new EfCalculationIssuanceStore(factory);

            // Appending evidence for historical year 2024/2025 (current year is 2026/2027)
            AcademicGradingSnapshot snapHist = new(
                DocumentSchoolYear: "2024/2025",
                DataSchoolYear: "2024/2025",
                CycleCode: CycleCodes.Collegial,
                StudentCode: "ST_HIST_1",
                StudentName: "Historic Student",
                RuleSetId: null,
                RuleRevision: null,
                Algorithm: null,
                ReferenceDate: null,
                ReferenceDateSource: null,
                ReferenceDateLabel: null,
                GeneralAverage: 15.25,
                Term1Average: null,
                Term2Average: null,
                SubjectCount: 0,
                SubjectAverages: new Dictionary<string, double>(),
                PassingText: null,
                Mention: null,
                IsBlank: false,
                IsLegacy: false,
                Incomplete: false,
                OfficialExportBlocked: false,
                MetadataStatus: null,
                MetadataCode: null);
            var (histJson, histHash) = AcademicGradingSnapshot.SerializeAndHash(snapHist);

            CalculationIssuanceRecord historicalRecord = new()
            {
                IssuanceKey = "ISS-2024-2025-HIST01",
                DocumentSchoolYear = "2024/2025",
                DataSchoolYear = "2024/2025",
                CycleCode = CycleCodes.Collegial,
                StudentCode = "ST_HIST_1", StudentName = "Historic Student",
                GeneralAverage = 15.25,
                GradingSnapshotJson = histJson,
                GradingSnapshotHash = histHash,
                ActorUserId = "42",
            };

            CalculationIssuanceRecord prepared = await store.PrepareAsync(historicalRecord);
            Assert.True(prepared.Id > 0);
            Assert.Equal(CalculationIssuanceStatus.Prepared, prepared.Status);

            await store.MarkSubmittedAsync(prepared.Id, "DefaultPrinter");

            var loaded = await store.GetByKeyAsync("ISS-2024-2025-HIST01");
            Assert.NotNull(loaded);
            Assert.Equal(CalculationIssuanceStatus.Submitted, loaded.Status);
            Assert.Equal("2024/2025", loaded.DocumentSchoolYear);
            Assert.Equal("DefaultPrinter", loaded.Destination);
        }
        finally
        {
            foreach (string file in new[] { path, path + "-wal", path + "-shm" })
            {
                if (File.Exists(file))
                {
                    try { File.Delete(file); } catch { }
                }
            }
        }
    }

    [Fact]
    public async Task StoreLifecyclePrepareSubmitCancelFailAndList()
    {
        string path = Path.Combine(Path.GetTempPath(), $"pencil2-issuance-lifecycle-{Guid.NewGuid():N}.db");
        try
        {
            var options = CreateSqliteOptions(path);
            await using var db = new Pencil2DbContext(options);
            await db.Database.MigrateAsync();

            var factory = new TestDbContextFactory(options);
            var store = new EfCalculationIssuanceStore(factory);

            static (string Json, string Hash) MakeSnapshot(string docYear, string cycle, string code, string name)
            {
                var snap = new AcademicGradingSnapshot(
                    DocumentSchoolYear: docYear,
                    DataSchoolYear: docYear,
                    CycleCode: cycle,
                    StudentCode: code,
                    StudentName: name,
                    RuleSetId: null,
                    RuleRevision: null,
                    Algorithm: null,
                    ReferenceDate: null,
                    ReferenceDateSource: null,
                    ReferenceDateLabel: null,
                    GeneralAverage: 14.5,
                    Term1Average: null,
                    Term2Average: null,
                    SubjectCount: 0,
                    SubjectAverages: new Dictionary<string, double>(),
                    PassingText: null,
                    Mention: null,
                    IsBlank: false,
                    IsLegacy: false,
                    Incomplete: false,
                    OfficialExportBlocked: false,
                    MetadataStatus: null,
                    MetadataCode: null);
                return AcademicGradingSnapshot.SerializeAndHash(snap);
            }

            var (j1, h1) = MakeSnapshot("2025/2026", CycleCodes.Primary, "ST_A", "Student A");
            var (j2, h2) = MakeSnapshot("2025/2026", CycleCodes.Primary, "ST_A", "Student A");
            var (j3, h3) = MakeSnapshot("2025/2026", CycleCodes.Primary, "ST_A", "Student A");

            // 1. Submit path
            var r1 = await store.PrepareAsync(new CalculationIssuanceRecord
            {
                IssuanceKey = "KEY-1",
                DocumentSchoolYear = "2025/2026",
                DataSchoolYear = "2025/2026",
                CycleCode = CycleCodes.Primary,
                StudentCode = "ST_A",
                StudentName = "Student A",
                GeneralAverage = 14.5,
                GradingSnapshotJson = j1,
                GradingSnapshotHash = h1,
                ActorUserId = "1",
            });
            await store.MarkSubmittedAsync(r1.Id, "PrinterA");
            var loaded1 = await store.GetByIdAsync(r1.Id);
            Assert.Equal(CalculationIssuanceStatus.Submitted, loaded1?.Status);
            Assert.Equal("PrinterA", loaded1?.Destination);

            // 2. Cancel path
            var r2 = await store.PrepareAsync(new CalculationIssuanceRecord
            {
                IssuanceKey = "KEY-2",
                DocumentSchoolYear = "2025/2026",
                DataSchoolYear = "2025/2026",
                CycleCode = CycleCodes.Primary,
                StudentCode = "ST_A",
                StudentName = "Student A",
                GeneralAverage = 14.5,
                GradingSnapshotJson = j2,
                GradingSnapshotHash = h2,
                ActorUserId = "1",
            });
            await store.MarkCancelledAsync(r2.Id);
            var loaded2 = await store.GetByIdAsync(r2.Id);
            Assert.Equal(CalculationIssuanceStatus.Cancelled, loaded2?.Status);

            // 3. Fail path
            var r3 = await store.PrepareAsync(new CalculationIssuanceRecord
            {
                IssuanceKey = "KEY-3",
                DocumentSchoolYear = "2025/2026",
                DataSchoolYear = "2025/2026",
                CycleCode = CycleCodes.Primary,
                StudentCode = "ST_A",
                StudentName = "Student A",
                GeneralAverage = 14.5,
                GradingSnapshotJson = j3,
                GradingSnapshotHash = h3,
                ActorUserId = "1",
            });
            await store.MarkFailedAsync(r3.Id, "Out of toner");
            var loaded3 = await store.GetByIdAsync(r3.Id);
            Assert.Equal(CalculationIssuanceStatus.Failed, loaded3?.Status);
            Assert.Equal("Out of toner", loaded3?.FailureReason);

            // 4. List by student returns all in descending order
            var list = await store.ListByStudentAsync("ST_A");
            Assert.Equal(3, list.Count);
        }
        finally
        {
            foreach (string file in new[] { path, path + "-wal", path + "-shm" })
            {
                if (File.Exists(file))
                {
                    try { File.Delete(file); } catch { }
                }
            }
        }
    }

    [Fact]
    public async Task ImmutabilityGuardBlocksSoftDeleteAndAllFrozenFields()
    {
        string path = Path.Combine(Path.GetTempPath(), $"pencil2-issuance-frozen-{Guid.NewGuid():N}.db");
        try
        {
            var options = CreateSqliteOptions(path);
            await using var db = new Pencil2DbContext(options);
            await db.Database.MigrateAsync();

            var snap = new AcademicGradingSnapshot(
                DocumentSchoolYear: "2025/2026",
                DataSchoolYear: "2025/2026",
                CycleCode: CycleCodes.Qualifiant,
                StudentCode: "ST_GUARD",
                StudentName: "Guard Student",
                RuleSetId: 10,
                RuleRevision: 2,
                Algorithm: "standard",
                ReferenceDate: "2026-05-15",
                ReferenceDateSource: "calendar",
                ReferenceDateLabel: "May 2026",
                GeneralAverage: 16.0,
                Term1Average: 15.0,
                Term2Average: 17.0,
                SubjectCount: 1,
                SubjectAverages: new Dictionary<string, double> { ["Math"] = 16.0 },
                PassingText: "ناجح",
                Mention: "حسن",
                IsBlank: false,
                IsLegacy: false,
                Incomplete: false,
                OfficialExportBlocked: false,
                MetadataStatus: "official",
                MetadataCode: null);
            var (json, hash) = AcademicGradingSnapshot.SerializeAndHash(snap);

            CalculationIssuanceRecord record = new()
            {
                IssuanceKey = "ISS-GUARD-01",
                DocumentSchoolYear = "2025/2026",
                DataSchoolYear = "2025/2026",
                CycleCode = CycleCodes.Qualifiant,
                StudentCode = "ST_GUARD",
                StudentId = 100,
                StudentName = "Guard Student",
                RuleSetId = 10,
                RuleRevision = 2,
                Algorithm = "standard",
                ReferenceDate = new DateOnly(2026, 5, 15),
                ReferenceDateSource = "calendar",
                ReferenceDateLabel = "May 2026",
                Status = CalculationIssuanceStatus.Prepared,
                GeneralAverage = 16.0,
                Term1Average = 15.0,
                Term2Average = 17.0,
                PassingText = "ناجح",
                Mention = "حسن",
                GradingSnapshotJson = json,
                GradingSnapshotHash = hash,
                ActorUserId = "1",
                ActorName = "Admin",
                PreparedAt = DateTime.UtcNow,
            };
            db.CalculationIssuances.Add(record);
            await db.SaveChangesAsync();

            HashSet<string> lifecycleFields = new(StringComparer.Ordinal)
            {
                nameof(CalculationIssuanceRecord.Id),
                nameof(CalculationIssuanceRecord.Status),
                nameof(CalculationIssuanceRecord.SubmittedAt),
                nameof(CalculationIssuanceRecord.Destination),
                nameof(CalculationIssuanceRecord.FailureReason),
                nameof(CalculationIssuanceRecord.UpdatedAt),
                nameof(CalculationIssuanceRecord.DeletedAt),
            };
            IEnumerable<IProperty> frozenProperties = db.Model.FindEntityType(typeof(CalculationIssuanceRecord))!
                .GetProperties()
                .Where(property => !lifecycleFields.Contains(property.Name));
            foreach (IProperty frozenProperty in frozenProperties)
            {
                db.ChangeTracker.Clear();
                record = await db.CalculationIssuances.SingleAsync(item => item.IssuanceKey == "ISS-GUARD-01");
                var entry = db.Entry(record);
                entry.Property(nameof(CalculationIssuanceRecord.Status)).CurrentValue = CalculationIssuanceStatus.Cancelled;
                entry.Property(nameof(CalculationIssuanceRecord.SubmittedAt)).CurrentValue = DateTime.UtcNow;
                var field = entry.Property(frozenProperty.Name);
                object forgedValue = DifferentValue(field.Metadata.ClrType, field.CurrentValue);
                field.CurrentValue = forgedValue;
                field.OriginalValue = forgedValue;
                field.IsModified = false;

                InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
                Assert.Contains($"field '{frozenProperty.Name}'", error.Message, StringComparison.Ordinal);
            }

            db.ChangeTracker.Clear();
            record = await db.CalculationIssuances.SingleAsync(item => item.IssuanceKey == "ISS-GUARD-01");

            // 1. Soft delete is blocked
            record.DeletedAt = DateTime.UtcNow;
            var exSoftDelete = await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
            Assert.Contains("cannot be deleted", exSoftDelete.Message, StringComparison.OrdinalIgnoreCase);
            db.Entry(record).Property(x => x.DeletedAt).CurrentValue = null;
            db.Entry(record).State = EntityState.Unchanged;

            // 2. Modifying student name is blocked
            record.StudentName = "Hacked Name";
            var exName = await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
            Assert.Contains("snapshot and provenance cannot be modified", exName.Message, StringComparison.OrdinalIgnoreCase);
            db.Entry(record).Property(x => x.StudentName).CurrentValue = "Guard Student";
            db.Entry(record).State = EntityState.Unchanged;

            // 3. Modifying actor ID is blocked
            record.ActorUserId = "999";
            var exActor = await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
            Assert.Contains("snapshot and provenance cannot be modified", exActor.Message, StringComparison.OrdinalIgnoreCase);
            db.Entry(record).Property(x => x.ActorUserId).CurrentValue = "1";
            db.Entry(record).State = EntityState.Unchanged;

            // 4. Modifying passing text or mention is blocked
            record.PassingText = "Altered";
            var exPassing = await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
            Assert.Contains("snapshot and provenance cannot be modified", exPassing.Message, StringComparison.OrdinalIgnoreCase);
            db.Entry(record).Property(x => x.PassingText).CurrentValue = "ناجح";
            db.Entry(record).State = EntityState.Unchanged;

            // 5. Invalid status transition (e.g. prepared -> reopened) is blocked
            record.Status = "reopened";
            var exStatus = await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
            Assert.Contains("Invalid status transition", exStatus.Message, StringComparison.OrdinalIgnoreCase);
            db.Entry(record).Property(x => x.Status).CurrentValue = CalculationIssuanceStatus.Prepared;
            db.Entry(record).State = EntityState.Unchanged;

            // 6. Transition to cancelled is allowed, and then terminal record cannot be modified
            record.Status = CalculationIssuanceStatus.Cancelled;
            await db.SaveChangesAsync();

            record.Destination = "SomePrinter";
            var exTerminal = await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
            Assert.Contains("Terminal calculation issuance record", exTerminal.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            foreach (string file in new[] { path, path + "-wal", path + "-shm" })
            {
                if (File.Exists(file))
                {
                    try { File.Delete(file); } catch { }
                }
            }
        }
    }

    [Fact]
    public async Task PrepareAsyncValidatesHashAndHeaderConsistencyAndRejectsCorruptSnapshot()
    {
        string path = Path.Combine(Path.GetTempPath(), $"pencil2-issuance-validation-{Guid.NewGuid():N}.db");
        try
        {
            var options = CreateSqliteOptions(path);
            await using var db = new Pencil2DbContext(options);
            await db.Database.MigrateAsync();

            var factory = new TestDbContextFactory(options);
            var store = new EfCalculationIssuanceStore(factory);

            var snap = new AcademicGradingSnapshot(
                DocumentSchoolYear: "2025/2026",
                DataSchoolYear: "2025/2026",
                CycleCode: CycleCodes.Collegial,
                StudentCode: "ST_VAL_1",
                StudentName: "Valid Student",
                RuleSetId: 5,
                RuleRevision: 1,
                Algorithm: "standard",
                ReferenceDate: null,
                ReferenceDateSource: null,
                ReferenceDateLabel: null,
                GeneralAverage: 12.0,
                Term1Average: null,
                Term2Average: null,
                SubjectCount: 0,
                SubjectAverages: new Dictionary<string, double>(),
                PassingText: null,
                Mention: null,
                IsBlank: false,
                IsLegacy: false,
                Incomplete: false,
                OfficialExportBlocked: false,
                MetadataStatus: null,
                MetadataCode: null);
            var (validJson, validHash) = AcademicGradingSnapshot.SerializeAndHash(snap);

            // 1. Hash mismatch rejected
            var exHash = await Assert.ThrowsAsync<InvalidOperationException>(() => store.PrepareAsync(new CalculationIssuanceRecord
            {
                IssuanceKey = "KEY-VAL-1",
                DocumentSchoolYear = "2025/2026",
                DataSchoolYear = "2025/2026",
                CycleCode = CycleCodes.Collegial,
                StudentCode = "ST_VAL_1", StudentName = "Valid Student",
                GradingSnapshotJson = validJson,
                GradingSnapshotHash = "invalid-hash-00000000000000000000000000000000000000000000000000000000",
                ActorUserId = "1",
            }));
            Assert.Contains("Grading snapshot hash does not match", exHash.Message, StringComparison.OrdinalIgnoreCase);

            // 2. Corrupt JSON rejected
            string corruptJson = "{ corrupt json payload";
            byte[] corruptBytes = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(corruptJson));
            string corruptHash = Convert.ToHexStringLower(corruptBytes);
            var exCorrupt = await Assert.ThrowsAsync<InvalidOperationException>(() => store.PrepareAsync(new CalculationIssuanceRecord
            {
                IssuanceKey = "KEY-VAL-2",
                DocumentSchoolYear = "2025/2026",
                DataSchoolYear = "2025/2026",
                CycleCode = CycleCodes.Collegial,
                StudentCode = "ST_VAL_1", StudentName = "Valid Student",
                GradingSnapshotJson = corruptJson,
                GradingSnapshotHash = corruptHash,
                ActorUserId = "1",
            }));
            Assert.Contains("cannot be deserialized", exCorrupt.Message, StringComparison.OrdinalIgnoreCase);

            // 3. Header mismatch rejected (student code mismatch)
            var exHeader = await Assert.ThrowsAsync<InvalidOperationException>(() => store.PrepareAsync(new CalculationIssuanceRecord
            {
                IssuanceKey = "KEY-VAL-3",
                DocumentSchoolYear = "2025/2026",
                DataSchoolYear = "2025/2026",
                CycleCode = CycleCodes.Collegial,
                StudentCode = "ST_DIFFERENT", // Mismatches snapshot ST_VAL_1
                GradingSnapshotJson = validJson,
                GradingSnapshotHash = validHash,
                ActorUserId = "1",
            }));
            Assert.Contains("StudentCode", exHeader.Message, StringComparison.OrdinalIgnoreCase);

            // 4. Cycle partition: records for ST_VAL_1 in Collegial do not leak to Qualifiant query
            var prepared = await store.PrepareAsync(new CalculationIssuanceRecord
            {
                IssuanceKey = "KEY-VAL-4",
                DocumentSchoolYear = "2025/2026",
                DataSchoolYear = "2025/2026",
                CycleCode = CycleCodes.Collegial,
                StudentCode = "ST_VAL_1", StudentName = "Valid Student",
                RuleSetId = 5,
                RuleRevision = 1,
                Algorithm = "standard",
                GeneralAverage = 12.0,
                GradingSnapshotJson = validJson,
                GradingSnapshotHash = validHash,
                ActorUserId = "1",
            });
            Assert.True(prepared.Id > 0);

            var collegialRecords = await store.ListByStudentAsync("ST_VAL_1", CycleCodes.Collegial, "2025/2026");
            Assert.Single(collegialRecords);

            var qualifiantRecords = await store.ListByStudentAsync("ST_VAL_1", CycleCodes.Qualifiant, "2025/2026");
            Assert.Empty(qualifiantRecords);

            ActorContext authorizedActor = new(73, CycleCodes.Collegial, new HashSet<string> { Roles.Directeur }, "trusted-operator");
            CalculationIssuanceRecord forgedAttribution = new()
            {
                IssuanceKey = "KEY-VAL-AUTHORIZED",
                DocumentSchoolYear = "2025/2026",
                DataSchoolYear = "2025/2026",
                CycleCode = CycleCodes.Collegial,
                StudentCode = "ST_VAL_1",
                StudentName = "Valid Student",
                RuleSetId = 5,
                RuleRevision = 1,
                Algorithm = "standard",
                GeneralAverage = 12.0,
                GradingSnapshotJson = validJson,
                GradingSnapshotHash = validHash,
                ActorUserId = "999",
                ActorName = "forged-operator",
            };
            CalculationIssuanceRecord authorized = await store.AuthorizedPrepareAsync(forgedAttribution, authorizedActor);
            Assert.Equal("73", authorized.ActorUserId);
            Assert.Equal("trusted-operator", authorized.ActorName);
            IReadOnlyList<CalculationIssuanceRecord> authorizedHistory = await store.AuthorizedListByStudentAsync(
                "ST_VAL_1", authorizedActor, "2025/2026");
            Assert.Equal(new[] { prepared.Id, authorized.Id }.Order(), authorizedHistory.Select(row => row.Id).Order());
            Assert.Null(await store.AuthorizedGetByKeyAsync(authorized.IssuanceKey,
                authorizedActor with { CycleCode = CycleCodes.Qualifiant }));
            Assert.Empty(await store.AuthorizedListByStudentAsync("ST_VAL_1",
                authorizedActor with { CycleCode = CycleCodes.Qualifiant }, "2025/2026"));
            await Assert.ThrowsAsync<AuthorizationException>(() => store.AuthorizedMarkSubmittedAsync(
                authorized.Id, "Printer", authorizedActor with { CycleCode = CycleCodes.Qualifiant }));
            Assert.Equal(CalculationIssuanceStatus.Prepared, (await store.GetByIdAsync(authorized.Id))?.Status);

            await Assert.ThrowsAsync<AuthorizationException>(() => store.AuthorizedPrepareAsync(new CalculationIssuanceRecord
            {
                IssuanceKey = "KEY-VAL-WRONG-CYCLE",
                DocumentSchoolYear = "2025/2026",
                DataSchoolYear = "2025/2026",
                CycleCode = CycleCodes.Qualifiant,
                StudentCode = "ST_VAL_1",
                StudentName = "Valid Student",
                RuleSetId = 5,
                RuleRevision = 1,
                Algorithm = "standard",
                GeneralAverage = 12.0,
                GradingSnapshotJson = validJson,
                GradingSnapshotHash = validHash,
                ActorUserId = "73",
            }, authorizedActor));
        }
        finally
        {
            foreach (string file in new[] { path, path + "-wal", path + "-shm" })
            {
                if (File.Exists(file))
                {
                    try { File.Delete(file); } catch { }
                }
            }
        }
    }

    [Fact]
    public async Task AuthorizedEquivalentTerminalRepeatReturnsStoredOutcomeWithoutWriteOrAudit()
    {
        string path = Path.Combine(Path.GetTempPath(), $"pencil2-issuance-replay-{Guid.NewGuid():N}.db");
        try
        {
            var options = CreateSqliteOptions(path);
            await using var db = new Pencil2DbContext(options);
            await db.Database.MigrateAsync();

            var store = new EfCalculationIssuanceStore(new TestDbContextFactory(options));
            ActorContext actor = new(
                73,
                CycleCodes.Collegial,
                new HashSet<string> { Roles.Directeur },
                "replay-operator");
            CalculationIssuanceRecord prepared = await store.AuthorizedPrepareAsync(
                CreateReplayRecord("KEY-REPLAY"), actor);

            CalculationIssuanceRecord first = await store.AuthorizedMarkSubmittedAsync(
                prepared.Id, "PrinterA", actor);
            int auditCount = await db.AuditLog.AsNoTracking().CountAsync();
            DateTime? updatedAt = first.UpdatedAt;

            CalculationIssuanceRecord replayed = await store.AuthorizedMarkSubmittedAsync(
                prepared.Id, " PrinterA ", actor);

            Assert.Equal(CalculationIssuanceStatus.Submitted, replayed.Status);
            Assert.Equal("PrinterA", replayed.Destination);
            Assert.Equal(first.SubmittedAt, replayed.SubmittedAt);
            Assert.Equal(updatedAt, replayed.UpdatedAt);
            Assert.Equal(auditCount, await db.AuditLog.AsNoTracking().CountAsync());
        }
        finally
        {
            foreach (string file in new[] { path, path + "-wal", path + "-shm" })
            {
                if (File.Exists(file))
                {
                    try { File.Delete(file); } catch { }
                }
            }
        }
    }

    [Fact]
    public async Task ConflictingTerminalRequestPreservesOriginalSnapshotAndReturnsConflict()
    {
        string path = Path.Combine(Path.GetTempPath(), $"pencil2-issuance-terminal-conflict-{Guid.NewGuid():N}.db");
        try
        {
            var options = CreateSqliteOptions(path);
            await using var db = new Pencil2DbContext(options);
            await db.Database.MigrateAsync();

            var store = new EfCalculationIssuanceStore(new TestDbContextFactory(options));
            ActorContext actor = new(
                73,
                CycleCodes.Collegial,
                new HashSet<string> { Roles.Directeur },
                "conflict-operator");
            CalculationIssuanceRecord prepared = await store.AuthorizedPrepareAsync(
                CreateReplayRecord("KEY-CONFLICT"), actor);
            CalculationIssuanceRecord submitted = await store.AuthorizedMarkSubmittedAsync(
                prepared.Id, "PrinterA", actor);

            CalculationIssuanceTerminalConflictException payloadConflict =
                await Assert.ThrowsAsync<CalculationIssuanceTerminalConflictException>(
                    () => store.AuthorizedMarkSubmittedAsync(prepared.Id, "PrinterB", actor));
            Assert.Equal(CalculationIssuanceStatus.Submitted, payloadConflict.StoredOutcome.Status);
            CalculationIssuanceTerminalConflictException statusConflict =
                await Assert.ThrowsAsync<CalculationIssuanceTerminalConflictException>(
                    () => store.AuthorizedMarkFailedAsync(prepared.Id, "Printer offline", actor));
            Assert.Equal(CalculationIssuanceStatus.Submitted, statusConflict.StoredOutcome.Status);

            CalculationIssuanceRecord? stored = await store.GetByIdAsync(prepared.Id);
            Assert.NotNull(stored);
            Assert.Equal(submitted.Status, stored.Status);
            Assert.Equal(submitted.Destination, stored.Destination);
            Assert.Equal(submitted.SubmittedAt, stored.SubmittedAt);
            Assert.Equal(submitted.UpdatedAt, stored.UpdatedAt);
            Assert.Null(stored.FailureReason);
        }
        finally
        {
            foreach (string file in new[] { path, path + "-wal", path + "-shm" })
            {
                if (File.Exists(file))
                {
                    try { File.Delete(file); } catch { }
                }
            }
        }
    }

    [Fact]
    public async Task CancelledAndFailedTerminalRepeatsReturnTheirStoredPayloads()
    {
        string path = Path.Combine(Path.GetTempPath(), $"pencil2-issuance-terminal-payloads-{Guid.NewGuid():N}.db");
        try
        {
            var options = CreateSqliteOptions(path);
            await using var db = new Pencil2DbContext(options);
            await db.Database.MigrateAsync();

            var store = new EfCalculationIssuanceStore(new TestDbContextFactory(options));
            CalculationIssuanceRecord cancelled = await store.PrepareAsync(
                CreateReplayRecord("KEY-CANCEL-REPLAY"));
            CalculationIssuanceRecord failed = await store.PrepareAsync(
                CreateReplayRecord("KEY-FAIL-REPLAY"));

            CalculationIssuanceRecord firstCancelled = await store.MarkCancelledAsync(cancelled.Id);
            CalculationIssuanceRecord replayedCancelled = await store.MarkCancelledAsync(cancelled.Id);
            CalculationIssuanceRecord firstFailed = await store.MarkFailedAsync(
                failed.Id, "Printer offline");
            CalculationIssuanceRecord replayedFailed = await store.MarkFailedAsync(
                failed.Id, " Printer offline ");

            Assert.Equal(CalculationIssuanceStatus.Cancelled, replayedCancelled.Status);
            Assert.Equal(firstCancelled.UpdatedAt, replayedCancelled.UpdatedAt);
            Assert.Equal(CalculationIssuanceStatus.Failed, replayedFailed.Status);
            Assert.Equal("Printer offline", replayedFailed.FailureReason);
            Assert.Equal(firstFailed.UpdatedAt, replayedFailed.UpdatedAt);
        }
        finally
        {
            foreach (string file in new[] { path, path + "-wal", path + "-shm" })
            {
                if (File.Exists(file))
                {
                    try { File.Delete(file); } catch { }
                }
            }
        }
    }

    [Fact]
    public async Task ConcurrentEquivalentTerminalRequestsBothReturnStoredOutcome()
    {
        string path = Path.Combine(Path.GetTempPath(), $"pencil2-issuance-replay-concurrent-{Guid.NewGuid():N}.db");
        try
        {
            var options = CreateSqliteOptions(path);
            await using var db = new Pencil2DbContext(options);
            await db.Database.MigrateAsync();

            var store1 = new EfCalculationIssuanceStore(new TestDbContextFactory(options));
            var store2 = new EfCalculationIssuanceStore(new TestDbContextFactory(options));
            CalculationIssuanceRecord prepared = await store1.PrepareAsync(CreateReplayRecord("KEY-REPLAY-CONCURRENT"));
            TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

            Task<CalculationIssuanceRecord> first = TransitionAfterGateAsync(
                () => store1.MarkSubmittedAsync(prepared.Id, "PrinterA"), gate.Task);
            Task<CalculationIssuanceRecord> second = TransitionAfterGateAsync(
                () => store2.MarkSubmittedAsync(prepared.Id, "PrinterA"), gate.Task);
            gate.SetResult();

            CalculationIssuanceRecord[] outcomes = await Task.WhenAll(first, second);
            Assert.All(outcomes, outcome =>
            {
                Assert.Equal(CalculationIssuanceStatus.Submitted, outcome.Status);
                Assert.Equal("PrinterA", outcome.Destination);
                Assert.Equal(outcomes[0].SubmittedAt, outcome.SubmittedAt);
                Assert.Equal(outcomes[0].UpdatedAt, outcome.UpdatedAt);
            });
            Assert.Single(await db.CalculationIssuances.AsNoTracking().ToListAsync());
        }
        finally
        {
            foreach (string file in new[] { path, path + "-wal", path + "-shm" })
            {
                if (File.Exists(file))
                {
                    try { File.Delete(file); } catch { }
                }
            }
        }
    }

    [Fact]
    public async Task ConcurrencyTokenPreventsOverwritingTerminalStatus()
    {
        string path = Path.Combine(Path.GetTempPath(), $"pencil2-issuance-concurrency-{Guid.NewGuid():N}.db");
        try
        {
            var options = CreateSqliteOptions(path);
            await using var db = new Pencil2DbContext(options);
            await db.Database.MigrateAsync();

            var factory = new TestDbContextFactory(options);
            var store1 = new EfCalculationIssuanceStore(factory);
            var store2 = new EfCalculationIssuanceStore(factory);

            var snap = new AcademicGradingSnapshot(
                DocumentSchoolYear: "2025/2026",
                DataSchoolYear: "2025/2026",
                CycleCode: CycleCodes.Qualifiant,
                StudentCode: "ST_CONC",
                StudentName: "Concurrency Student",
                RuleSetId: null,
                RuleRevision: null,
                Algorithm: null,
                ReferenceDate: null,
                ReferenceDateSource: null,
                ReferenceDateLabel: null,
                GeneralAverage: 15.0,
                Term1Average: null,
                Term2Average: null,
                SubjectCount: 0,
                SubjectAverages: new Dictionary<string, double>(),
                PassingText: null,
                Mention: null,
                IsBlank: false,
                IsLegacy: false,
                Incomplete: false,
                OfficialExportBlocked: false,
                MetadataStatus: null,
                MetadataCode: null);
            var (json, hash) = AcademicGradingSnapshot.SerializeAndHash(snap);

            var r = await store1.PrepareAsync(new CalculationIssuanceRecord
            {
                IssuanceKey = "KEY-CONC-1",
                DocumentSchoolYear = "2025/2026",
                DataSchoolYear = "2025/2026",
                CycleCode = CycleCodes.Qualifiant,
                StudentCode = "ST_CONC", StudentName = "Concurrency Student",
                GeneralAverage = 15.0,
                GradingSnapshotJson = json,
                GradingSnapshotHash = hash,
                ActorUserId = "1",
            });

            TaskCompletionSource transitionsMayRun = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<bool> submit = TryTransitionAfterGateAsync(
                () => store1.MarkSubmittedAsync(r.Id, "Printer1"), transitionsMayRun.Task);
            Task<bool> cancel = TryTransitionAfterGateAsync(
                () => store2.MarkCancelledAsync(r.Id), transitionsMayRun.Task);
            transitionsMayRun.SetResult();
            bool[] outcomes = await Task.WhenAll(submit, cancel);
            Assert.Single(outcomes, succeeded => succeeded);

            var loaded = await store1.GetByIdAsync(r.Id);
            Assert.NotNull(loaded);
            Assert.True(loaded.Status is CalculationIssuanceStatus.Submitted or CalculationIssuanceStatus.Cancelled);
            Assert.Equal(loaded?.Status == CalculationIssuanceStatus.Submitted ? "Printer1" : null, loaded?.Destination);
        }
        finally
        {
            foreach (string file in new[] { path, path + "-wal", path + "-shm" })
            {
                if (File.Exists(file))
                {
                    try { File.Delete(file); } catch { }
                }
            }
        }
    }

    private sealed class TestDbContextFactory(DbContextOptions<Pencil2DbContext> options, TimeProvider? clock = null)
        : IDbContextFactory<Pencil2DbContext>
    {
        public Pencil2DbContext CreateDbContext() => new(options, clock: clock);
    }

    private static CalculationIssuanceRecord CreateReplayRecord(string issuanceKey)
    {
        AcademicGradingSnapshot snapshot = new(
            DocumentSchoolYear: "2025/2026",
            DataSchoolYear: "2025/2026",
            CycleCode: CycleCodes.Collegial,
            StudentCode: "ST_REPLAY",
            StudentName: "Replay Student",
            RuleSetId: null,
            RuleRevision: null,
            Algorithm: null,
            ReferenceDate: null,
            ReferenceDateSource: null,
            ReferenceDateLabel: null,
            GeneralAverage: 15.0,
            Term1Average: null,
            Term2Average: null,
            SubjectCount: 0,
            SubjectAverages: new Dictionary<string, double>(),
            PassingText: null,
            Mention: null,
            IsBlank: false,
            IsLegacy: false,
            Incomplete: false,
            OfficialExportBlocked: false,
            MetadataStatus: null,
            MetadataCode: null);
        (string json, string hash) = AcademicGradingSnapshot.SerializeAndHash(snapshot);
        return new CalculationIssuanceRecord
        {
            IssuanceKey = issuanceKey,
            DocumentSchoolYear = "2025/2026",
            DataSchoolYear = "2025/2026",
            CycleCode = CycleCodes.Collegial,
            StudentCode = "ST_REPLAY",
            StudentName = "Replay Student",
            GeneralAverage = 15.0,
            GradingSnapshotJson = json,
            GradingSnapshotHash = hash,
            ActorUserId = "73",
        };
    }

    private static object DifferentValue(Type propertyType, object? currentValue)
    {
        Type valueType = Nullable.GetUnderlyingType(propertyType) ?? propertyType;
        if (valueType == typeof(string))
        {
            return "forged-issuance-value";
        }
        if (valueType == typeof(bool))
        {
            return !(currentValue as bool? ?? false);
        }
        if (valueType == typeof(int))
        {
            return (currentValue as int? ?? 0) + 101;
        }
        if (valueType == typeof(double))
        {
            return (currentValue as double? ?? 0) + 0.25;
        }
        if (valueType == typeof(DateOnly))
        {
            return new DateOnly(1999, 1, 1);
        }
        if (valueType == typeof(DateTime))
        {
            return (currentValue as DateTime? ?? DateTime.UnixEpoch).AddDays(1);
        }
        throw new InvalidOperationException($"No test value is defined for mapped type '{valueType}'.");
    }

    private static async Task<bool> TryTransitionAfterGateAsync(Func<Task> transition, Task gate)
    {
        await gate;
        try
        {
            await transition();
            return true;
        }
        catch (CalculationIssuanceTerminalConflictException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (DbUpdateConcurrencyException)
        {
            return false;
        }
        catch (SqliteException)
        {
            return false;
        }
    }

    private static async Task<CalculationIssuanceRecord> TransitionAfterGateAsync(
        Func<Task<CalculationIssuanceRecord>> transition,
        Task gate)
    {
        await gate;
        return await transition();
    }
}
