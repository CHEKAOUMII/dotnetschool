# System Design & Architecture Review — 2026-11-16

**System:** Pencil2 (`dotnetschool`) — offline-first .NET 10 WPF school-management desktop app for Moroccan institutions.
**Scope:** `dotnet/Pencil2.sln` (Domain, Application, Infrastructure, UI, App), tests, tools, build/release config, ADRs and architecture docs.
**Method:** 10 independent reviewers, one per architectural area, each required to verify claims against source and cite `file:line`. Static review of the current working tree (including uncommitted changes); no full build or test run by the orchestrator.
**Detail reports:** [01 structure](01-solution-structure.md) · [02 domain](02-domain-model.md) · [03 persistence](03-persistence.md) · [04 security](04-security.md) · [05 imports](05-imports.md) · [06 application](06-application-layer.md) · [07 UI](07-ui-architecture.md) · [08 documents](08-documents.md) · [09 testing](09-testing-quality.md) · [10 operations](10-operations-crosscutting.md)

---

## 1. Executive verdict

**A genuinely well-engineered system with clean bones and fragile edges. Overall: 7.0 / 10.**

The compile-time architecture is correct: an acyclic Domain ← Application ← Infrastructure graph, a dependency-free WPF control library, a single composition root, and real ports/adapters. Encryption, persistence safety, import orchestration, concurrency gating, UI discipline and test engineering are all above the norm for a desktop LOB application. No reviewer found a P0 — no normal-path data-loss or remote-exploit defect.

The risk is concentrated where the architecture stops being structural and starts being conventional:

- **Invariants are enforced by convention, not by construction.** The Domain is anemic (~3.2k lines, ~575 public setters); year/issuance/rule invariants live in Application guards, EF interceptors and DB CHECKs, and several guards are bypassable or disagree with the Domain rule they are meant to enforce.
- **Operations that span two stores are not atomic.** Rekey, password-slot promotion, print-spool→DB status, and shutdown→backup each have a partial-failure window that can strand the system or silently misrepresent what happened.
- **Silent degradation is preferred over loud failure.** A failed exit backup only logs; a wrong-year PPR/FET file only warns; a duplicate grade code is "last row wins"; broad catches turn failures into empty data.
- **Documentation describes the target, not the shipped tree.** A dead report renderer is advertised as functional, the README says "machine-bound DPAPI" where code uses `CurrentUser`, ADRs are still "proposed", and the migration plan says Phase 0 has not started.

This is not a rewrite situation. It is a "close the last mile" situation: about 8 fixes are de facto release blockers, and the rest is a sequenced hardening programme.

**Raw findings:** 113 total — 0 P0, 20 P1, 58 P2, 35 P3. Overlaps are consolidated into themes below; counts are per reviewer.

---

## 2. Scorecard

| Area | Rating | P1 | P2 | P3 | Judgment |
|---|---:|---:|---:|---:|---|
| Solution structure & layering | 7.5 | 0 | 4 | 5 | Clean acyclic graph; governance and drift gaps, not structural faults. |
| Domain model & invariants | 5.5 | 4 | 6 | 2 | Strong pure helpers, but thin model and split invariant ownership. |
| Persistence & data access | 7.5 | 2 | 4 | 3 | Disciplined EF/SQLCipher use; year integrity and drift detection are the gaps. |
| Security & encryption | 8.0 | 0 | 3 | 7 | Rigorous for the stated threat model; residual gaps at unlock and key rotation. |
| Import pipelines | 6.5 | 3 | 7 | 2 | Strong orchestration; provenance is ADR-only and two checks are advisory. |
| Application layer & concurrency | 7.0 | 2 | 8 | 2 | Correct turnstile and UoW; partial-failure seams and threading misuse. |
| WPF UI architecture | 8.0 | 0 | 5 | 5 | Disciplined MVVM/RTL; dead shortcuts, localization split, two heavy code-behinds. |
| Document output & reporting | 6.0 | 3 | 7 | 2 | Exceptional evidence freezing; print-path defects and a dead report module. |
| Testing & quality gates | 7.5 | 3 | 7 | 5 | ~3,250 meaningful tests; release boundary is manual. |
| Operations & cross-cutting | 6.0 | 3 | 7 | 2 | Mature failure design, weak field supportability and docs truth. |
| **Overall** | **7.0** | **20** | **58** | **35** | **Strong architecture, weak last mile.** |

