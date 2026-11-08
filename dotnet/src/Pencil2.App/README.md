# Pencil2.App

## Overview

Main WPF desktop application for the Pencil2 School Management system, providing the application entry point, lifecycle management, host dependency injection, database key unlock orchestration, and modular navigation across all academic management subdomains.

## Interface

- `[App.xaml.cs:App]` — `public partial class App : System.Windows.Application` entry point and application lifecycle orchestrator.

## Invariants

- `[App.xaml.cs:App.OnStartup]` — Verifies SQLCipher encryption provider initialization (`SqliteConnectionFactory.AssertCipherProvider()`) before accessing database.
- `[App.xaml.cs:App.OnStartup]` — Enforces single-instance execution via `SingleInstanceService.TryAcquire`, exiting immediately if another instance is already running.
- `[App.xaml.cs:App.OnStartup]` — Applies persisted theme to `Application.Resources` before opening any window.
- `[App.xaml.cs:App.OnExit]` — Coordinates routine exit backup and disposes the host and system mutex.

## Side Effects

- `[App.xaml.cs:App.OnStartup]` — Initializes Microsoft.Extensions.Hosting `IHost`, creates `ShellWindow`, navigates to initial page, and starts background audit retention.
- `[App.xaml.cs:App.OnExit]` — Releases operating system mutex and disposes application services.

## Subdirectories & Boundaries

- Absences: [Absences](./Absences/README.md) — Student attendance tracking, daily roll call, and absence analytics.
- Common: [Common](./Common/README.md) — Shared MVVM bases, exception triage, print previews, and session contracts.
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
