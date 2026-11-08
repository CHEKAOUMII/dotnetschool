# Wave 2 — metadata history query boundary (Pulse / metadata lane)

Status: implementation and test authoring complete. **Not built or executed in-lane**;
the parent owns all gates in the shared dirty worktree. No builds, no tests, no
process termination were run by this lane.

## Parent verification update

- Parent source review confirmed capability/context checks precede ledger reads,
  caller filtering is in SQL, exact-id foreign-context records are refused, and
  unknown-context responses clear source/context/counter fields.
- The parent added a real-reader scenario with 101 stored attempts to verify the
  backend hard ceiling independently of the service's input clamp. Its execution
  awaits the settled Infrastructure test/probe source wave.
- Application build/analyzers and 470 relevant Application tests passed after
  integrating this history service and a parent regression for session-cycle
  loss after preview. See wave2-application-tests.log. This does not establish
  the new reader tests or the crash probe passed.

Scope: only the metadata-history assignment in [wave2-contract.md](wave2-contract.md).
ImportPipeline, the existing metadata model/completion/writer repository, migrations
and snapshot, existing tests, raw policy, UI views/ViewModels and test csproj files
were not touched. Raw retention stays inactive; ticket 05 is still needs-info.

## Delivered — production

### `dotnet/src/Pencil2.Application/ImportCenter/ImportBatchSummary.cs` (new)
Immutable positional record — the typed metadata view of one `import_batches`
row. Carries identity, status, start/finish timestamps, kind, year, cycle, source
file name, stable error code, committed/skipped/rejected counters, count unit,
grade-ledger link and the raw-coverage marker. Deliberately omits source hash,
executor process identity and audit JSON. `HasKnownContext` (computed, not
stored) is true only when school year and cycle are both non-blank; it is the
name for the minimal-exposure rule used by exact-id lookup.

### `dotnet/src/Pencil2.Application/ImportCenter/IImportBatchHistoryReader.cs` (new)
Separate read port — the writer `IImportBatchStore` was not grown and its existing
test doubles are unchanged. Implementations must scope in SQL WHERE clauses,
project summaries directly, and stay free of raw-evidence access.
`ListInScopeAsync` (actor + year + cycle, newest-first, capped) and
`FindOwnAsync` (actor + id only — the final context decision belongs to the
service, mirroring the internal-port pattern of `FindAsync`).

### `dotnet/src/Pencil2.Application/ImportCenter/ImportBatchHistoryService.cs` (new)
`ImportBatchHistoryService` — the only Application entry point for attempt
history. Every call resolves context in this order, **before any ledger read**:
1. session actor via `IActorProvider` (fails closed: `AUTH_REQUIRED` when signed out),
2. `AccessPolicy.Require(actor, Capability.ImportWrite)` (`FORBIDDEN` otherwise),
3. session cycle via `AccessPolicy.RequireCycle` (`CYCLE_REQUIRED` when blank),
4. active data year via the Application.Staff `ISchoolYearProvider`, validated
   with the existing `StudentValidation.RequireSchoolYear` contract
   (`YYYY/YYYY`, `INVALID_SCHOOL_YEAR` when missing/malformed).

`ListAsync(maxCount = 20)` returns the caller's own attempts bound to the
active year and cycle from the reader, clamped to [1, 100].
`GetAsync(batchId)` returns the caller's own attempt bound to the active
context, or null when missing/foreign-actor/other year/other cycle. A caller's
own unknown-context refusal attempt comes back as the **minimal** summary —
identity, status, timestamps, stable refusal code and raw-coverage marker only;
kind, year, cycle, source name, counts, count unit and grade-ledger link are
cleared. Unknown-context attempts never list (the SQL scope excludes them).
No raw read, no audit-JSON decode, no all-user/admin browsing, no role-based
elevation beyond the import capability.