Ratings are reviewer judgment, not coverage metrics. A 5.5 does not mean "broken"; it means the layer does not yet carry the responsibility the rest of the system assumes it does.

---

## 3. Architecture as built

```mermaid
graph BT
  D["Pencil2.Domain<br/>net10.0 · 0 refs · 3.2k lines"]
  A["Pencil2.Application<br/>net10.0 · 40k lines"]
  I["Pencil2.Infrastructure<br/>net10.0-windows · 98k lines"]
  U["Pencil2.UI<br/>net10.0-windows · 6.6k lines · 0 project refs"]
  S["Pencil2.App<br/>net10.0-windows · 60k lines · composition root"]
  A --> D
  I --> D
  I --> A
  S --> D
  S --> A
  S --> I
  S --> U
```

The dependency rule holds at compile time: no EF Core, WPF, WebView2 or Infrastructure types leak into Domain or Application; `Pencil2.UI` has zero project references; App is the only composition root. That is the strongest single architectural fact in the review.

What the diagram does not show is where the weight sits. Infrastructure is ~30× the Domain and Application is ~12×. The composition root also performs EF migrations, backfills and reference-data seeding directly, so schema evolution is known in two layers ([S2](01-solution-structure.md)).

---

## 4. What is genuinely strong

1. **Compile-time boundaries and build hygiene.** Acyclic graph, real ports/adapters, nullable enabled, warnings-as-errors, analyzers, deterministic builds, central package management with CVE pinning, PR-triggered Windows CI. [01]
2. **Encryption engineering.** Fail-closed SQLCipher provider assertion, three-tier key wrapping, consistent zeroing, `sqlite3_key`/`rekey` via spans rather than command text, fault-injected rekey tests, 160-bit recovery key, PBKDF2-SHA256 600k with constant-time verify. [04]
3. **Persistence safety.** Mandatory pre-migration backup, unknown-migration refusal, migrate-from-previous-schema tests, soft-delete + in-transaction audit, partial unique indexes, nested unit-of-work semantics, near-universal `AsNoTracking`. [03]
4. **Concurrency gate.** Writer-preferring turnstile with async-flow re-entrancy, explicit self-deadlock guard, and dedicated starvation/re-entrancy tests. No race or deadlock was found. [06]
5. **Import orchestration.** Fail-closed preflight, single-use opaque stages, source hashes checked before/after read and again at commit, one transaction covering data + grade ledger + audit + batch completion, real child-process kill tests, XXE/zip-bomb-safe XML. [05]
6. **Document evidence.** Pre-`await` deep freeze, SHA-256 verification on write and display, an EF guard that defeats forged originals, single-winner issuance transitions, exact-URL loopback PDF preview, atomic staged PDF saves, CSV formula-injection sanitization. [08]
7. **UI discipline.** One `PageViewModel` policy for commands/busy/dirty/cancellation, architecture tests for MVVM and XAML tokens, real dirty-page guards, RTL + LTR islands, bundled Arabic fonts, PerMonitorV2 DPI, AutomationProperties. [07]
8. **Test engineering.** ~3,251 passing tests, real SQLCipher and real migrations, process-boundary crash probes, RFC crypto vectors, SHA-256-pinned goldens, deterministic STA UI testing, hand-written fakes, no mocking framework. [09]
9. **Error supportability.** Error classifier, 8-hex error IDs shown to users and written to logs, localized keys, raw exception messages banned by an architecture test. [10]

---

## 5. Systemic themes

