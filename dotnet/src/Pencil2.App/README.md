# Pencil2.App

## Overview

Main WPF desktop application for the Pencil2 School Management system, providing the application entry point, lifecycle management, host dependency injection, database key unlock orchestration, and modular navigation across all academic management subdomains.

## Interface

- `[App.xaml.cs:App]` — `public partial class App : System.Windows.Application` entry point and application lifecycle orchestrator.
- `[Diagnostics/AgentUiBridge.cs:AgentUiBridge]` — Debug-only, environment-gated semantic UI snapshot endpoint for `.uitest snapshot`; read-only by default, local-user-only, payload-bounded, and absent from Release.

## Invariants

- `[App.xaml.cs:App.OnStartup]` — Configures `ShutdownMode.OnExplicitShutdown` initially (switching to `OnMainWindowClose` once `ShellWindow` is created), overrides `FrameworkElement.LanguageProperty` once per process via `EnsureLanguageConfigured()`, verifies SQLCipher encryption provider initialization (`SqliteConnectionFactory.AssertCipherProvider()`) before accessing database, enforces single-instance execution via `SingleInstanceService.TryAcquire`, and applies persisted theme to `Application.Resources` before opening any window.
- `[App.xaml.cs:App.OnSessionEnding]` / `[App.xaml.cs:App.OnExit]` — Cancels OS session ending while running at most one bounded `ShutdownCoordinator` exit backup (`ExitBackupTimeout`), waits on an already-attempted exit backup in `OnExit` instead of starting a second backup, stops/disposes the host, and releases the single-instance mutex.

## Side Effects

- `[App.xaml.cs:App.OnStartup]` — Initializes bootstrap Serilog logging and Microsoft.Extensions.Hosting `IHost`, acquires OS mutex, wires `IDocumentPreviewPresentation` and `IDocumentOutputService` into `ShellViewModel`/`ShellWindow`, runs unlock/migration/lookup-seed/first-run-setup/login sequence, loads page role overrides, navigates to initial page, and starts background audit retention via `StartAuditRetention`.
- `[App.xaml.cs:App.OnExit]` — Runs or awaits routine exit backup (`BackupOnExit` / `ShutdownCoordinator`), stops and disposes `IHost`, releases operating system mutex, and flushes Serilog (`Log.CloseAndFlush`).
- Debug bridge startup requires `PENCIL2_AGENT_BRIDGE=1` and does not register a mutation endpoint. It must not expose student/teacher identifiers, contact/health data, credentials, or recovery values.

## Subdirectories & Boundaries

- Absences: [Absences](./Absences/README.md) — Student attendance tracking, daily roll call, weekly grids, absence analytics, and historical corrections.
- Common: [Common](./Common/README.md) — Shared MVVM bases, exception triage, WebView2/QuestPDF document preview & branding (`./Common/Documents/README.md`), print previews, and session contracts.
- Correspondence: [Correspondence](./Correspondence/README.md) — Student correspondence letters, administrative dispatches, and print tracking.
- Dashboard: [Dashboard](./Dashboard/README.md) — Executive metrics, student demographics, and school year journey statistics.
- Exams: [Exams](./Exams/README.md) — Examination scheduling, room seat allocations, and proctor assignments.
- Grades: [Grades](./Grades/README.md) — Grade sheets, test score recording, teacher corrections, and calculated averages.
- ImportCenter: [ImportCenter](./ImportCenter/README.md) — File ingestion pipelines for Massar exports, student rosters, absences, grades, and FET XML.
- Navigation: [Navigation](./Navigation/README.md) — Routing, page registrations, dirty-page guards, and role-based permissions.
- Properties: [Properties](./Properties/README.md) — Publish profiles and deployment configuration.
- Reports: [Reports](./Reports/README.md) — Report definition catalog, validation, PDF rendering, and document exports.
- Resources: [Resources](./Resources/README.md) — Application string resource dictionaries (Arabic, English, French).
- Services: [Services](./Services/README.md) — Host composition, database lifecycle turnstile, DI configuration, and messaging.
- Settings: [Settings](./Settings/README.md) — Institutional school identity, user accounts, and initial setup wizards.
- Shell: [Shell](./Shell/README.md) — Main desktop window, sidebar accordion, destination switcher, and shutdown coordination.
- Staff: [Staff](./Staff/README.md) — Staff attendance, daily administrative logs, compensation, and inspection records.
- StageRules: [StageRules](./StageRules/README.md) — Stage passing criteria, subject weightings, and official rule provisioning.
- Startup: [Startup](./Startup/README.md) — Bootstrap sequencing, DPAPI/recovery database unlocking, and login dialogs.
- StudentProfile: [StudentProfile](./StudentProfile/README.md) — Comprehensive 360-degree student profile, risk analysis, and certificate issuance.
- Students: [Students](./Students/README.md) — Student directory rosters, identity cards, registration forms, and transfer movements.
- Teachers: [Teachers](./Teachers/README.md) — Teacher directory, assignments, affiliations, and roster printing.
- Timetable: [Timetable](./Timetable/README.md) — Weekly interactive schedule grid, conflict detection, redistribution, and output exports.
- UnresolvedWorklist: [UnresolvedWorklist](./UnresolvedWorklist/README.md) — Review and re-resolution of ambiguous or unmapped import data.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