### `dotnet/src/Pencil2.Infrastructure/Repositories/EfImportBatchHistoryReader.cs` (new)
Read-only EF/SQLCipher projection over `import_batches`, same lease pattern as
every repository (joins the ambient unit when one is active, otherwise a short
context). `AsNoTracking`, projection to `ImportBatchSummary` via a shared static
expression (no duplicated projection, no client evaluation), scope pushed into
WHERE clauses, `OrderByDescending(StartedAtUtc)` then `ThenByDescending(Id)`
(ISO-8601 UTC text sorts chronologically), `Take(Math.Clamp(maxCount, 1, 100))`
hard ceiling.

### Registrations (the only two existing files edited)
- `dotnet/src/Pencil2.Infrastructure/Data/ServiceCollectionExtensions.cs`:
  `IImportBatchHistoryReader` → `EfImportBatchHistoryReader` (next to the store).
- `dotnet/src/Pencil2.App/Services/AppComposition.cs`:
  `AddTransient<ImportBatchHistoryService>()` next to the import services; all
  dependencies (`IActorProvider`, Staff `ISchoolYearProvider` via the existing
  `StaffSchoolYearAdapter` singleton, `IImportBatchHistoryReader`) resolve.

## Delivered — tests (authored, not run)

### `dotnet/tests/Pencil2.Application.Tests/ImportCenter/ImportBatchHistoryServiceTests.cs`
Real `ActorContext`/`AccessPolicy`/`StudentValidation`; fake reader port records
the call it received (the security-critical binding), asserting zero ledger
calls when authorization or context resolution fails:
- missing capability → `FORBIDDEN`, reader untouched; signed-out →
  `AUTH_REQUIRED`, reader untouched;
- blank active year and malformed year (`2026-2027`) → `INVALID_SCHOOL_YEAR`,
  reader untouched; blank session cycle → `CYCLE_REQUIRED`, reader untouched;
- negative batch id rejected before any ledger read;
- list call binds caller identity + active year/cycle + default limit 20, and
  `LimitClampsTheResultLimit` (0→1, 5→5, 150→100);
- exact-id: own in-scope attempt returned; own minimal unknown-context refusal
  attempt (all fields populated in the fake) returned with kind/year/cycle/
  source/counts/count-unit/grade-link cleared and refusal code + raw-coverage
  marker preserved; whitespace-bound context treated as unknown context;
- own attempt bound to another year or another cycle → null; unreachable/foreign
  id (reader returns null) → null; in-scope attempt passes identity into the
  port (caller identity, never caller-supplied).

### `dotnet/tests/Pencil2.Infrastructure.Tests/Data/ImportBatchHistoryReaderTests.cs`
Real encrypted SQLCipher database created by applying the real migrations
(same harness as `ImportBatchPersistenceTests`):
- list returns only the caller's own attempts bound to the active year and
  cycle — an other-actor row, another year, another cycle, null/null context,
  year-only context and whitespace context are all excluded (SQL WHERE
  evidence); Started attempts are included;
- deterministic newest-first ordering with an `Id` tie-break for identical
  instants;
- requested row cap respected (`maxCount: 2` → two newest of three);
- `FindOwnAsync` returns the caller's full in-scope attempt; returns the
  caller's own exact-id unknown-context refusal record (minimal exposure is
  enforced by the service, documented in the test); returns the caller's own
  attempt bound to another year (service applies the final scope); never
  returns another actor's attempt; null for a missing id;
- argument validation refuses non-positive ids/limits and blank scope strings.

No default-property/mechanic tests, no compact-record syntax, no mocking of
domain objects, no framework-guarantee tests. Every test maps to a contract
clause (auth before access, explicit context rejection, isolation, ordering,
bounded result, minimal exposure).

## Contract notes / decisions

- Capability for history reads is `Capability.ImportWrite` (the import
  capability shared by the import surface). This grants **metadata only** for
  the caller's own attempts — never raw evidence (ticket 05/08) and never
  other users' attempts. If a separate `ImportReadHistory` capability is
  wanted later, that is a role-matrix decision, not something this lane should
  invent.
- Unknown-context attempts (expired-token refusals recorded before a trusted
  context exists) are excluded from list output by the SQL scope; exact-id
  lookup returns them for their owner only, projected minimally. They can never
  become globally visible and no foreign/other-year/other-cycle bound attempt
  is ever returned.