These are the patterns behind the individual findings. Fixing them yields more than fixing findings one by one.

### T1 — Boundaries are real; invariant enforcement is conventional
The project graph is clean, but nothing structural prevents a Domain or Application project from taking an EF/WPF dependency ([S1](01-solution-structure.md)). The Domain is a data bag with public setters ([D5](02-domain-model.md)); lifecycle and immutability guards are external EF hooks, and `ClosedYearBackstop` returns immediately when no snapshot accessor is supplied ([D3](02-domain-model.md)). Authorization is enforced by Application-layer convention plus a scanner that excludes Infrastructure ([SEC-08](04-security.md), [D2](02-domain-model.md)). Soft delete is one query filter with 100+ bypasses ([P2-03](03-persistence.md)).

**Implication:** the system is safe on today's paths and fragile against tomorrow's. The highest-leverage architectural investment is making the critical invariants unrepresentable/unbypassable rather than documented.

### T2 — Invariants have four owners and no single source of truth
Year writability exists in Domain (`IsWritable`), Application (`AcademicWriteGuard`), Infrastructure (`ClosedYearBackstop`) and the DB. They disagree today: the Domain allows Preparing/Active/Reopened, the guards allow only the date-derived current year ([D1](02-domain-model.md)). Page authorization has two SSOTs — a frozen static capability matrix and a DB `page_role_access` table ([D2](02-domain-model.md)). Teacher identity is split per year while every FK to it is year-blind ([D7](02-domain-model.md)).

**Implication:** every invariant needs exactly one owner, with the other layers as defense-in-depth, not independent policy.

### T3 — Multi-store operations are not atomic
- Rekey writes the new key to disk, then swaps memory; failure in between leaves divergence with no rollback ([A1](06-application-layer.md)).
- Password change logs a failed key-slot promotion but returns success; the user can be locked out on restart ([A2](06-application-layer.md)).
- Post-print status uses the cancellable preview token; closing the preview after spooling leaves the record `Prepared` forever ([D-01](08-documents.md)).
- Printing creates a fresh `PrintDialog` without the selected queue, so output can go to the default printer while the audit records the chosen one ([D-02](08-documents.md)).
- Normal close waits indefinitely for the exit backup; backup failure is logged and the app closes cleanly anyway ([OPS-01](10-operations-crosscutting.md), [OPS-02](10-operations-crosscutting.md)).
- Restore moves the DB before clearing sidecars, leaving a power-loss window ([OPS-06](10-operations-crosscutting.md)).

**Implication:** these are all "two systems, one logical transaction" problems. Each needs an explicit commit point, compensation, and a restart-safe recovery path.

### T4 — Silent degradation over loud failure
Failed backup only logs ([OPS-02](10-operations-crosscutting.md)); year-mismatched PPR/FET imports only warn ([I-02](05-imports.md)); duplicate grade codes use last-row-wins and name/section mismatches are warnings ([I-03](05-imports.md)); broad catches turn actor-provider failures into "Unauthorized" and rule-set failures into "incomplete" data ([A5/A6](06-application-layer.md)); advisory-only checks are not in the commit acknowledgement set. For a system whose output is official school records, a warning the operator can click through is not a control.

**Implication:** promote these to blocking or explicit per-row acknowledgement, and make background failures visible in the UI.

### T5 — Documentation is aspirational
A dead `IReportRenderer` is registered as `UnavailablePort` while the README claims QuestPDF parity and verified Arabic shaping ([D-03](08-documents.md)); README says "machine-bound DPAPI" where code uses `CurrentUser` ([SEC-09](04-security.md)); ADR-0001/0002 describe provenance that is not implemented ([I-01](05-imports.md)); the migration plan still says Phase 0 has not started ([OPS-07](10-operations-crosscutting.md)); NavPerf/PdfSpike are absent from the solution ([S4](01-solution-structure.md)); the 2026-11-08 drift report says "no drift" while 2026-11-15 lists dozens of contradictions.

