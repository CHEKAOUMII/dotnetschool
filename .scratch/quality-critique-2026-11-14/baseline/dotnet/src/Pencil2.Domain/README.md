# Pencil2.Domain

## Overview

Core domain library for the school management system, housing business models, domain entities, value objects, calculations, validation rules, and audit markers structured into modular domain packages.

## Subdirectories & Boundaries

- Absences: [./Absences/README.md](./Absences/README.md) - Student absence tracking, medical certificate range expansion, analytics aggregation ladders, attendance rate calculation, month format validation, class session status, correspondence letters, and school holidays.
- Calendar: [./Calendar/README.md](./Calendar/README.md) - Academic school-year calendar records, persisted row entity, format validation, current school year derivation (1 August through 31 July), lifecycle state evaluation, writability checks, and session default-year resolution.
- Common: [./Common/README.md](./Common/README.md) - Foundational domain contracts, entity base classes, audit markers, actor abstractions, and user-safe exception types shared across `Pencil2.Domain` packages.
- Grading: [./Grading/README.md](./Grading/README.md) - Academic stage rules, coefficient and exam-count models, grade band classification, grade coercion and half-up rounding, mention and class-report comment scales, canonical subject catalog, and grade import provenance ledgers.
- Identity: [./Identity/README.md](./Identity/README.md) - Domain entity records for user accounts, cycle access grants, system settings, school identity metadata, page role permissions, and transient login-attempt tracking.
- Importing: [./Importing/README.md](./Importing/README.md) - General import-attempt lifecycle status enumeration and metadata ledger entity.
- Issuance: [./Issuance/README.md](./Issuance/README.md) - Academic calculation issuance records, durable printing provenance, snapshot hash tracking, and issuance lifecycle statuses.
- Lookups: [./Lookups/README.md](./Lookups/README.md) - Canonical lookup normalization, catalog masters (cycles, education levels, subjects, streams), alias entities, grading profiles and rules, reference data change audit logging, section groupings, teaching assignments, and unresolved import references.
- Profile: [./Profile/README.md](./Profile/README.md) - Student profile tab schemas, Arabic field-option catalogs, orientation error definitions and transition metadata, multi-layer risk assessment records, and persisted profile/risk snapshot entities.
- Staff: [./Staff/README.md](./Staff/README.md) - Staff attendance and absence-period enumerations and canonical persistence code formatters/parsers.
- Students: [./Students/README.md](./Students/README.md) - Student roster entities, document checklist items, enrollment movements, status/movement code parsers, validation exceptions, and age calculation utilities.
- Teachers: [./Teachers/README.md](./Teachers/README.md) - Teacher roster entities, cycle affiliations, ministry function classifications, staff attendance and absence records, compensation and support sessions, timetable rows, and auxiliary school operations entities.
