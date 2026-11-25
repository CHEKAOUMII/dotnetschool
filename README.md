# dotnetschool Blueprint

## System Overview
Pencil2 (`dotnetschool`) is a standalone, offline-first desktop school management system tailored for Moroccan educational institutions (qualifiant, collégial, and primary cycles). It replaces an earlier Electron/Node.js implementation with a modern, high-performance .NET 10 WPF desktop application featuring an Arabic Right-to-Left (RTL) design system, encrypted SQLCipher persistence, robust import pipelines for official Massar spreadsheets, PPR teacher files, and FET timetable XMLs, academic grade and absence calculation engines, and QuestPDF / FlowDocument report generation with WebView2 in-app PDF preview.

## Subdirectories & System Boundaries
- [dotnet](./dotnet/README.md) - Primary .NET 10 solution housing the core desktop architecture (`src/`), developer tools (`tools/`), test fixtures (`fixtures/`), Windows x64 release dependency materials (`release/`), and unit/integration test suites (`tests/`).
- [legacy](./legacy/README.md) - Legacy JavaScript modules providing grades workbook parsing, import diagnostic codes, Moroccan educational label translations, text and date normalizations, and secondary qualifying level resolution.
- [docs/audits](./docs/audits/README.md) - Read-only data audit runbook and SQL kit for analyzing legacy SQLite databases and establishing lookup normalization policies.

## Global Invariants
- **Academic School Year Boundaries**: The current school year is determined deterministically from the date (1 August of start year through 31 July of following year, inclusive). Historical and closed school years are strictly protected against modification by `IAcademicWriteGuard` and `ClosedYearBackstop`, requiring an active `ConfirmedCorrection` session and `Capability.YearReopen` for historical edits.
- **Database Encryption**: Encryption is enabled by default. Encrypted startup requires a SQLCipher provider and fails closed if `cipher_version` is absent. Explicit `Encryption:Enabled=false` configuration permits plaintext development databases. 256-bit database encryption keys are protected through a three-tier wrapping hierarchy (DPAPI user-bound slot scoped to `DataProtectionScope.CurrentUser`, PBKDF2 user password slot, and 160-bit Crockford Base32 recovery key).
- **Soft Deletes & Audit Retention**: Entities implementing `ISoftDeletable` preserve physical records in storage; deletion operations stamp `DeletedAt` via `AuditSaveChangesInterceptor` and are masked by EF Core global query filters (`deleted_at IS NULL`). Published stage rule rows and submitted calculation issuance records are strictly immutable and protected by dedicated lifecycle guards (`PublishedRuleRowGuard`, `RulePolicyWriteGuard`, `CalculationIssuanceGuard`).
- **Single-Instance & Concurrency Gating**: Application execution enforces a single-instance OS named mutex derived from the SHA-256 digest of the data directory path. Database access is gated through an asynchronous writer-preferring concurrency turnstile (`DatabaseLifecycle`), guaranteeing that shared transactions yield during exclusive operations (database backup, restore, and rekeying).
- **Document Output & Snapshot Isolation**: Printed and PDF-exported documents capture immutable snapshots (`DocumentSnapshotFactory`, `IssuanceFreeze`, `*DocumentSnapshot`) stamped with the document school year's institutional branding (`DocumentBrandingSnapshot`) and enforce bounded single-preview admission (`DocumentOutputService`) over an isolated loopback WebView2 host (`PdfViewerHost`) with atomic file saves (`PdfSaveWriter`).
- **RTL Presentation & Cultural Invariants**: All WPF windows, pages, dialogs, and exported documents enforce Right-to-Left layout (`FlowDirection = RightToLeft`) for Arabic typography, with directional icon glyphs mapped for RTL reading flow.

## Global Side Effects
- **Encrypted Local Storage**: Reads, writes, and migrates local encrypted SQLite database files and WAL/SHM sidecars in `%LOCALAPPDATA%\Pencil2`.
- **Credential, Settings & Preview Staging Files**: Reads and writes local JSON files (`settings.json`, `login.json`, filter stores, encrypted key files) and manages per-session WebView2 profile leases and staged PDF cleanup journals under `%LOCALAPPDATA%\Pencil2\DocumentPreview`.
- **Automated Exit Backups**: Creates timestamped, VACUUM-checkpointed, SHA-256 hashed encrypted database backups and rotation sets on application shutdown (`ShutdownCoordinator` / `App.OnExit`).
- **Diagnostic Logging**: Writes structured diagnostic logs via Serilog rolling file sinks in `%LOCALAPPDATA%\Pencil2\logs`.
- **System Printing & File Exports**: Dispatches print jobs to the Windows spooler queue and writes exported PDF, CSV, Excel, and FET XML files to user-selected filesystem locations.

## System Verification
- Run: `dotnet test dotnet/Pencil2.sln`
