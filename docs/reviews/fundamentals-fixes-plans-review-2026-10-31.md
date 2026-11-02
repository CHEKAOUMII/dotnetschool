# Review of the two "software-fundamentals" fixes plans — 2026-10-31

- **Under review (both untracked, both dated 2026-10-31):**
  - **Plan A:** `docs/software-fundamentals-fixes-plan.md` — 27 findings (SF1–SF27), 18 tasks,
    decisions D-SF1–D-SF14; source claimed as a five-agent review "this conversation" (not persisted).
  - **Plan B:** `docs/dotnet-migration/fundamentals-fixes-plan.md` — source
    `docs/reviews/software-fundamentals-review-2026-10-31.md` (F1–F8, L1–L4), 13 tasks,
    decisions D-SF1–D-SF8.
- **Method.** Four independent verifiers read the code and the cited documents and wrote evidence
  reports (`.scratch/fundamentals-plan-review/`). Every finding claim was checked against the
  working tree: path exists, cited lines contain the described code, and the described defect is
  actually present in the logic. The Lead then re-checked the highest-impact counter-claims and
  wrote this review. Static verification only: **no build, no tests, no database/race reproduction**.
- **Tree state at review time.** 95 porcelain entries (60 modified, 35 untracked). The cited
  review/plan documents are untracked (`??`). decisions.md contains no `D-SF` entries yet.

## 1. Verdict summary

| Plan | Claims checked | Confirmed | Confirmed (line/path defect only) | Partial | False | Unverifiable |
|---|---|---|---|---|---|---|
| Plan A findings SF1–SF27 | 27 | 22 | 2 (SF7, SF17) | 2 (SF13, SF25) | **1 (SF24)** | 0 |
| Plan A cross-document claims | 21 (incl. Source-block citation) | 17 | — | 1 (F20 mapping) | **2** (wrong Source file; F5 ownership) | 1 (provenance) |
| Plan B source-review findings F1–F8/L1–L4 | 12 | 10 | 1 (F7 line drift) | 1 (F6 D-RF2 quote) | 0 | 0 |
| Plan B implementation-level claims | 105 | 81 | 15 (line drift only) | 5 | **2** | 2 |

Both plans are **largely factually grounded**: Plan A's 27 findings are real except one, and Plan B's
source review is real except one misattributed quote and one line drift. The decisive problems are not
"made-up findings" — they are **one false claim in Plan A, a set of plan-internal execution defects,
and the fact that the two plans collide with each other and with existing reviews/decisions**.

## 2. Plan A — what holds, what does not

### 2.1 Verified strongly

- **SF1, SF2, SF3, SF4, SF5, SF6, SF8, SF9, SF10, SF11, SF12, SF14, SF15, SF16** — confirmed at the
  cited locations with the described mechanism (grade save rebuilds every row with no dirty flag;
  no `MarkDirty` anywhere in the grade sheet; identity year saved raw then `StudentValidationException`
  swallowed; age = UTC year − birth year; legacy hours folded into `isAbsent`; C# read-modify-write
  monthly totals; UTF-8 replacement fallback makes `Encoding.Default` fallback dead; importer
  overwrites `RegistrationType`; static `Holidays` set has no writer; process-local semaphore; hard
  grade delete; no `Language` override; silent report seeding under `[ReadOnlyOperation]`;
  `Environment.UserName` worklist writes with no capability check).
- Task/support claims checked: M14 validation, `Navigation.cs:273` dirty guard, `IDirtyAware`,
  `DailyAbsenceStudentRow` dirty pattern, `GetLocalNow`, `RequireSchoolYear`,
  `CodePagesEncodingProvider`, `[ReadOnlyOperation]`, unregistered worklist page — all true.
- Line-number discipline in the plan is good: every cited `.cs`/`.xaml` range lands on the described
  code within ±5 lines.

### 2.2 Defects to fix before this plan is implementable