**Implication:** treat docs as a release artifact. A reviewer or operator cannot distinguish shipped from planned today.

### T6 — Domain/Application/Infrastructure imbalance
3.2k Domain lines vs 40k Application vs 98k Infrastructure; averaging lives in Application ([D8](02-domain-model.md)); services reach 700–1500 lines ([A12](06-application-layer.md)); ~6.8k lines of duplicated correction plans, ~500 lines of dead services, and a ~6.2k-line test-only Electron importer in the shipping assembly ([OPS-09](10-operations-crosscutting.md)).

**Implication:** this is the main long-term maintainability risk and the reason invariants keep leaking outward.

### T7 — The release and field-support boundary is under-engineered
CI restores, builds and tests — but never packs, signs or smoke-tests ([TQ-01](09-testing-quality.md)). WebView2 preview and physical printing have no automated seam tests, and issuance is tested on plain SQLite rather than encrypted SQLCipher ([TQ-02/TQ-03](09-testing-quality.md)). There is no coverage gate, no dependency-update automation, no diagnostic bundle, no offsite backup policy, and manual recovery-key custody ([TQ-04/TQ-07](09-testing-quality.md), [OPS-03/OPS-10](10-operations-crosscutting.md)).

**Implication:** the code is readier than the delivery process. This is where "works on the developer's machine" becomes "unsupportable in a school".

---

## 6. Release blockers

All 20 P1s are listed below, ordered by risk. Reviewer severity is P1, not P0; however, for a system that produces official records and holds the only copy of a school's data, the first eight are de facto release blockers.

