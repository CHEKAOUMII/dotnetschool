# ImportBatchCrashProbe

## Overview

Standalone diagnostic child-process probe executable invoked by import-batch crash tests (`ImportBatchCrashTests`). Executes the real `ImportPipeline` against an encrypted SQLCipher database and intentionally terminates abruptly via `Environment.Exit(17)` at one of four critical transaction points (`before-started-commit`, `after-started`, `before-data-commit`, `after-data-commit`). This allows the parent test process to reopen the database after termination and verify that durable state, rollback guarantees, and batch attempt records match expected persistence contracts.

## Interface

- `[Program.cs:ImportBatchCrashProbe.Program]` — Internal static entry class containing `Main(string[] args)`.
- `[Program.cs:Program.CrashExitCode]` — Constant exit code `17` emitted when an intentional probe crash occurs.
- `[Program.cs:Program.ProbeOptions]` — CLI options record parsed from arguments: `--db <path>`, `--key <base64>`, `--scenario <string>`, `--marker <path>`.
- `[Program.cs:Program.CrashAfterStartedStore]` — `IImportBatchStore` decorator crashing immediately after `CreateStartedAsync` completes.
- `[Program.cs:Program.CrashBeforeStartedCommitUnit]` — `IUnitOfWork` decorator crashing inside `ExecuteAsync` before the started batch transaction commits.
- `[Program.cs:Program.CrashAfterStatusWriteStore]` — `IImportBatchStore` decorator crashing after `CompleteAsync` when `AmbientDbScope.HasActiveUnit` is active.
- `[Program.cs:Program.StudentCommitter]` — `IImportCommitter` test implementation inserting a student entity into `Pencil2DbContext`.
- `[Program.cs:Program.PassingValidator]` — `IImportValidator` test implementation returning valid `ImportReviewReport`.
- `[Program.cs:Program.FixedActorProvider]` — `IActorProvider` supplying principal actor context.
- `[Program.cs:Program.FixedCurrentUser]` — `ICurrentUser` supplying fixed user ID `7` and name.

## Invariants

- `[Program.cs:Program.ProbeOptions.Parse]` — Requires exact `--name value` paired arguments; throws `ArgumentException` if `--db`, `--key`, `--scenario`, or `--marker` is missing or whitespace.
- `[Program.cs:Program.Main]` — Supported scenarios:
  - `"before-started-commit"`: crashes with marker detail `"started-written"` prior to transaction commit.
  - `"after-started"`: crashes with marker detail `"started"` and recorded batch ID after batch record commit.
  - `"before-data-commit"`: crashes with marker detail `"status-written"` after status update when `AmbientDbScope.HasActiveUnit` is true.
  - `"after-data-commit"`: crashes with exit code 17 and detail `"committed"` only if pipeline commit succeeds with non-null `ImportBatchId`.
- `[Program.cs:Program.WriteMarker]` — Atomic marker persistence: writes formatted ASCII marker `"{scenario}|{batchId}|{detail}"` to `MarkerPath` before triggering process exit.
- `[Program.cs:Program.Main]` — Missed crash detection: returns exit code 19 if execution completes without triggering the requested scenario crash, or exit code 18 if commit fails unexpectedly in `after-data-commit`.

## Side Effects

- `[Program.cs:Program.Crash]` — Terminates the executing process abruptly via `Environment.Exit(17)`.
- `[Program.cs:Program.WriteMarker]` — Writes or overwrites marker text file at `MarkerPath` via `File.WriteAllText`.
- `[Program.cs:Program.Main]` — Opens and mutates encrypted SQLCipher SQLite database at `options.DbPath` using raw symmetric key.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj --filter FullyQualifiedName~ImportBatchCrashTests`
