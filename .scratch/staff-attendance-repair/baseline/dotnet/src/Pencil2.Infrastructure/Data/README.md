# Data

## Overview

Entity Framework Core database context (`Pencil2DbContext`), unit of work implementation, ambient database scope leases, closed-year backstops, correction plans, and entity type configurations (`Pencil2.Infrastructure.Data`).

## Subdirectories & Boundaries

- Absences: [./Absences/README.md](./Absences/README.md) — Idempotent SQL backfill migration utility populating normalized daily absence records.
- Grades: [./Grades/README.md](./Grades/README.md) — Idempotent backfill migration utility populating canonical subject codes and assessment types.
- Issuance: [./Issuance/README.md](./Issuance/README.md) — Entity Framework Core configuration and immutability lifecycle guard for academic calculation issuance audit records.
- Lookups: [./Lookups/README.md](./Lookups/README.md) — Mapping configurations, seed data catalogs, startup seeder, and CSV reference data loaders for academic lookups.
- StageRules: [./StageRules/README.md](./StageRules/README.md) — Stage rule set stores, reference data services, rule package services, revision publishers, and published rule immutability guards.
