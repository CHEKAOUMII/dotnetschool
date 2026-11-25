# Importer

## Overview

Electron SQLite legacy database migration engine, schema version validation, batch streaming pipelines, timestamp normalization, and target database writers (`Pencil2.Infrastructure.Importer`).

## Interface

- `[IElectronDbImporter.cs:ImportOptions]` / `[IElectronDbImporter.cs:ImportReject]` / `[IElectronDbImporter.cs:TableImportResult]` / `[IElectronDbImporter.cs:ImportReport]` / `[IElectronDbImporter.cs:ImportColumnKind]` / `[IElectronDbImporter.cs:ImportBatchResult]` — Pipeline options (`BatchSize = 500`), reject/batch diagnostics, and report models.
- `[IElectronDbImporter.cs:IImportTarget]` / `[IElectronDbImporter.cs:IElectronDbImporter]` — Streaming target and importer service contracts.
- `[ElectronDbImporter.cs:ElectronDbImporter]` — `public sealed class ElectronDbImporter : IElectronDbImporter` exposing `ResolveStage` and `ImportAsync`.
- `[ImportTables.cs:ImportTables]` — Static table ordering (`OrderedTables`), drop rules (`DropTables`, `IsDropped`), table/column overrides (`TargetTableFor`, `TargetColumnFor`), `MapLegacyCycleCode`, and `TimestampColumns` / `IsTimestampColumn`.
- `[SqliteImportTarget.cs:SqliteImportTarget]` — `public sealed class SqliteImportTarget : IImportTarget, IAsyncDisposable` (`SkippedTables`, `NullCoercions`, `DroppedColumns`, `LookupQuarantinedRows`, `BeginTableAsync`, `WriteBatchAsync`, `BuildUpsertSql`, `WriteUnresolvedAsync`, `CompleteTableAsync`, `CommitAsync`, `RollbackAsync`, `GetColumnKindsAsync`).
- `[TimestampNormalizer.cs:TimestampNormalizer]` — Static normalizer exposing `Format`, `DateFormat`, `Normalize`, `NormalizeDate`, and `BackfillAudits`.
- Subdirectory: `./LookupResolve/README.md` — Lookup resolution engine, catalog caching, fuzzy suggestion worklist, alias migration, and unresolved reference persistence.

## Invariants

- `[ElectronDbImporter.cs:ElectronDbImporter.ImportCoreAsync]` — Fails closed with `InvalidOperationException` if `SourceDbPath` is missing, `PRAGMA integrity_check` does not return `"ok"`, or `schema_migrations` version is below `ExpectedSchemaVersion`; rejects source tables absent from both `OrderedTables` and `DropTables`.
- `[ImportTables.cs:ImportTables.IsDropped]` — Drops tables listed in `DropTables` or prefixed with `sync_`, `owner_sync_`, or `license`.
- `[TimestampNormalizer.cs:TimestampNormalizer.Normalize]` — Restricts epoch-ms timestamps to `[946684800000L, 4102444800000L]` (2000-01-01 through 2100-01-01) and rejects unparseable timestamps/dates without throwing.
- `[SqliteImportTarget.cs:SqliteImportTarget.WriteBatchAsync]` / `[SqliteImportTarget.cs:SqliteImportTarget.BuildUpsertSql]` — Rejects rows missing `NOT NULL` foreign keys or invalid enum values, pre-checks natural-key conflicts, quarantines missing `NOT NULL` lookup-bound columns, and preserves `created_at` on `ON CONFLICT DO UPDATE`.
- `[SqliteImportTarget.cs:SqliteImportTarget.WriteUnresolvedAsync]` — Updates `unresolved_reference` on conflict only when `status = 'pending'`, preserving reviewed rows.

## Side Effects

- `[ElectronDbImporter.cs:ElectronDbImporter.ImportCoreAsync]` — Calls `SqliteConnectionFactory.EnsureInitialized()`, opens a read-only `SqliteConnection` to `SourceDbPath`, streams batches to `IImportTarget` (or rolls back via `RollbackAsync` on failure), invokes `ResolveStage` hooks, and runs `GradeAssessmentBackfill.RunAsync` and `AbsenceDayBackfill.RunAsync` post-commit when `DryRun == false`.
- `[ElectronDbImporter.cs:ElectronDbImporter.WriteReportsAsync]` — Creates `ReportDirectory` and writes `import-report.json` and `import-report.md` when configured.
- `[SqliteImportTarget.cs:SqliteImportTarget]` — Opens a `Pencil2DbContext` transaction, prepares and executes SQLite upsert/probe commands, writes an `AuditLogEntry` in `CommitAsync`, and rolls back uncommitted work in `DisposeAsync`.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj`