| # | Item | Finding |
|---|---|---|
| A1 | **SF24 is false** | `StudentAverages.cs:97` rounds the final average through `GradeValues.Round2` (`Math.Floor(x*100+0.5)/100`). IEEE arithmetic gives `10.10 + 10.15 = 20.25` exactly → `/2 = 10.125` → **10.13**, and the golden fixture `dotnet/fixtures/golden/student-averages.json:410-415` already pins `round2(10.125) → 10.13`. Task 16's planned `(10.10+10.15)/2 → 10.13` test **passes before any change**, violating the plan's own test-first rule. Remove the finding or replace it with the real display-rounding evidence (`ToString("F2")` of an unrounded midpoint). |
| A2 | **Wrong review file cited 5×** | Source block (`:12-13`) calls `docs/reviews/code-review-2026-10-31.md` "the school-architecture diff review". That file is the full-codebase review with **S-/P- IDs only** and contains zero `F1`/`F5`/`F20`/`R3`/`C2`. All cited IDs live in **`docs/code-review-school-architecture-diff-2026-10-31.md`** (`F1 :23`, `F5 :27`, `F20 :41`, `C2 :125`, `R3 :138`). Same wrong filename at `:68`, `:104`, `:146`, `:419`. Findings are real; the citation is wrong. |
| A3 | **F5 ownership is false** | "F5 (closed-year grade sheet left editable) is finished by Task 1/2 work" — wrong. The fix is already present uncommitted in `GradesSheetsView.xaml:83` (`IsReadOnly="{Binding IsReadOnly}"`), and the diff review records it as **R5** (`:140`). Tasks 1–2 never touch grid `IsReadOnly`/`CanSave`. |
| A4 | **SF13 is partially wrong and the fix misses the real race** | "No cancellation" is false: `RefreshCommand` is an `AsyncRelayCommand` over a cancelable delegate (CommunityToolkit.Mvvm 8.4.0, verified in the installed DLL IL), and it cancels the previous execution; `LoadRosterAsync` already takes a `CancellationToken` (`:548`). The claimed symptom ("previous section's roster under the new header") is contradicted by the live-`SelectedSection` filter at `:602-605`. The real residual race is that section/date are re-read across awaits, so a load resuming after its last await can apply the old section's absence/session state. Task 3's proposed linked-CTS + `IsBusy` change does **not** close that window; a load-generation guard and a post-await token check are needed. |
| A5 | **SF25 is overstated** | `Review`/`_stageToken` surviving success is real (retry → `ALREADY_COMMITTED`), but "Commit button stays enabled after success" only holds when `RequiresChangeConfirmation` is false; `:1227` disables it otherwise. Narrow the wording. |
| A6 | **SF7 wrong directory** | `dotnet/src/Pencil2.Infrastructure/Data/Lookups/LookupChildEntityConfigurations.cs` does not exist; the real path is `dotnet/src/Pencil2.Infrastructure/Data/LookupChildEntityConfigurations.cs` (lines 77-86 are exact). Defect itself confirmed. |
| A7 | **SF17 second line cite wrong** | `EfStudentRepository.cs:1000-1004` is `EscapeLike`/`StampNormalizedName`; the silent `status` drop is at `:972-978` (`UpdateFieldsAsync` still returns 1 at `:459`). Defect itself confirmed. |
| A8 | **F20 mapping conflated** | Source block calls F20 "the delete half of SF12". Diff-review F20 is the missing actor-cycle check in `EfGradeStore.DeleteAsync`, not the audit/soft-delete gap. Task 8's prose states it correctly; only the summary conflates. |
| A9 | **Fixes not implementable in the named layer** | Task 14 says "log the exception" in `Pencil2.Application/Staff/DailyReportService.cs`; Task 16 (SF19) says `Log.Warning(ex, …)` in `Pencil2.Infrastructure/Importer/ElectronDbImporter.cs`. Neither project references Serilog or any logging abstraction (`Pencil2.Application.csproj` references only Domain; `Pencil2.Infrastructure.csproj` has no logging package; `Log.*` usages exist only in `Pencil2.App`, 20 occurrences). Implementing this needs a logging port/callback (Plan B's `Action<Exception, long>` design is the precedent) — the tasks do not say so. |
| A10 | **Internal inconsistencies** | Task 2's Done-when "both pages implement `IDirtyAware`" is already true via `PageViewModel`; the real gap is `MarkDirty` propagation. Task 3 says "LoadRosterAsync takes a CancellationToken" — it already does. Task 4's "add validation before `SetActiveAsync`" is redundant; the provider already validates (`Session.cs:223`). Task 13's "existing M14 validation already blocks it" overstates: a culture-parse failure leaves the old **valid** value, so M14 passes; the new per-field invalid state is required to block. Task 1 mentions "assessment changes" on a row model that has only `Grade`. |
| A11 | **Provenance is not reproducible** | The five-agent review is not persisted anywhere (repo-wide grep: SF IDs occur only in Plan A itself). The one persisted fundamentals review is Plan B's source. The claim that "every finding was verified" is falsified by SF24 and weakened by the SF7/SF17 location errors. Persist the review (or attach it to the plan) before approval. |
| A12 | **Migration lane ignored** | Tasks 7, 8 and 12 add migrations, but the plan never mentions review **P-01** (uncommitted `20261030224635_0014_StudentProfile` already collides with the school-architecture reserved `0014`), never adopts the school-architecture "migrations strictly in order, never parallel" rule, and its "upgrade from the latest migration like `0013` did" premise is stale (latest is the uncommitted 0014). |
| A13 | **Existing-review duplicates not cross-referenced** | SF10 duplicates full-codebase review §3.2 item 3 (`AbsenceRanges.Holidays`); SF20 duplicates full-codebase §3.2 item 17 (`GradesViewModels.cs:207-210`); SF18 = diff-review F1; SF12 partially = diff-review F20; SF3 cites diff-review R3/C2. Only the last group is acknowledged, and with the wrong file. The Source claim "overlaps are cross-referenced per task" does not hold for the S-/P- duplicates. |
| A14 | **Decision namespace already taken** | Plan B already defines D-SF1–D-SF8 with different meanings (see §4). Plan A's D-SF1–D-SF14 cannot be appended to `decisions.md` as written. Plan B's prefix is traceable to its persisted review (`software-fundamentals-review-2026-10-31.md:9`); Plan A's is not. |
| A15 | **No release-note requirement** | Ground rule 5 records decisions in `decisions.md` and updates `status.md`, but (unlike Plan B and the school-architecture ground rules) does not require release notes for user-visible changes; Plan A changes ages, names, culture parsing, absence clearing. |

Minor wording nits (not defects): SF4 says "born after today's date" — should be "birthday still
ahead this year"; SF15's catch has a comment and is capability-gated, but is still silent.

## 3. Plan B — what holds, what does not

### 3.1 Verified strongly

- **The source review is real and essentially accurate:** 10/12 confirmed exactly; F7 line drift only;
  F6's "already decided by D-RF2" is right in intent but quotes wording that is not in the recorded
  D-RF2 entry (see B6). No fabricated findings.
- **The high-risk mechanisms are correct:** `Rotate` sorts by filename timestamp and `Skip(KeepCount)`
  really can delete the just-written set after a clock rollback while `CreateBackupAsync` returns
  success; the `:70` cleanup is genuinely dead; `partial-written` fault hook exists; no concurrency
  token exists anywhere; all three `.IsConcurrencyToken` targets, the concurrency/editor line refs,
  the five backup callers, `ImportReport` shape, 0013/0014/0015 reservations and the uncommitted
  0014 collision are as stated.
- **Plan structure is stronger than Plan A's:** explicit dependencies, migration-lane ordering and
  owner-input table, out-of-scope list, coverage of F1–F8/L1–L4, deterministic-time and release-note
  ground rules.

### 3.2 Defects to fix

| # | Item | Finding |
|---|---|---|
| B1 | **"91 uncommitted changes (review P-02)" is false** | Review P-02 says **"~50 uncommitted changes"** (`docs/reviews/code-review-2026-10-31.md:148`); the measured tree is **95** (60 modified + 35 untracked). 91 matches neither. Reword to the live count and drop the citation. |
| B2 | **`BackupSetInfo` is presented as existing** | No such type exists in `src`/`tests`. Task 3 must introduce it; the plan only says the select function is "new". |
| B3 | **New config keys are read but not wired** | Task 3 extends `BackupOptions` and says `Pencil2Options.FromConfiguration` reads `Backup:KeepDays`/`Backup:KeepPreMigration`, but `Pencil2Options` has only `BackupKeepCount` (`AppHostFactory.cs:21-29`), and `BackupOptions` is constructed at `:133` with `KeepCount` only. A literal implementer reads-and-drops the new keys. |
| B4 | **"fix both misleading comments"** | Only the absence comment (`ElectronDbImporter.cs:242`) is misleading; the grade comment (`:218`, "next startup retries and logs the counts") is accurate (`StartupCoordinator.cs:215-234` does retry/log grades). |
| B5 | **D-SF4 staged-slot wording** | D-RF18 says the pending slot is adopted at the next **new-password** unlock; the plan says "next unlock" and "no user action is needed" — overstates. |
| B6 | **D-RF2 quote / Task 13 pointer** | The quoted "may narrow or widen visibility only…" wording is in `docs/dotnet-migration/review-fixes-plan.md:41`, not in the recorded D-RF2 (`decisions.md:316-320`). Task 13's pointer is justified, but the plan should say it is pointing at the earlier plan's decision text. |
| B7 | **`ImportReject` has no `Code` member** | Task 10 says a row "becomes an `ImportReject` with code `CYCLE_UNRESOLVED`"; the record is `(Table, Reason, LegacyKey, Detail)` (`IElectronDbImporter.cs:23`). Extend the record or fold the code into `Reason`. |
| B8 | **F3 is only half covered** | The review flags both the retention floor **and** that the purge "runs on every launch … with no backup" (`software-fundamentals-review:65`). Task 5 adds the 365-day floor only; no task adds a pre-purge backup (`App.xaml.cs:148-167` still has none). Add a task or explicitly defer the backup half. |
| B9 | **Task 11 Done-when contradicts its own deferral** | Task 11 says implement everything except `BuildDistribution`, yet its Done-when requires "every threshold literal outside `GradeBands` is gone"; `TeacherPerformanceService.cs:518-537` retains the literals until the owner answers. Exclude that file while deferred. |
| B10 | **D-SF6 vs Task 10 contract timing** | D-SF6 says `NOT NULL` only after "zero NULL rows on the school's database"; Task 10 says "zero NULL rows **for one release**". Pick one. |
| B11 | **D-SA9 assumption** | The plan says the year-end rule "stays valid", but D-SA9 is not recorded in `decisions.md` yet — it is only in `school-architecture-plan.md:445` for a future Task 20. Note it as a dependency, not a recorded decision. |
| B12 | **Retention upper bound not in the decision** | Task 5 enforces 365–3650 days; D-SF3 records only the 365 floor. Put the upper bound in the decision (or explain it). |
| B13 | **F4 path caveat affects Task 4 scope** | The ordinary window-close path waits with `Timeout.InfiniteTimeSpan` (`ShellWindow.xaml.cs:66` → `ShutdownCoordinator.cs:48-49`); the 30-second bound applies to the session-ending/`OnExit`/never-shown-window paths. Task 4's cancellation only fires there — state the scope so the fix is not credited with covering the normal close. |
| B14 | **Line drift only (no factual loss)** | `AuditRetentionService.cs:84-93` → `:88-99`; `BackupOnExit :300-322` → `:303-323`; `CompletePasswordChangeAsync :189-262` → `:189-257`; `BuildDistribution :508-535` → `:513-541`; `ImportCoreAsync :171-189` vs method `:74-197`. |

Unverifiable without build/tests: System.Text.Json deserializing old manifests into the extended
positional record, and "adding the token alone causes no false conflicts" (universal claim across
repositories/importers).

## 4. The two plans cannot both land as written

### 4.1 Decision-ID collision (blocker)

Both plans append `- D-SFn:` lines to the same `docs/dotnet-migration/decisions.md`. Eight IDs mean
different things:

| ID | Plan A meaning | Plan B meaning |
|---|---|---|
| D-SF1 | grade save writes dirty rows only | backup order + tiered retention |
| D-SF2 | dirty guards / rebuild confirmation | bounded exit backup + stale-file cleanup |
| D-SF3 | one school-year validator | audit retention floor |
| D-SF4 | one clock and one age rule | post-commit failures are reported |
| D-SF5 | legacy imported hours are clearable | concurrent-edit tokens/conflict flow |
| D-SF6 | atomic monthly absence totals | absence cycle backfill |
| D-SF7 | DB uniqueness for legacy grade cells | one grade-band rule |
| D-SF8 | CSV encoding detection | password change on first login |

Plan B has the stronger claim to the prefix (its persisted review prescribes `D-SF` at
`software-fundamentals-review-2026-10-31.md:9`). Plan A must be re-prefixed (e.g. `D-SG`) or merged.

### 4.2 Duplicate/overlapping work

| Item | Plan A | Plan B | Resolution needed |
|---|---|---|---|
| `StaffRecordsService.DeleteAbsence` sync-over-async | SF18, Task 18 (deferred) | L1, follow-up (deferred) | one owner, one decision |
| `ElectronDbImporter` swallowed post-commit backfills | SF19, Task 16: `Log.Warning` in Infrastructure | F2, Task 6: `PostCommitWarnings` + startup backfill + report code | adopt Plan B's design; Plan A's logging change is not implementable in Infrastructure as written |
| Rounding helpers | SF24 (false) + follow-up "one test tying the three `Round2` copies" | F8/Task 11 `RoundingHelpersAgreeOnGradeRange` | single test, single owner |
| Existing-review findings | SF10, SF20 (and partly SF12/SF18) re-IDed as new | not covered (source review excludes them) | cite the existing findings instead of re-IDing |
| Shared files | `UserAdmin.cs` (last-admin), `AppComposition.cs` (holiday provider), `ElectronDbImporter.cs`, `decisions.md`, `status.md` | `UserAdmin.cs` (promotion logging), `AppComposition.cs` (wiring), `ElectronDbImporter.cs`, `decisions.md`, `status.md` | serialize edits; one owner per file |

### 4.3 Migration lane

Plan A adds **three** migrations (Tasks 7, 8, 12); Plan B adds **two** (Tasks 8, 10). Neither can run
in parallel on the shared EF model snapshot, the `0014_StudentProfile` collision (review P-01) is
still unresolved, and the "latest migration" baseline differs between the plans. A single ordered
migration queue is required before either plan's schema tasks start.

### 4.4 Provenance and discoverability

- Plan B is referenced by its source review; Plan A is referenced by nothing and its source review
  does not exist in the repo.
- Plan B was written after Plan A (mtimes 23:11 vs 23:07) but neither plan mentions the other; the two
  near-identical filenames (`docs/software-fundamentals-fixes-plan.md` vs
  `docs/dotnet-migration/fundamentals-fixes-plan.md`) guarantee confusion for the next reader.
- Plan A's plan-quality claim "every finding was verified" is falsified by SF24/SF7/SF17; Plan B's
  provenance is auditable.

### 4.5 Coverage relative to each other

The plans are **complementary in scope, not alternatives**: Plan B's source review deliberately
excludes S-01/P-06/P-13 and covers backup/audit/importer/concurrency/absence-cycle/grade-band/password;
Plan A covers grades/absences/settings/dashboard/import/observability. Neither alone covers
"software fundamentals", and Plan A does not mention the higher-priority security findings S-01 and
P-06/P-13 that Plan B defers to `code-review-2026-10-31.md`.

## 5. Recommendations

1. **Do not approve either plan as-is, and do not implement them in parallel.** One owner reconciles
   them into one decision namespace and one migration queue before any task starts.
2. **Keep Plan B as the canonical, auditable plan** for its persisted review; fix B1–B13 (all local
   edits: wording, one missing type, config wiring, F3 half-coverage, Task 11 Done-when, contract
   timing, D-SA9 wording) and refresh the drifted line refs listed in B14.
3. **Treat Plan A as a candidate inventory.** Before it is adopted:
   - delete/replace **SF24**; correct SF13, SF25, SF7, SF17 and the Source-block citations (A2, A8);
   - persist its five-agent review in `docs/reviews/` (or fold its findings into the existing review);
   - re-prefix its decisions and book its three migrations in the shared lane;
   - replace the two logging changes with a port/`Action<Exception>` callback (or drop SF19 in favour
     of Plan B Task 6) and add the missing release-note requirement;
   - cross-reference the findings already covered by `code-review-2026-10-31.md` (SF10, SF20) instead
     of re-IDing them.
4. **Resolve the duplicates before assigning work:** importer backfills → Plan B Task 6; `StaffRecordsService`
   → one deferred item; rounding test → Plan B Task 11; `UserAdmin.cs` and `AppComposition.cs` → one owner.
5. **Resolve review P-01 (0014 collision) first**, then queue migrations: Plan B Tasks 8 and 10, and
   Plan A Tasks 7, 8 and 12, strictly serialized, each with an upgrade test from the then-latest
   migration.
6. **Sequence the combined work:** Plan B Tasks 2–4 (backups) must precede school-architecture Tasks
   18–20; Plan A Phase 1 (silent data loss) is independent and can start once the tree is clean; the
   Plan A schema tasks and both Plans' migration tasks wait for P-01.
7. **Record the residual gaps** rather than claiming coverage: Plan B F3's "no pre-purge backup" half,
   Plan A's unpersisted review, and the two unverifiable claims (STJ positional-record defaulting,
   "no false conflicts" universal).

## 6. Verification limits

- Static read/grep only; no `dotnet build`/`dotnet test`, no SQLCipher run, no reproduced races. The
  plans' "build is green" precondition was not re-run.
- Plan A's five-agent review and the agents' conversations are not in the repo, so the review's
  content could only be verified through the plan's own claims.
- Line numbers are the working tree as read on 2026-10-31 and will drift as the 95 uncommitted
  entries are committed.
- Full evidence reports (per-claim tables, path:line quotes):
  - `.scratch/fundamentals-plan-review/plan-a-core.md`
  - `.scratch/fundamentals-plan-review/plan-a-low-refs.md`
  - `.scratch/fundamentals-plan-review/plan-b-findings.md`
  - `.scratch/fundamentals-plan-review/plan-b-integrity.md`
