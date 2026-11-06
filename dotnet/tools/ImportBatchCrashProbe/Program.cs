// Hidden child-process probe for the import-batch crash tests. It runs the real
// pipeline against a real SQLCipher file and exits abruptly at one of four
// points, so the parent test can inspect the durable state after termination.
// This executable is launched only by ImportBatchCrashTests with synthetic key
// material and a temporary database path.

using System.Globalization;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.ImportCenter;
using Pencil2.Domain.Common;
using Pencil2.Domain.Importing;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Encryption;
using Pencil2.Infrastructure.Repositories;

namespace ImportBatchCrashProbe;

internal static class Program
{
    private const int CrashExitCode = 17;
    private const string Year = "2026/2027";
    private const string Cycle = "qualifiant";
    private const long ActorId = 7;
    private const string FileName = "crash-probe.xlsx";

    private static async Task<int> Main(string[] args)
    {
        ProbeOptions options = ProbeOptions.Parse(args);
        SqliteConnectionFactory.EnsureInitialized();

        byte[] key = Convert.FromBase64String(options.KeyBase64);
        var factory = new Pencil2DbContextFactory(
            options.DbPath,
            () => (byte[])key.Clone(),
            encryptionEnabled: true,
            currentUser: new FixedCurrentUser());
        var scope = new AmbientDbScope(factory);
        var unit = new EfUnitOfWork(scope);
        IUnitOfWork batchUnit = options.Scenario == "before-started-commit"
            ? new CrashBeforeStartedCommitUnit(unit, options.MarkerPath)
            : unit;
        var realStore = new EfImportBatchStore(factory, scope, batchUnit);
        var audit = new EfImportAuditSink(factory, TimeProvider.System, scope);

        IImportBatchStore batchStore = options.Scenario switch
        {
            "after-started" => new CrashAfterStartedStore(realStore, options.MarkerPath),
            "before-data-commit" => new CrashAfterStatusWriteStore(realStore, scope, options.MarkerPath),
            _ => realStore,
        };

        var actor = new FixedActorProvider(new ActorContext(
            ActorId,
            Cycle,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Principal }));
        var pipeline = new ImportPipeline(
            Array.Empty<IImportReader>(),
            [new PassingValidator()],
            [new StudentCommitter(scope)],
            actor,
            auditSink: audit,
            unitOfWork: unit,
            batchStore: batchStore);

        var review = new ImportReviewReport(
            ImportKind.MassarStudents,
            FileName,
            1,
            1,
            Array.Empty<RowReject>(),
            Array.Empty<string>(),
            CanCommit: true);
        ImportRow[] rows =
        [
            new ImportRow(
                1,
                new Dictionary<string, string?>(StringComparer.Ordinal)
                {
                    ["code"] = "CRASH-PROBE",
                }),
        ];
        ImportContext context = new(Year, "PROBE", Cycle, ActorId);
        ImportStageToken stage = pipeline.RegisterStageForTesting(
            ImportKind.MassarStudents, FileName, rows, review, context);

        (ImportCommitResult? result, ImportFailure? failure) = await pipeline
            .CommitAsync(stage)
            .ConfigureAwait(false);

        if (options.Scenario == "after-data-commit")
        {
            if (result is null || failure is not null)
            {
                WriteMarker(
                    options.MarkerPath,
                    "after-data-commit",
                    0,
                    $"failed:{failure?.Code ?? "unknown"}");
                return 18;
            }

            Crash(
                options.MarkerPath,
                "after-data-commit",
                result.ImportBatchId!.Value,
                "committed");
        }