| # | ID | Area | Finding | Impact | Effort |
|---|---|---|---|---|---|
| 1 | A2 | App/Auth | Password change reports success after failed DB-key slot promotion | User locked out of encrypted data on restart | M |
| 2 | A1 | App/Startup | Rekey is not atomic across disk and memory | Disk/memory key divergence; no recovery path | M |
| 3 | D-01 | Documents | Post-print status write uses the cancellable preview token | Physically printed document remains `Prepared`; audit contradicts reality | S |
| 4 | D-02 | Documents | Print spool ignores the selected `PrintQueue` | Document goes to the wrong printer; audit destination is false | S |
| 5 | OPS-01 | Operations | Normal close waits forever for exit backup | Hang → forced kill → backup skipped | S |
| 6 | OPS-02 | Operations | Backup failure/skip only logged, app closes anyway | Silent unprotected data; teacher cannot know | S |
| 7 | I-03 | Imports | Grade duplicate codes "last row wins"; name/section mismatch only warns | Marks can land on the wrong student | M |
| 8 | I-02 | Imports | PPR/FET school-year mismatch is advisory; commit writes the active year | Wrong-year data silently replaces/merges | S–M |
| 9 | 03-P1-01 | Persistence | `PendingModelChangesWarning` suppressed; no CI model/migration parity | Runtime schema failures after a model change | S |
| 10 | 03-P1-02 | Persistence | `school_year` is free-form TEXT with no FK to `school_years` | Orphan/cross-year rows via raw SQL or imports | M |
| 11 | 02-D1 | Domain | Domain allows Preparing/Active/Reopened writes; guards allow only current year | Legitimate writes rejected; tests assert the opposite | S–M |
| 12 | 02-D2 | Domain/Auth | Static capability matrix vs DB `page_role_access` | Navigation and services can disagree on access | M |
| 13 | 02-D3 | Domain | Guards bypassable: backstop skips without snapshot; "immutable" entities are mutable | Invariants can be constructed around | M |
| 14 | 02-D4 | Domain | `school_year` nullable in legacy year-scoped unique keys | NULL rows escape year framing (SQLite unique semantics) | S (with #10) |
| 15 | I-01 | Imports | Raw provenance is ADR-only; stages are in-memory and expire in 30 min | Import evidence unrecoverable; traceability claim false | L |
| 16 | D-03 | Documents | `IReportRenderer` is a stub; `reports-forms` hidden; README claims parity | Dead feature and misleading scope | M or delete |
| 17 | TQ-01 | CI/Release | CI never packs, signs, or smoke-tests the app | Unsigned, unverified release binary | M |
| 18 | TQ-02 | Testing | No automated WebView2 preview/printing seam tests | Regressions reach users | M |
| 19 | TQ-03 | Testing | Issuance integration runs on plain SQLite | Encryption × issuance interaction untested | S–M |
| 20 | OPS-03 | Operations | No diagnostic bundle or log-export path | Offline failures unsupportable | S–M |

### Scope decisions hidden inside P1s

Three P1s are not simply "fix the code":

- **D-03 (report module):** implement the renderer or delete the catalog/claims. Keeping a hidden module with a stub port is the worst option.
- **I-01 (provenance):** implement ADR-0002, or explicitly downgrade the product claim and label history as "no raw evidence".
- **D-04 (branding, P2 but legally material):** decide whether a reprint reproduces the original branding or current branding. Right now it silently uses current identity under the original issuance key ([D-04](08-documents.md)).

---

## 7. Priority plan

### Now — before the next school-facing release (1–2 weeks, focused pair)

1. **Make credential operations transactional and visible** — A1, A2.
2. **Fix print correctness** — D-01, D-02; add a queue round-trip test.
3. **Bound and surface shutdown backup** — OPS-01, OPS-02; never infinite, never silent.
4. **Block silent wrong imports** — I-02, I-03; blocking or per-row acknowledgement, regression fixtures.
5. **Add migration-drift gate** — 03-P1-01; a single `HasPendingModelChanges` test.
6. **Truth-up the two most dangerous docs** — remove/disable `reports-forms` claims, correct the DPAPI wording.

### Next — 30–60 days

7. **Anchor the school year in the schema** — 03-P1-02 + 02-D4, with a validating migration and backfill.
8. **Unify year and page authorization** — 02-D1, 02-D2; one domain method, one resolver.
9. **Harden the guards** — 02-D3; fail closed without the snapshot accessor; `init`-only immutable records.
10. **Release pipeline** — TQ-01, TQ-08, TQ-09; pack, hash, sign-check, smoke artifact.
11. **Test the real seams** — TQ-02, TQ-03; encrypted issuance, WebView2/print contracts.
12. **Diagnostics bundle** — OPS-03; admin-only, PII-sanitized.
13. **Persistence hardening** — opaque concurrency versions, `IgnoreQueryFilters` helper, `SQLITE_BUSY` policy, replace `EnsureCreated` in migration-sensitive tests (03 P2s, TQ-05).
14. **Decide and schedule** I-01 and D-03; do not leave them in limbo.

### Quarter — structural

15. **Domain enrichment, incrementally** — `SchoolYear`, `Grade`, `CycleCode` value objects; guarded constructors for the highest-risk aggregates; move averaging into Domain (D5, D8, D9).
16. **Retire maintainability debt** — correction-plan base, shared eligibility, delete dead services and the shipping test importer (OPS-09).
17. **UI contract debt** — wire or remove shortcuts, fix the loading-toast path, settle localization, extract the two heavy code-behinds, define back/deep-link semantics (F1–F5).
18. **Field readiness** — backup custody/offsite runbook, restore power-cut drill, WebView2 fixed-version decision (OPS-06, OPS-10, OPS-11).
19. **Docs as release artifact** — freeze the migration plan as history, mark ADR status against shipped code, regenerate one drift report, pin the Electron baseline (OPS-07, OPS-08, TQ-06).
20. **Quality gates** — coverage on critical namespaces, Dependabot/vulnerability scan, flake/duration reporting (TQ-04, TQ-07, TQ-14).

---

## 8. Decisions required from the owner

These block clean fixes; code changes without them will encode the wrong policy.

1. **Reprint fidelity:** original branding vs current branding for an official reprint? (D-04)
2. **Report module:** implement QuestPDF catalog rendering, or remove `reports-forms` and the claims? (D-03)
3. **Raw import provenance:** implement ADR-0002, or explicitly ship without row-level evidence? (I-01)
4. **Preparing year:** writable before 1 August, or hide future destinations? (D1)
5. **Page authorization:** is `page_role_access` authoritative, or a UI-only override? (D2)
6. **Teacher identity:** person + year affiliations, or per-year teacher rows with composite FKs? (D7)
7. **Field operations:** who holds the recovery key, where is the offsite backup, and what is the restore drill? (OPS-02, OPS-10)
8. **Release identity:** signing identity, installer strategy, and version source. (TQ-01, TQ-09)

---

## 9. Documentation truth-up list

| Claim | Reality | Source |
|---|---|---|
| "DPAPI machine-bound slot" | `DataProtectionScope.CurrentUser` | README.md:13 vs `DatabaseKeyManager.cs:977-981` |
| "Strictly immutable" published rules / issuances | Guards are external and bypassable; entities mutable | README.md:14 vs [D3](02-domain-model.md) |
| QuestPDF report parity + verified Arabic shaping | `IReportRenderer` = `UnavailablePort`; module hidden | [D-03](08-documents.md) |
| NavPerf/PdfSpike part of the tool area | Not in `Pencil2.sln`; never built by CI | [S4](01-solution-structure.md) |
| ADR-0001/0002 provenance and retention | Target/proposed only; `RawCoverage=not_captured` | [I-01](05-imports.md) |
| Migration plan "PROPOSED / Phase 0 not started" | ~159k lines shipped | [OPS-07](10-operations-crosscutting.md) |
| "No drift detected" (2026-11-08) | 2026-11-15 report lists dozens of contradictions | [OPS-07](10-operations-crosscutting.md) |
| Backup is VACUUM-checkpointed on exit | Exit backup can hang or fail silently | [OPS-01/02](10-operations-crosscutting.md) |

---

## 10. Method, coverage and limits

- Ten reviewers worked independently on disjoint areas, using the same evidence standard: source verification, `file:line` citations, P0–P3 severity, and a written report. The orchestrator then deduplicated cross-area findings and checked the aggregate against the tree (project graph, line counts, test counts, CI config).
- Findings reflect the **current uncommitted working tree** on 2026-11-16. Some prior-review items are already resolved (notably the duplicate-declaration build break).
- No reviewer ran a full build or the full test suite. Test counts come from last recorded TRX runs; they were not independently re-executed. Treat them as approximate.
- Severity is reviewer judgment. P0 = normal-path correctness/security/data-loss failure; P1 = high risk or release-blocking in context; P2 = medium; P3 = polish.
- The review did not assess visual design quality, pedagogical correctness of grading rules, Moroccan regulatory compliance, or performance under production data volumes beyond the code-level findings above.

---

## Appendix — report index

| # | Report | P1 | P2 | P3 |
|---|---|---:|---:|---:|
| 01 | [Solution structure & layering](01-solution-structure.md) | 0 | 4 | 5 |
| 02 | [Domain model & invariants](02-domain-model.md) | 4 | 6 | 2 |
| 03 | [Persistence & data access](03-persistence.md) | 2 | 4 | 3 |
| 04 | [Security & encryption](04-security.md) | 0 | 3 | 7 |
| 05 | [Import pipelines](05-imports.md) | 3 | 7 | 2 |
| 06 | [Application layer & concurrency](06-application-layer.md) | 2 | 8 | 2 |
| 07 | [WPF UI architecture](07-ui-architecture.md) | 0 | 5 | 5 |
| 08 | [Document output & reporting](08-documents.md) | 3 | 7 | 2 |
| 09 | [Testing & quality gates](09-testing-quality.md) | 3 | 7 | 5 |
| 10 | [Operations & cross-cutting](10-operations-crosscutting.md) | 3 | 7 | 2 |
| — | **Total** | **20** | **58** | **35** |
