# Shared PostgreSQL 19 behind Pencil2.Server for multi-user deployment

Status: accepted target architecture (amended 2026-12-09 to target PostgreSQL 19). Date: 2026-12-08; amended 2026-12-09.

This ADR defines the multi-user server and database architecture for Pencil2, moving production persistence from per-workstation encrypted SQLite (SQLCipher) to a shared PostgreSQL 19 database behind `Pencil2.Server`. It complements [ADR-0001](0001-import-boundary-and-raw-row-provenance.md) and amends the single-workstation SQLite assumptions in [ADR-0002](0002-import-attempt-lifecycle-and-raw-retention.md#addendum-2026-12-08-postgresql-and-pencil2server-amendments).

## Considered alternatives

| Option | Benefit | Cost and disposition |
| --- | --- | --- |
| Direct WPF-to-PostgreSQL connections from workstations | No intermediate HTTP service | Exposes database port/credentials to every client, prevents centralized session revocation, `ConfirmedCorrection` enforcement, and coarse round-trip batching. Rejected. |
| Dual SQLite + PostgreSQL production modes | Incremental workstation rollout | Doubles schema, concurrency, locking, and support surface indefinitely. Rejected; SQLite is retained for automated tests only. |
| Shared PostgreSQL 19 behind `Pencil2.Server` (ASP.NET Core `.NET 10`) | Centralizes auth, locking, transactions, and schema migrations while keeping PostgreSQL off external networks | Requires server hosting, coarse Facade APIs, and cross-platform `Pencil2.Infrastructure`. **Accepted target architecture.** |

## Server topology, hosting, and data residency

1. **Application and database boundary:** All production multi-user persistence flows through `Pencil2.Server` (ASP.NET Core on `.NET 10`) backed by a shared PostgreSQL 19 instance. PostgreSQL port `5432` is **never** published on the Docker host; server-to-database traffic stays strictly on an internal Docker network so Docker's `iptables` rules cannot bypass host `ufw` firewall policy.
2. **WPF desktop client role:** The existing WPF desktop application (`Pencil2`) remains the staff UI and keeps local client-side document generation—QuestPDF and FlowDocument printing, plus ClosedXML spreadsheet exports—communicating with `Pencil2.Server` over HTTPS.
3. **Production hosting and portability:** Production runs on an Ubuntu Linux server in **Oracle Cloud Infrastructure `af-casablanca-1` (Casablanca, Morocco)** (`51.170.128.0/20`). Packaging via Docker, PostgreSQL 19, and ASP.NET Core keeps the deployment portable to an on-premises school LAN Ubuntu server if operational needs change.
4. **Institutional data-residency policy:** All real student records, staff records, import evidence, and database backups remain inside Morocco. This institutional policy is informed by Moroccan Law 09-08 and [CNDP conditions](https://www.cndp.ma/conditions/) without this ADR claiming a formal legal applicability determination.

## SQLite retention scope and cross-platform Infrastructure

- **SQLite for tests only:** SQLite is retained strictly for automated test suites and local developer test fixtures. It will **not** be maintained as a second production database mode after cutover.
- **Legacy Electron importer boundary:** The legacy Electron importer (`ElectronDbImporter` and its companion legacy import code) remains explicitly SQLite-only and is not migrated to PostgreSQL.
- **Cross-platform `Pencil2.Infrastructure`:** `Pencil2.Infrastructure` moves from Windows-only targeting to cross-platform `net10.0` so `Pencil2.Server` can host repositories, migrations, and domain services on Ubuntu Linux. Windows-only APIs such as DPAPI (`ProtectedData`) are explicitly guarded behind OS platform checks or Windows-specific adapters so Linux server execution never invokes Windows primitives.

## Baseline schema decisions (`0001_PostgreSqlBaseline`)

- **Deterministic collation (`LC_COLLATE = 'C'`):** The PostgreSQL database is initialized with `LC_COLLATE = 'C'` so sorting of student rosters, sections, and printed documents remains byte-order deterministic across OS upgrades and glibc locale changes.
- **ISO-8601 UTC millisecond `TEXT` timestamps:** `0001_PostgreSqlBaseline` preserves ISO-8601 UTC millisecond `TEXT` date/timestamp columns, retaining existing `updated_at` `IsConcurrencyToken()` optimistic concurrency checks and `StampedAtUtc` semantics across application services.
- **Deferred native PostgreSQL temporal/system tokens:** Migrating `TEXT` timestamps to native `timestamptz` and replacing `updated_at` with PostgreSQL `xmin` system-column concurrency tokens are explicitly deferred from the baseline to avoid dual-semantics drift and unnecessary cutover risk.

## Concurrency, locking, security, and API contract

| Concern | Decision | Rationale |
| --- | --- | --- |
| Request identity & scope | Per-request `ICurrentUser` and `AmbientDbScope` covering **all** write paths (not only `EfUnitOfWork`) | Prevents cross-request identity or ambient transaction bleed across concurrent HTTP requests on ASP.NET Core threads. |
| Attendance concurrency (`AbsenceService`) | Acquire per-`(student, year, month)` lock **before** the first read | Prevents concurrent updates to an **Absence day** from racing on stale **Absence total** aggregates. |
| School-year state guard (`ClosedYearBackstop`) | `pg_advisory_xact_lock_shared` for guarded writes and exclusive `pg_advisory_xact_lock` for **School-year state** transitions, followed by a post-lock re-read of `school_years` | Under `Serializable` isolation, reading `school_years` before taking the advisory lock would observe a stale snapshot; re-reading after lock acquisition guarantees the guard evaluates committed state. |
| Authentication & sessions | Opaque, revocable server-issued sessions | Supports immediate server-side revocation, bounded lifetimes, and server-bound staged upload ownership. |
| Academic request context | Explicit `(CycleCode, SessionSchoolYear)` carried per request | Scopes every query and command to the user's active **Education cycle** and **Session school year** without mutable server-side global state. |
| Historical mutations (`ConfirmedCorrection`) | Explicit HTTP command/token envelope enforced across 12+ modules | Preserves single-use, actor-, cycle-, **Historical school year**-, capability-, target-, and reason-bound **Confirmed correction** semantics across the client/server boundary. |
| Client & config versioning | `X-App-Min-Version` and `X-Config-Version` HTTP headers | Allows `Pencil2.Server` to reject outdated WPF clients and signal configuration cache invalidation immediately. |
| API granularity | Coarse screen-level Facades targeting 1 round-trip per user gesture | Avoids chatty entity-level round-trips over WAN/LAN latency to Casablanca (`af-casablanca-1`) while encapsulating transaction boundaries server-side. |

## Rollout phases and cutover gates

- **No Phase 2 production use:** Phase 2 staging and verification run exclusively with synthetic datasets; no real student or staff data is permitted on staging infrastructure prior to production readiness.
- **Phase 4 production cutover requirements:** Cutover from local SQLCipher SQLite to shared PostgreSQL 19 requires:
  1. SQLCipher-decrypted pre-flight integrity and schema checks on the source database.
  2. Two full migration dry runs achieving **100% reconciliation** between source SQLite records and PostgreSQL targets.
  3. Explicit Go/No-Go sign-off against verification gates.
  4. A defined rollback window before retiring local SQLite production writes.

## Production PostgreSQL 19 approval on 2026-12-09

The owner approved PostgreSQL 19 for production after two isolated PostgreSQL 19.0 dry runs on `0001_PostgreSqlBaseline` achieved 100% reconciliation across 61 tables and 13,463 rows per run. Both transactions rolled back, and the reports remain on the isolated machine. Production and synthetic staging use `postgres:19.0-alpine`.

Docker mounts `pencil2_pg19_data` for production and `pencil2_staging_pg19_data` for synthetic staging at `/var/lib/postgresql`. If a PostgreSQL 17 volume (`pencil2_pgdata`) already exists, moving its data into 19 requires a separate upgrade or logical restore.

Phase 4 cutover still requires practical acceptance with both offices and explicit Go/No-Go sign-off.

## Consequences

This architecture enables concurrent multi-workstation staff operations, centralized authorization and auditability, and Morocco-resident encrypted hosting while keeping the WPF desktop UI, printing, and Excel export workflows intact. It introduces server operational duties (Docker network isolation, PostgreSQL backups, TLS termination, and versioned client rollout), requires all write paths to honor request-scoped ambient context and advisory-lock ordering, and defers native `timestamptz`/`xmin` adoption until after stable PostgreSQL cutover.
