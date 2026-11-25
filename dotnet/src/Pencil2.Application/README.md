# Pencil2.Application

## Overview

Core application service layer for Pencil2, coordinating domain use cases, security and session guards, transactional units of work, student/staff registers, timetable workspaces, exam schedules, grading calculations, and centralized data imports.

## Subdirectories & Boundaries

- Absences: [Absences/README.md](./Absences/README.md) - Daily and monthly absence recording, batch processing, correspondence, and historical corrections.
- Aliases: [Aliases/README.md](./Aliases/README.md) - Arabic/Latin multi-step name matching cascades and normalization.
- Auth: [Auth/README.md](./Auth/README.md) - Authentication, capability-based authorization, academic write guards, lockout policies, and correction sessions.
- Calendar: [Calendar/README.md](./Calendar/README.md) - School-year calendar lifecycle, year closing and reopening, and session default resolution.
- Common: [Common/README.md](./Common/README.md) - Cross-cutting application exceptions.
- Data: [Data/README.md](./Data/README.md) - Transactional unit-of-work abstractions.
- Exams: [Exams/README.md](./Exams/README.md) - Exam session scheduling, room assignments, and fair-load proctor distribution.
- Grades: [Grades/README.md](./Grades/README.md) - Grade records, student averages, subject weighting, teacher reassignment, and official export gates.
- Grading: [Grading/README.md](./Grading/README.md) - Legacy assessment suffixes and Massar subject alias dictionaries.
- ImportCenter: [ImportCenter/README.md](./ImportCenter/README.md) - Centralized data import pipeline, preflight validation, staging, and commit orchestration.
- Issuance: [Issuance/README.md](./Issuance/README.md) - Durable calculation issuance snapshots, fingerprinting, and audit evidence access control.
- Levels: [Levels/README.md](./Levels/README.md) - Educational cycle inference and Qualifiant track level matching.
- Profile: [Profile/README.md](./Profile/README.md) - Student profile tabs, risk indicators, guidance scoring, and stage transitions.
- SettingsMin: [SettingsMin/README.md](./SettingsMin/README.md) - Key-value system settings, school identity, document branding snapshots, image validation, and user account administration.
- Staff: [Staff/README.md](./Staff/README.md) - Staff attendance, inspectors, compensation tracking, daily reports, teacher performance analytics, and tag notes.
- StageRules: [StageRules/README.md](./StageRules/README.md) - Educational stage rules, coefficient/weight resolutions, calculation policy, and offline rule package lifecycles.
- Students: [Students/README.md](./Students/README.md) - Student roster queries/commands, student cards, multi-criteria list filtering, movements, and administrative file tracking.
- Teachers: [Teachers/README.md](./Teachers/README.md) - Teacher registry, cycle affiliations, assignment reviews, and historical corrections.
- Timetable: [Timetable/README.md](./Timetable/README.md) - Interactive timetable workspace, collision detection, move simulation, and grade sync.

## Global Invariants

- `[Auth/AccessPolicy.cs:AccessPolicy.Require]` & `[Auth/AcademicWriteGuard.cs:AcademicWriteGuard.Require]` — Every application mutation enforces capability authorization, non-empty session `CycleCode` scoping, and open-year / `ConfirmedCorrection` write guards (`YearClosed`, `NonCurrentYear`).
- `[Data/IUnitOfWork.cs:IUnitOfWork.ExecuteAsync]` — Multi-step application mutations execute inside an ambient unit-of-work transaction that joins nested scopes and rolls back atomically on failure.
- `[Grades/StudentAverages.cs:StudentAverages.ComputeSemesterFirstAnnualAverage]` & `[StageRules/StageRuleResolver.cs:StageRuleResolver]` — Academic averages compute semesters independently before combining, and official weighted/stage-rule calculations fail closed (`RulesUnavailable` / `MissingRule` / `OfficialExportBlocked`) without inventing defaults.
- `[ImportCenter/ImportPipeline.cs:ImportPipeline]` — Import previews and commits bind `CycleCode` and `ActorUserId` from `IActorProvider`, enforce SHA-256 source/companion integrity and preflight guards, and isolate staging tokens per context revision.

## Global Side Effects

- Domain services across `Absences`, `Calendar`, `Grades`, `ImportCenter`, `Issuance`, `Profile`, `SettingsMin`, `Staff`, `StageRules`, `Students`, `Teachers`, and `Timetable` mutate persistent records and audit logs exclusively through injected repository/store/sink port interfaces inside `IUnitOfWork` boundaries.
- `[ImportCenter/ImportPipeline.cs:ImportPipeline]` & `[Timetable/TimetableXmlExporter.cs:TimetableXmlExporter]` (plus CSV/JSON change report exporters) — Perform disk file reads (hashing/parsing imports) and stream/file exports.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
