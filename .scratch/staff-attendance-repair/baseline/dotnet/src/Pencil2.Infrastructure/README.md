# Pencil2.Infrastructure

## Overview

Core infrastructure layer for Pencil2 providing encrypted SQLCipher persistence, Entity Framework Core repositories, audit logging, online backups, authentication, external import readers, database migration pipelines, and reporting catalogs.

## Subdirectories & Boundaries

- AttadbirImport: [./AttadbirImport/README.md](./AttadbirImport/README.md) — Clean-room concept-level mapping and import service contracts for legacy Attadbir (.mdb) CSV exports.
- Audit: [./Audit/README.md](./Audit/README.md) — Entity Framework Core audit log persistence, change interceptor, soft-delete enforcement, sensitive field redaction, admin audit reader, and periodic retention purger.
- Auth: [./Auth/README.md](./Auth/README.md) — Authentication infrastructure services providing PBKDF2-SHA256 password hashing with legacy Electron scrypt verification.
- Backup: [./Backup/README.md](./Backup/README.md) — Encrypted online SQLite backup generation, three-tier rotation retention policy, SHA-256 manifest sidecar creation, backup validation, and safe restore workflows.
- Data: [./Data/README.md](./Data/README.md) — Entity Framework Core database context, unit of work, ambient database scope leases, closed-year backstops, correction plans, and entity configurations.
- Encryption: [./Encryption/README.md](./Encryption/README.md) — SQLCipher database encryption provider, 256-bit key wrapping hierarchy, key source buffer lifecycle, and SQLite connection factories.
- ImportCenter: [./ImportCenter/README.md](./ImportCenter/README.md) — Import center infrastructure services and readers for parsing external academic records, timetable exports, and ministry data files.
- Importer: [./Importer/README.md](./Importer/README.md) — Electron SQLite legacy database migration engine, schema version validation, batch streaming pipelines, timestamp normalization, and target database writers.
- Migrations: [./Migrations/README.md](./Migrations/README.md) — Entity Framework Core SQLite database migrations, schema snapshots, and design-time DbContext factory.
- reference-data: [./reference-data/README.md](./reference-data/README.md) — Static national reference data CSV files providing official seed definitions for cycles, education levels, streams, exam counts, coefficients, and subject weights.
- Reporting: [./Reporting/README.md](./Reporting/README.md) — Report definition catalog, page geometry standards, required field validation, and PDF rendering abstractions.
- Repositories: [./Repositories/README.md](./Repositories/README.md) — Entity Framework Core repository and historical correction store implementations for domain aggregates.