- The reader does not validate year/cycle format (the service does, once); the
  reader trims and enforces non-blank + positive arguments and clamps
  `maxCount` to 100 as defense in depth.
- The service does not re-filter the list client-side; the SQL WHERE scope is
  the enforcement point and is proven on real SQLCipher.
- `ImportBatchSummary` is a positional record with 15 constructor parameters
  (matching the projection); it is a snapshot DTO, not a behavioral object.
- Active school year is normalized/validated through the existing
  `StudentValidation` contract (`YYYY/YYYY`, trimmed). Stored-row comparison
  uses trimmed ordinal/ignore-case equality consistent with how the pipeline
  binds contexts (`BindContext` uses `OrdinalIgnoreCase` for cycles).

## Commands actually run

- Read `AGENTS.md`, `docs/agents/domain.md`, `GLOSSARY.md`,
  `docs/agents/issue-tracker.md`, `.scratch/import-boundary/spec.md`,
  `validation/wave2-contract.md`, `implementation-contract.md`,
  `issues/03-*.md`, `issues/04-*.md`, `issues/10-*.md`, plus the wave-1 lanes
  and the migration/configuration sources.
- `git status`/`git diff`/`git status --porcelain --untracked-files=all` and
  repository-wide searches to map ownership and pre-existing changes.
- Line-ending normalization of this lane's six new files to the repository's
  CRLF policy (`.editorconfig`); `bare-LF=0` verified afterwards. The two
  one-line edits in existing files preserve their existing content.
- **No `dotnet build`, no `dotnet test`, no migration run, no process was
  stopped.** Compilation and execution are deferred to the parent gate.

## Self-checks applied

- clean-code-guard (live mode) and test-guard applied while writing and as a
  post-pass. Flagged and fixed before delivery: shared expression-tree
  projection instead of a duplicated 15-argument initializer, redundant
  seeding/argument lines, a nonsensical tautological assertion in the first
  draft of the SQLCipher isolation test, a compile-unsafe nullable-tuple
  comparison in the fake-reader assertions, and `ThrowsAnyAsync<ArgumentException>`
  for the whitespace-argument cases. `result` locals kept as the surrounding
  test files use them. No pass-through helper was added (every new function
  carries authorization, scoping, validation or a real projection).
- Architecture-guard compatibility (read-prefix methods only,
  `AccessPolicy.Require(... Capability.ImportWrite)` on one line) so
  `ApplicationAuthorizationArchitectureTests` stays green in principle; the
  service is not a write service and is not allowlist-eligible.

## Limitations / follow-ups

- **Nothing was compiled or executed.** The net10 analyzer set
  (`TreatWarningsAsErrors`, `AnalysisMode=Recommended`,
  `EnforceCodeStyleInBuild`) may still surface findings in the new files; the
  parent gate must run build + the two new test classes + the architecture
  suite before this can be called delivered.
- SQLCipher list ordering relies on the canonical ISO-8601 UTC text
  representation ordering chronologically — true for the current
  `ApplyUtcTextConventions` converter, and exercised by the ordering test.
- Case-insensitive stored-value comparison is by parameter trim + ignore-case;
  canonical storage is assumed (pipeline binds trimmed catalog values). A
  mismatched case in stored data would hide the row from list output, never
  leak one.
- No consumer is wired: the recent-imports UI migration (ticket 04/10) is
  explicitly later work; `IAuditReader`-based recent history is untouched.
- `ImportBatchHistoryReaderTests` seeds rows by direct EF insert (bypassing
  `CreateStartedAsync` validation) because it tests the read path; this is
  deliberate and mirrors `ImportBatchPersistenceTests`.
- Raw provenance remains `not_captured`; this delivery changes nothing about
  ticket 05/08. Unknown-context refusal records remain the only ledger rows
  visible via exact-id to their owning caller.
- DI registration is by type; no composition snapshot tests exist to update,
  and none were added.