        // The decorators exit at the configured crash point. Reaching this line
        // means the probe missed it, which the parent reports as a failure.
        WriteMarker(options.MarkerPath, options.Scenario, 0, "missed");
        return 19;
    }

    private static void WriteMarker(string path, string scenario, long batchId, string detail) =>
        File.WriteAllText(
            path,
            string.Create(CultureInfo.InvariantCulture, $"{scenario}|{batchId}|{detail}"));

    private static void Crash(string markerPath, string scenario, long batchId, string detail)
    {
        WriteMarker(markerPath, scenario, batchId, detail);
        Environment.Exit(CrashExitCode);
    }

    private sealed class CrashAfterStartedStore(
        IImportBatchStore inner,
        string markerPath) : IImportBatchStore
    {
        public async Task<long> CreateStartedAsync(
            ImportBatch batch,
            CancellationToken ct = default)
        {
            long batchId = await inner.CreateStartedAsync(batch, ct).ConfigureAwait(false);
            Crash(markerPath, "after-started", batchId, "started");
            return batchId;
        }

        public Task<bool> CompleteAsync(
            long batchId,
            ImportBatchCompletion completion,
            CancellationToken ct = default) =>
            inner.CompleteAsync(batchId, completion, ct);

        public Task<ImportBatch?> FindAsync(long batchId, CancellationToken ct = default) =>
            inner.FindAsync(batchId, ct);
    }

    private sealed class CrashBeforeStartedCommitUnit(
        IUnitOfWork inner,
        string markerPath) : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) =>
            inner.ExecuteAsync(async token =>
            {
                await work(token).ConfigureAwait(false);
                Crash(markerPath, "before-started-commit", 0, "started-written");
            }, ct);

        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default) =>
            inner.ExecuteAsync(async token =>
            {
                T outcome = await work(token).ConfigureAwait(false);
                Crash(markerPath, "before-started-commit", 0, "started-written");
                return outcome;
            }, ct);
    }

    private sealed class CrashAfterStatusWriteStore(
        IImportBatchStore inner,
        AmbientDbScope scope,
        string markerPath) : IImportBatchStore
    {
        public Task<long> CreateStartedAsync(
            ImportBatch batch,
            CancellationToken ct = default) =>
            inner.CreateStartedAsync(batch, ct);

        public async Task<bool> CompleteAsync(
            long batchId,
            ImportBatchCompletion completion,
            CancellationToken ct = default)
        {
            bool completed = await inner.CompleteAsync(batchId, completion, ct).ConfigureAwait(false);
            if (completed && scope.HasActiveUnit)
            {
                Crash(markerPath, "before-data-commit", batchId, "status-written");
            }

            return completed;
        }

        public Task<ImportBatch?> FindAsync(long batchId, CancellationToken ct = default) =>
            inner.FindAsync(batchId, ct);
    }

    private sealed class StudentCommitter(AmbientDbScope scope) : IImportCommitter
    {
        public ImportKind Kind => ImportKind.MassarStudents;

        public async Task<ImportCommitResult> CommitAsync(
            IReadOnlyList<ImportRow> validRows,
            ImportReviewReport review,
            ImportContext context,
            CancellationToken ct = default)
        {
            await using DbContextLease lease = scope.Lease();
            lease.Context.Students.Add(new Student
            {
                Code = "CRASH-PROBE",
                FullName = "Crash probe student",
                SchoolYear = context.SchoolYear,
                CycleCode = context.CycleCode,
            });
            await lease.Context.SaveChangesAsync(ct).ConfigureAwait(false);

            return new ImportCommitResult(
                Kind: Kind,
                FileName: review.FileName,
                CommittedRows: 1,
                SkippedRows: 0,
                Rejects: Array.Empty<RowReject>(),
                SaveState: ImportSaveState.FullySaved);
        }
    }

    private sealed class PassingValidator : IImportValidator
    {
        public ImportKind Kind => ImportKind.MassarStudents;

        public Task<ImportReviewReport> ValidateAsync(
            IReadOnlyList<ImportRow> rows,
            string fileName,
            ImportContext context,
            CancellationToken ct = default) =>
            Task.FromResult(new ImportReviewReport(
                Kind,
                fileName,
                rows.Count,
                rows.Count,
                Array.Empty<RowReject>(),
                Array.Empty<string>(),
                CanCommit: true));
    }

    private sealed class FixedActorProvider(ActorContext actor) : IActorProvider
    {
        public ActorContext Current { get; } = actor;
    }

    private sealed class FixedCurrentUser : ICurrentUser
    {
        public long? UserId => ActorId;

        public string? UserName => "import-batch-crash-probe";
    }

    private sealed record ProbeOptions(
        string DbPath,
        string KeyBase64,
        string Scenario,
        string MarkerPath)
    {
        public static ProbeOptions Parse(string[] args)
        {
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int index = 0; index < args.Length; index += 2)
            {
                if (index + 1 >= args.Length
                    || !args[index].StartsWith("--", StringComparison.Ordinal))
                {
                    throw new ArgumentException("Arguments must be --name value pairs.");
                }

                values[args[index][2..]] = args[index + 1];
            }

            string Get(string name) =>
                values.TryGetValue(name, out string? value) && !string.IsNullOrWhiteSpace(value)
                    ? value
                    : throw new ArgumentException($"Missing --{name}.");

            return new ProbeOptions(
                Get("db"),
                Get("key"),
                Get("scenario"),
                Get("marker"));
        }
    }
}
