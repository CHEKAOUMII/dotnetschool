# Ticket24 — Exact historical factual maintenance scope (profile tabs, teacher relationships)

**Date:** 2026-11-05
**Investigator:** Crouton Alpha research sub-agent (`opencode/crouton-alpha-free`)
**Lane:** Ticket24 (`.scratch/academic-policy/issues/24-other-historical-maintenance.md`)
**Status:** Bounded source investigation + concrete local specification delivery. No production, test, schema, guard, composition, or build-output files were modified. No `dotnet` build/test/format, commit, push, PR, dependency, live-database, or destructive-git action was taken.
**Related tickets:** 01, 05, 19, 21, 22, 23; owned here: 26, 27
**Validation posture:** Inventory 19 is a map, not proof. Latest verified baseline at dispatch: normal solution 0 warnings/errors; scoped FET repair Infrastructure 32 / Application 126 / App 11 passes; profile App 95 / issuance Infrastructure 7 passes. No test was run for this report; every command in §10 is **PROPOSED NOT RUN**.

---

## 0. Exact resolution (read this first)

### 0.1 Authority that governs all three adapters

- **Current school year** is date-derived via `SchoolYearCalendar.FromTimeProvider(clock)` — 1 Aug–31 Jul inclusive. On 2026-11-05 it is **2026/2027**. It is never hardcoded and never equated with the session school year (`GLOSSARY.md` lines 7–13; `spec.md` §1).
- **Session school year** (`AppSession.ActiveSchoolYear`, `Session.cs` lines 74–83, 160–201) is an independent user selection. Switching it calls `NotifyContextChanged()` (`Session.cs` lines 149–153), which increments `CorrectionStamp.ContextGeneration` (`Session.cs` lines 46–47). `CorrectionExecution.Prepare/Confirm` and `ConfirmedCorrection.RequireValid()` therefore refuse reuse after a destination switch, logout, or same-ID relogin (`CorrectionExecution.cs` lines 43–51, 114–125).
- **Data school year** is the year a record actually belongs to. Historical correction targets a *previous* data school year only (`year < currentYear`); `CorrectionExecution`, `AcademicWriteGuard.EvaluateYear`, and `ClosedYearBackstop.RequireCurrentYear` all reject future years unconditionally (`CorrectionExecution.cs` lines 37–41; `AcademicWriteGuard.cs` lines 255–367; `ClosedYearBackstop.cs` lines 250–267). Future-year preparation is never a correction bypass.
- **Historical write = normal capability + `YearReopen` + one-shot `CorrectionExecution` + nonblank reason + frozen exact operation + trusted fresh EF read + exact atomic effects + compact audit + final pre-commit revalidation.** Viewers (`YearReopen` absent) may browse/print history and cannot enable correction. Calendar reopening (`SchoolCalendarService.ReopenYearAsync`, allowlisted `SchoolYearRow`) is metadata, not academic permission (`ClosedYearBackstop.cs` lines 30–33, 55–59).
- Shared person data is annual. `Student` natural key is (Code, SchoolYear, CycleCode); `Teacher` rows and `StudentProfileData` rows are annual; `TeacherCycleAffiliation`/`FetSectionMapping` are annual+cycle. No correction propagates to other yearly rows. Shared-identity warnings must state the affected annual scope honestly; source alias mapping is never a person rename.

### 0.2 What ticket26 authorizes (profile tab)

**One** existing `StudentProfileData` row — **one `StudentCode`, one `TabKey`, one prior data school year** — may be corrected through a separate, reachable single-tab correction action that is distinct from ordinary `SaveTabCommand` / `SaveAllTabsCommand`. The operation is:

- Operation name: **`profile.tab.update`**
- Capability: **`ProfileWrite`** (+ `YearReopen`)
- Target: `CorrectionTarget(EntityType="StudentProfileData", EntityId="{StudentCode}:{TabKey}")` where `Operation.SchoolYear` = data school year and `Operation.CycleCode` = actor cycle = enrollment cycle.
- Effects: **exactly one `StudentProfileData`** (Modified, or Added when the tab row does not yet exist) changing only `DataJson` / `UpdatedBy` / `UpdatedAt` (+ `CreatedAt` on insert via the interceptor) **plus exactly one compact `AuditLogEntry`**. No `StudentRiskSnapshot` write. No other-tab write. No issuance write.
- Audit carries operation metadata + SHA-256 hex fingerprints of old/new sanitized JSON only — never health/social/economic/guidance/family raw graphs, note fields, or per-key values.

### 0.3 What ticket27 authorizes (teacher relationships)

**Two** distinct, single-row operations sharing one ticket but separate plans/stores:

(a) **Manual affiliation** — Operation name **`teacher_affiliation.manual`**, Capability **`TeachersWrite`** (+ `YearReopen`), Target `EntityType="TeacherCycleAffiliation"`, `EntityId="{TeacherId}:{CycleCode}"`.

- One row at (TeacherId, prior SchoolYear, CycleCode: {missing | Manual | Ministry}).
- Effects: **exactly one `TeacherCycleAffiliation`** (Added for missing→Manual, Modified for Manual→Manual note/`IsActive`/`Reason`, or Deleted for Manual→absent) **plus exactly one compact `AuditLogEntry`**. Ministry-sourced existing rows are **refused** in both directions (no overwrite, no delete). Ministry-import semantics (`ApplyMinistryImportAsync`) are untouched.

(b) **Teaching-assignment decision** — Operation name **`teacher_assignment.review`**, Capability **`TeachersWrite`** (+ `YearReopen`, manager role), Target `EntityType="TeacherTeachingAssignment"`, `EntityId="{AssignmentId}"`.

- One row at `Id = AssignmentId` with a prior `SchoolYear`. Decision fields only: `CycleCode` (optional move target), `Confidence`, `DecisionSource` (role-derived, not user-chosen), `DecidedByUserId`, `DecidedAt` (ISO), `IsActive` (derived). No `TeacherId` / `LevelCode` / `Section` / `Subject*` / `Source` change. No insert/delete. `ResolveGradesAsync` bulk resolution is explicitly **not** part of (b).

(b) additionally requires explicit **source-cycle + target-cycle** binding: the operation cycle is the actor’s session cycle, while source and target cycles are validated via `CycleAccess.RequireActorCycle` (managers have full-cycle access, `CycleAccess.cs` lines 29–45). A cross-cycle move is permitted **only** where the current `ReviewAsync` move path already supports it, with a warning naming source, target, and session cycle. No broader cycle bypass is invented.

### 0.4 What is **not** authorized here (and is not relabelled future work)

- No generic correction engine, no silent reopening of all history, no bulk roster/grade/monthly-absence/timetable replacement.
- No `StudentRiskSnapshot` write inside the single-tab correction (see §1.5 for proof the ordinary single-tab path never writes it).
- No ministry-fact deletion/overwrite, no generic teacher deletion, no `Teacher` identity/affiliation conflation.
- No `ResolveGradesAsync` bulk smuggled into (b). Single `GradeRecord` teacher-identity (`TeacherId`/`TeacherName`/`TeacherResolution`) correction remains **uncovered** by the delivered grade-cell adapter and is reported as concrete separate required work (§3.4), not implemented here.
- No stage-transition rollover. `IStageTransitionRepository` is registered as `UnavailablePort` (`AppComposition.cs` line 248); `OrientationService` and `StageTransitionService` (`OrientationService.cs` lines 254–275, 386–402) fail closed in production. Inheriting that limit is not authorization to invent a rollover subsystem.
- No full 01/05 acceptance is claimed. Existing delivered corrections (student, teacher, rules, grades, absence metrics per active lanes 22/23, FET mappings) remain intact.

---

## 1. StudentProfileData tabs — verified call chain and smallest reachable correction

### 1.1 Production call chain (exact)

```
StudentProfileView (.App/StudentProfile/Views/StudentProfileView.xaml)
  --User writes / history--> StudentProfileViewModel.SaveTabAsync / SaveAllTabsAsync
    (.App/StudentProfile/StudentProfileViewModel.cs)
      --CanWriteProfile gate (IAcademicWriteGuard.Evaluate ForYear ProfileWrite)--> ProfileTabService
        (.Application/Profile/ProfileService.cs: ProfileTabService)
          --sanitize--> ProfileTabSanitizer.Sanitize (allowlist + scalar/array rules)
          --cycle--> IAcademicWriteGuard.Require -> IProfileRepository (= EfProfileRepository)
            (.Infrastructure/Repositories/EfProfileRepository.cs)
              --> Pencil2DbContext.StudentProfileData (AuditableEntity; UpdatedAt concurrency token)
              (ClosedYearBackstop.ThrowIfBlocked inside SaveChanges; AuditSaveChangesInterceptor owns timestamps)
```

Registration (production composition, no new registration needed for the ordinary path):

- `AppComposition.cs` line 170: `services.AddTransient<ProfileTabService>()`.
- `AppComposition.cs` line 119: `services.AddTransient<StudentProfileViewModel>()`.
- `ServiceCollectionExtensions.cs` line 91: `services.AddTransient<IProfileRepository, EfProfileRepository>()`.
- `AppComposition.cs` line 92: `services.AddTransient<IAcademicWriteGuard, AcademicWriteGuard>()`.
- `AppSession` is registered as `IActorProvider` + `ICorrectionSession` singletons (`AppComposition.cs` lines 71–72) and supplies `CorrectionStamp`.

No correction store is registered today. Ticket26 adds one (see §8).

### 1.2 `ProfileTabService.SaveTabAsync` — the only seam that matters

`ProfileService.cs` lines 199–223:

1. Validates `StudentCode` / `SchoolYear` / `TabKey` nonblank.
2. Calls `_guard.Require(AcademicWriteIntent.ForYear(Capability.ProfileWrite, request.SchoolYear))` (`ProfileService.cs` line 204). `AcademicWriteGuard.Require` enforces `ProfileWrite` + actor cycle and returns the actor cycle (`AcademicWriteGuard.cs` lines 217–233). For a prior year the guard returns `NON_CURRENT_SCHOOL_YEAR` (or `YEAR_CLOSED`) and throws `BusinessRuleException` unless a matching confirmed correction exists — but **no profile operation is registered**, so every historical ordinary save is refused.
3. Calls `ProfileTabSanitizer.Sanitize(tabKey, rawDataJson)` (lines 206–210). Sanitizer contract (`ProfileService.cs` lines 58–160): known-tab check via `ProfileTabs.IsKnownTab`, `MaxJsonLength = 16000` (`ProfileTabs.cs` line 8), JSON parse, top-level object required, strip unknown keys, each kept value is scalar/`null`/array-of-scalars (no nested objects), re-serialize and size-check. Allowed keys per tab are frozen in `ProfileTabs.Allowlist` (5 tabs: `economic`, `social`, `health`, `followup`, `guidance`; per-tab key lists in `ProfileTabs.cs` lines 12–43).
4. Calls `_repo.SaveTabAsync(studentCode, schoolYear, cycleCode-from-guard, tabKey, sanitized, updatedBy, expectedUpdatedAt)` (lines 212–213) and maps `SaveTabStatus` to Arabic `SaveTabResult` (lines 215–222): `Saved` / `Conflict` ("تم تعديل هذه البيانات في جلسة أخرى", code `CONCURRENT_CHANGE`) / `UnknownStudent` / `ForeignCycle`.

`GetAllTabsAsync` (lines 180–197) requires `PageView("student-profile-prototype")` + actor cycle and refuses cross-cycle reads. Read/browse/print never mutates.

### 1.3 `EfProfileRepository.SaveTabAsync` — exact persisted effects

`EfProfileRepository.cs` lines 27–92:

1. Leases the ambient `Pencil2DbContext` (line 31).
2. Finds the enrollment: `Student` by (Code, SchoolYear, CycleCode) (line 33). Missing → `UnknownStudent`, or `ForeignCycle` if the code exists in another cycle that year (lines 34–44).
3. Refuses if a `StudentProfileData` row for the same (Code, Year, TabKey) exists in a *different* `CycleCode` (lines 45–51).
4. Loads the row by (Code, Year, TabKey, CycleCode) (lines 52–54). Concurrency rules (lines 56–69): row exists + expected null → `Conflict`; row null + expected non-null → `Conflict`; row exists + expected non-null → sets `Entry(row).Property(r => r.UpdatedAt).OriginalValue = expected` (optimistic-concurrency token backed by `IsConcurrencyToken` in `StudentProfileDataConfiguration.cs` line 25); row null + expected null → creates `new StudentProfileData { StudentId = student.Id, StudentCode, SchoolYear, CycleCode, TabKey }` (line 72).
5. Writes **exactly** `DataJson = sanitizedDataJson` and `UpdatedBy = updatedBy` (lines 76–77). `UpdatedAt`/`CreatedAt` are stamped by `AuditSaveChangesInterceptor` (`AuditSaveChangesInterceptor.cs` lines 317–346) at millisecond precision. `Id` is generated on insert. No other property is touched.
6. `SaveChangesAsync` (lines 79–91) maps `DbUpdateConcurrencyException` / duplicate / concurrent-change to `Conflict`.

Domain + schema constraints (`StudentProfileData.cs` lines 5–15; `StudentProfileDataConfiguration.cs` lines 9–30):

- Entity: `StudentProfileData : AuditableEntity` (Id, CreatedAt, UpdatedAt, DeletedAt). **Not** `IAudited`. The sensitive-content comment is normative: *“Profile contents can contain sensitive notes and must not enter audit payloads.”* (`StudentProfileData.cs` line 5).
- Columns: `student_id`, `student_code`, `tab_key` (check constraint ∈ 5 keys), `data_json` (required, **`IsAuditRedacted()`**), `school_year`, `cycle_code`, `updated_by`, `created_at`, `updated_at` (concurrency token), `deleted_at`.
- Unique index: `(StudentCode, TabKey, SchoolYear)` where `deleted_at IS NULL` (line 27) — **cycle is not in the unique index**, but the repository enforces cycle scoping in code (step 3 above). `StudentId` FK is `Restrict`.
- Because the entity is **not** `IAudited`, `AuditSaveChangesInterceptor.Capture` (lines 247–253) currently creates **no** automatic audit row for profile-tab writes. A historical correction therefore cannot rely on the interceptor for evidence; it must supply its own compact audit (grade/absence pattern). The `DataJson` redaction (`AuditRedaction.Mask`, lines 419–445) is defence-in-depth for any future `IAudited` change and must be preserved — the correction plan must never put raw `DataJson` into `BeforeJson`/`AfterJson` even though the interceptor would mask it.

`IProfileRepository.SaveRiskSnapshotAsync` is a **separate** seam (`ProfileService.cs` lines 54–55, 225–240; `EfProfileRepository.cs` lines 94–122): upsert keyed by (`StudentCode`, `SchoolYear`, `StudentId`) — the row has **no `CycleCode`** (`StudentProfileData.cs` lines 17–25) and `UpdatedAt` is **not** a concurrency token (`StudentProfileDataConfiguration.cs` line 46). It reuses the enrollment lookup only to find `StudentId`; cycle is not persisted on the snapshot. See §1.5 for why ticket26 never writes it.

### 1.4 `StudentProfileViewModel` — precise tracing of SaveTab / SaveAllTabs / risk timer

File: `.App/StudentProfile/StudentProfileViewModel.cs` (824 lines). Relevant exact behaviour:

- **Write gate (ordinary):** `CanWriteProfile` (lines 322–325) is `_writeGuard.Evaluate(ForYear(ProfileWrite, SchoolYear)).IsAllowed`. `SchoolYear` is the session year set on activation (`ActivateAsync`, lines 260–285, via `ISchoolYearProvider.GetActiveAsync`). For a prior data year, `CanWriteProfile == false` and `ReadOnlyReason` surfaces the guard reason (line 51 of `StudentProfileView.xaml`). Both save commands are gated on it. Viewers cannot write because `AccessPolicy` refuses `ProfileWrite` before year evaluation.
- **Per-tab dirty/conflict state:** 5 child `ProfileTabViewModel`s (`Economic`/`Social`/`Health`/`Followup`/`Guidance`, lines 315–319) raise `Changed` → `_dirtyTabs.Add(tabKey)`, `HasUnsavedChanges = true`, `ScheduleRiskRecompute()` (lines 91–104). `_tabUpdatedAts[tabKey]` is populated from `GetAllTabsAsync` on `LoadAsync` (lines 446–465, 483–491) and updated only on successful save or reload/overwrite. `_invalidTabs` collects tabs whose stored JSON fails `ProfileTabSanitizer.Sanitize` on load (`ProfileTabViewModel.Load` throws `InvalidDataException`, `ProfileTabViewModel.cs` lines 53–59); any invalid tab blocks **all** saves (`SaveTabAsync` lines 553–557, `SaveAllTabsAsync` lines 611–615) with *“تعذر قراءة بعض بيانات الملف؛ الحفظ متوقف لحماية البيانات الأصلية.”*
- **`SaveTabAsync(tabKey)`** (lines 551–602): refuses on `_invalidTabs`, `!CanWriteProfile`, blank tab key. Sends **one** `SaveTabRequest(StudentCode, SchoolYear, tabKey, tab.ToJson(), ActorUserId, ExpectedUpdatedAt=_tabUpdatedAts[tabKey])`. On `CONCURRENT_CHANGE` sets `ConflictedTabKey`/`ConflictMessage` and keeps dirty state. On success updates `_tabUpdatedAts`, clears the conflict if it was that tab, clears that tab’s dirty flag only if the editor JSON still equals the saved JSON (lines 584–588). It does **not** write a risk snapshot.
- **`SaveAllTabsAsync()`** (lines 609–710): additionally requires `!HasValidationErrors` and loaded-context match (`_loadedStudentCode == StudentCode && _loadedSchoolYear == SchoolYear && _loadedCycle == actor.CycleCode`, lines 626–630). Stops the risk timer, calls `RecomputeRisk()` (line 632), snapshots all 5 `ToJson()` contents (line 640), then saves each tab **sequentially** (lines 641–667) with per-tab conflict capture. Only if `failed == 0` it calls `SaveRiskSnapshotAsync(Risk.Final.Score, Risk.Final.Label, ActorUserId)` (lines 681–687), swallowing non-cancel failures into `RiskTab.SnapshotError`. Finally it rechecks editor drift: any `ToJson() != savedContent` → `HasUnsavedChanges = true` + *“تغيرت البيانات أثناء الحفظ…”* (lines 688–693) and never clears dirty on drift.
- **Risk timer:** `DispatcherTimer` at 150 ms (lines 84–85) → `RecomputeRisk()` (lines 526–549). `RecomputeRisk` reads Social/Economic/Health VM state + `GuidanceResult`, builds `RiskInputs`, calls `ComputeRisk()` (human-readable in-memory `Risk` only) and `ComputeBmScores()` / `RiskTab.Update(...)`. **The timer never persists anything.** Risk becomes durable only via the `SaveAllTabsAsync` snapshot call above.
- **Load context:** `LoadAsync` (lines 412–492) clears loaded fields/timer, loads the guidance profile via `IStudentProfileQuery.BuildAsync`, revalidates student/year/cycle after the await (lines 432–437), loads tabs via `_tabs.GetAllTabsAsync(studentCode, schoolYear, cycleCode-from-actor)`, applies per-tab `Load` with invalid-tab isolation (lines 452–465), revalidates context again (lines 467–472), then fills guidance from grades (`Guidance.FillFromGrades(..., overwrite: false)`), recomputes guidance/risk, and records `_loadedStudentCode/_loadedSchoolYear/_loadedCycle` (lines 483–485). Any context change during load aborts with a reload prompt.

**Implication for ticket26:** the smallest reachable historical correction is **not** `SaveAllTabsCommand` (5 tabs + risk snapshot + bulk semantics) and **not** the timer. It is a **new, separate single-tab correction command/editor** that mirrors `SaveTabAsync`’s one-tab contract (sanitize + expected-`UpdatedAt` + dirty/conflict + invalid-tab block + loaded-context check) but routes through a confirmed-correction store instead of the ordinary repository path. `SaveAllTabsAsync`’s risk-snapshot tail must not be copied into the correction path.

### 1.5 Is a separate derived-risk update needed for single-tab correction? — Proven **no**

Evidence (exact):

1. `SaveTabAsync` (single-tab) sends only `SaveTabRequest`; `EfProfileRepository.SaveTabAsync` touches only `StudentProfileData` (lines 76–77). No `StudentRiskSnapshot` statement exists in that path.
2. `SaveRiskSnapshotAsync` is called from exactly one production site: `StudentProfileViewModel.cs` line 681, inside `SaveAllTabsAsync` after all 5 tabs saved. A repository-wide search for `SaveRiskSnapshotAsync` returns only that call site plus the service/repository definitions (`ProfileService.cs` lines 54, 225, 238; `EfProfileRepository.cs` line 94). Inventory 19’s claim of an `AbsenceAnalyticsViewModel` caller is **not** reproduced in the current source and must not be treated as fact.
3. The risk timer (`RecomputeRisk`) is purely in-memory (see §1.4). After a single-tab historical correction reloads the profile, `LoadAsync` recomputes `Risk` in memory from the corrected tab; the persisted `StudentRiskSnapshot` row remains the last bulk-saved analytical point-in-time value. Risk is an analytical snapshot (rounded score + truncated level, `ProfileService.cs` lines 231–237), not a regulatory fact, and issuance/history for official prints is owned by ticket20 and must remain intact. Rewriting history’s risk snapshot inside a tab correction would be an extra effect requiring its own operation, digest, and audit — exactly the silent broader effect the spec forbids.
4. `StudentRiskSnapshot` has no `CycleCode` column and no concurrency token. Deriving “its cycle” requires joining through the enrollment (`EfProfileRepository` lines 98–102, 110–112). Including it in the `profile.tab.update` plan would make the plan’s cycle binding unprovable at the backstop.

**Decision (ticket26):** the single-tab correction **must not** write `StudentRiskSnapshot`. The correction confirmation must state that the stored risk indicator is a point-in-time analytical value and is recomputed in memory on next browse, without rewriting historical evidence. Any future need to recompute a historical risk snapshot is a **separate** operation requiring its own ticket (classified in §9), not a hidden tail of ticket26.

### 1.6 Smallest reachable single-tab historical correction — contract

**UI location (exact, no overwrite of ticket20):**

- `StudentProfileView` (`StudentProfileView.xaml` lines 1–607; navigation id `student-profile-prototype`, `PageRegistrations.cs` line 43) already shows the *“وضع القراءة فقط”* `InfoBar` (`ReadOnlyReason`). Add a **correction-only** button inside that read-only panel (or beside `حفظ الكل` in `Ui.PageScaffold.Actions`, line 28) titled *“تصحيح تبويب تاريخي”* bound to a **new** `BeginTabCorrectionCommand`/`CorrectTabCommand` on `StudentProfileViewModel` (new partial file, e.g. `StudentProfileViewModel.Correction.cs`, following the grade/absence partial-file pattern). Ordinary `SaveTabCommand`/`SaveAllTabsCommand` remain disabled for history; the correction command is the **only** enabled edit path when `CanCorrectTab == true`.
- The editor itself is a small dialog/binding to a new `ProfileTabCorrectionEditorViewModel` (like `GradeCorrectionEditorViewModel`) holding: student code/name, data school year, cycle, tab key + Arabic tab label, sanitized-JSON field bindings for **that one tab only** (reusing the existing child `ProfileTabViewModel` field definitions / `ProfileFieldOptions` allowlist), old fingerprint + old `UpdatedAt`, proposed-field validation, and the actor’s reason. Guidance-derived fields (`lit_avg`, `sci_avg`, `alignment_score`, `analysis_*`, `linked_from_grades`) are displayed but the persisted payload remains the sanitizer output; `Guidance.FillFromGrades` must not silently inject grade-derived values into a historical correction — the editor freezes the **persisted sanitized JSON** at load and only the user’s explicit edits change it.
- Preserve file ownership: ticket20 owns `CalculationIssuanceRecord`, `EfCalculationIssuanceStore`, `StudentProfilePrintService`/`Player`/`Coordinator`, `StudentProfileIssuanceHistoryViewModel/Dialog`, and the profile-preview command/lifetime. Ticket26 must not edit those files, add a migration (`0023` is the latest dev migration; ticket26 needs **no schema change**), or change print/preview behaviour. Historical browse/print/read paths stay read-only and non-mutating.

**Pre-dialog freeze (before any confirmation dialog appears):**

1. Capture loaded context: `_loadedStudentCode`, `_loadedSchoolYear`, `_loadedCycle` + live `StudentCode`/`SchoolYear` + `_actor.Current.CycleCode`. Require equality, `!CanWriteProfile` (history), `_invalidTabs == ∅` (or at least the target tab is valid), and the student exists for (Code, Year, Cycle).
2. Fresh trusted read of the exact persisted row via `IProfileCorrectionStore.ReadSnapshotAsync(studentCode, schoolYear, cycleCode, tabKey)` (EF, `AsNoTracking` for the fingerprint input + the enrollment row for `StudentId`). Snapshot carries: `StudentId`, `StudentCode`, `StudentName` (for display), `SchoolYear`, `CycleCode`, `TabKey`, persisted `DataJson` (in-memory only), `UpdatedAt` (`DateTime?`), `DeletedAt`, sanitized old JSON string, old SHA-256 fingerprint, `ExpectedUpdatedAt` (= persisted `UpdatedAt`, or null when no row). When no row exists, the fingerprint hashes the *absence* (null), mirroring the absence pattern.
3. Build the frozen proposal: run `ProfileTabSanitizer.Sanitize(tabKey, proposedRawJson)` and freeze the **sanitized** string (not the raw editor text). If sanitize fails or the sanitized result equals the old sanitized result (no changes), refuse before dialog (`NO_CHANGES`, same as grade/absence).
4. Capture the immutable `ProfileCorrectionRequest` (see §1.7) with `ExpectedStateHash` = old fingerprint, proposed sanitized JSON (in-memory), `ExpectedUpdatedAt`, and empty `Reason`. Build `CorrectionOperation` via `ProfileCorrection.For(request, actorCycle)` and call `CorrectionExecution.Prepare(...)`. Any `YearReopen`/`ProfileWrite`/cycle/year mismatch throws here (except for session binding, which is also checked here).
5. Show the Arabic confirmation (`ConfirmRequest`, `ConfirmType.Warning`, `RequireInput:true`, placeholder *“سبب التصحيح مطلوب”*). Detail must name: data school year, cycle, student code/name, tab label, old fingerprint + old `UpdatedAt`, new fingerprint + new `UpdatedAt` (or *“تبويب جديد”*), and the effect statement: *“يُعدَّل هذا التبويب فقط في السنة المحددة؛ تبقى البيانات الأخرى وفهرس الخطر والإصدارات السابقة دون تغيير. لا تُحفظ المحتويات الحساسة في سجل التدقيق.”* Confirm text: *“تأكيد التصحيح”*. Cancellation, blank reason, or any context drift (student/year/cycle/roles/`CorrectionStamp`/`StateHash`/proposal change) cancels with **no** write and **no** audit, and disposes the `PendingCorrection`/`ConfirmedCorrection` one-shot.
6. Only after confirm: `using ConfirmedCorrection confirmed = pending.Confirm(reason.Trim()); await confirmed.ExecuteAsync(token => _tabs.CorrectHistoricalTabAsync(request with { Reason = reason.Trim() }, token), ct);` On success, reload the tab (`ReloadTabAsync`) and clear that tab’s dirty flag; on conflict show *“تم تعديل هذا التبويب في جلسة أخرى؛ يرجى إعادة التحميل.”*

**Post-dialog / pre-commit revalidation:** the service `CorrectHistoricalTabAsync` and the store must re-read the row fresh inside the unit of work, compare fingerprint + `UpdatedAt` + enrollment `StudentId` + cycle, verify `ConfirmedCorrection.Current.Matches(ProfileCorrection.For(request, actorCycle))` and `Reason`, call `_guard.Require(new AcademicWriteIntent(ProfileWrite, dataYear, StudentId: enrollmentId, Operation: "profile.tab.update"))`, require `RequirePendingEffectsUnchanged()` before the single `SaveChangesAsync`, then `RequireCompletedAsync` (persisted row + audit exact) and `confirmation.RequireValid()` after the save — identical to the grade/absence store sequence (`EfGradeCorrectionStore` lines 80–119; `EfAbsenceCorrectionStore` lines 105–155).

### 1.7 Exact request / fingerprint / digest contract (Application)

New file `Application/Profile/ProfileCorrection.cs` (additive; existing `ProfileService.cs` gains only `CorrectHistoricalTabAsync` + optional ctor params):

```csharp
public sealed record ProfileCorrectionSnapshot(
    long StudentId, string StudentCode, string StudentName,
    string SchoolYear, string CycleCode, string TabKey,
    string SanitizedDataJson, DateTime? UpdatedAt, DateTime? DeletedAt,
    string StateHash);

public sealed record ProfileCorrectionRequest(
    string StudentCode, string SchoolYear, string CycleCode, string TabKey,
    long StudentId,                       // enrollment row id, frozen pre-dialog
    string ExpectedStateHash,             // SHA-256 hex of old sanitized JSON + identity + timestamps
    DateTime? ExpectedUpdatedAt,          // null == tab row absent
    string SanitizedDataJson,             // sanitized proposed JSON (frozen; in-memory only)
    string Reason);

public static class ProfileCorrection {
    public const string Operation = "profile.tab.update";
    public static CorrectionOperation For(ProfileCorrectionRequest r, string actorCycle);
    public static string Fingerprint(StudentProfileData? row);
}
```

- `Fingerprint(row)` hashes `{StudentId, StudentCode, SchoolYear, CycleCode, TabKey, DataJson, UpdatedAt, DeletedAt}` (canonical JSON, `SHA256`, hex string). Absence (`row is null`) hashes `{present:false, StudentId, StudentCode, SchoolYear, CycleCode, TabKey}`. The hash input includes the sanitized JSON **string** (never field-by-field values) so per-field semantics stay opaque to the audit.
- `For(request, actorCycle)` hashes `{StudentCode, SchoolYear, CycleCode, TabKey, StudentId, ExpectedStateHash, ExpectedUpdatedAt, SHA256(SanitizedDataJson)}` — **hash of hashes**, never the raw sanitized JSON — plus `Capability.ProfileWrite`, `CorrectionTarget("StudentProfileData", "{StudentCode}:{TabKey}")`. `Reason` is **not** in the digest (it is checked separately via `confirmation.Reason == request.Reason.Trim()`, like teacher/grade).
- `IProfileCorrectionStore.ReadSnapshotAsync` / `CorrectAsync` mirror `IGradeCorrectionStore` / `IAbsenceCorrectionStore` signatures.
- `ProfileTabService` gains `CorrectHistoricalTabAsync` + `GetTabCorrectionSnapshotAsync` (like `GradeService.CorrectHistoricalGradeAsync` + `GetCorrectionSnapshotAsync`), plus `SupportsHistoricalCorrection => _correctionStore is not null && _unit is not null`. Ctor gains **optional** `IProfileCorrectionStore?`, `IUnitOfWork?`, `TimeProvider?` params (defaults null) so existing `AddTransient<ProfileTabService>()` still resolves; production wiring supplies them (see §8). Ordinary `SaveTabAsync`/`SaveRiskSnapshotAsync` are untouched.

### 1.8 Field / effect matrix (profile)

| Entity | State | Allowed to change | Must remain identical (plan rejects any change) | Audit |
|---|---|---|---|---|
| `StudentProfileData` (Modified, row existed) | Modified | `DataJson`, `UpdatedBy`, `UpdatedAt` (system) | `Id`, `StudentId`, `StudentCode`, `TabKey`, `SchoolYear`, `CycleCode`, `CreatedAt`, `DeletedAt` | exactly 1 compact row (see §1.9) |
| `StudentProfileData` (Added, row absent — genuine missed tab) | Added | `StudentId`, `StudentCode`, `SchoolYear`, `CycleCode`, `TabKey`, `DataJson`, `UpdatedBy`, `CreatedAt`/`UpdatedAt` (system) | same identity fields must equal request; `DeletedAt` must be null | exactly 1 compact row, `Action=Created` |
| `StudentRiskSnapshot` | — | **nothing** — any pending entry refuses the save | — | — |
| Other 4 tabs / `Student` / `GradeRecord` / issuance rows | — | nothing (any pending entry refuses) | — | — |
| `Deleted` (`DeletedAt` set or `Remove`) | — | **refused** — profile correction never deletes a tab | — | — |

`RequirePendingEffectsUnchanged()` (absence-plan pattern, `AbsenceCorrectionPlan.cs` lines 120–132) is required **before** `SaveChangesAsync`: pending entries must equal the registered plan effects exactly. The interceptor’s `UpdatedAt` stamping is allowed only on the planned row.

### 1.9 Audit minimization (exact schema)

Explicit `AuditLogEntry` built by `ProfileCorrectionPlan` (not by the interceptor; the interceptor must be told to skip its duplicate for this operation — see §7):

- `EntityType="StudentProfileData"`, `EntityId="{StudentCode}:{TabKey}"` (same as operation target).
- `CycleCode=request.CycleCode`, `ActorUserId=confirmation.ActorId`, `Reason=confirmation.Reason`, `Action=Created` (insert) or `Updated` (modify), `UtcAt=plan.WriteTime`.
- `BeforeJson` / `AfterJson` = canonical JSON of `{operation, schoolYear, cycleCode, studentCode, tabKey, updatedAt (old/new ISO or null), stateHash (old/new hex), sanitizedJsonHash (SHA-256 hex of old/new sanitized JSON)}` **only**. No `DataJson` content, no key names beyond `tabKey`, no note/field values, no health/social/economic/guidance/family graphs. The sanitized JSON itself lives **only** in `student_profile_data.data_json`.
- `RequiredCompletedAsync` must verify the persisted audit by primary key (`audit.Id`) + full field equality + `Id != 0`, exactly as `AbsenceCorrectionPlan.RequireCompletedAsync` does for its audit (lines 170–181), plus an exact-persisted-scope count check (one `StudentProfileData` row with the expected `(Code, Year, TabKey, Cycle)` and expected `DataJson` hash; one audit row with `EntityId`).
- The plan must also verify `confirmation.RequireValid()` at `Enter`, before save, and after save (final session check), and refuse forged `OriginalValues` by comparing entry originals to the independent no-tracking snapshot (grade-plan `Allows`, lines 80–91; absence-plan `Matches`, lines 375–390).

### 1.10 Real ambiguity grounded in source (none blocking)

1. **Unique index excludes cycle.** `(StudentCode, TabKey, SchoolYear)` unique without cycle means a row created under one cycle blocks the same tab under another cycle. The repository’s foreign-cycle refusal (lines 45–51) makes the row effectively single-cycle. The correction fingerprint nevertheless includes `CycleCode` and the guard binds the actor cycle, so a cross-cycle correction is refused as `ForeignCycle`/`Conflict` rather than silently duplicating. No schema change is proposed.
2. **`Guidance` autofill.** `Guidance.FillFromGrades` injects grade-derived values into the guidance VM on load. Ticket26 must not treat those in-memory injections as persisted truth; only the sanitized persisted JSON is fingerprinted. No ambiguity remains once that rule is stated.
3. **Inventory 19’s `AbsenceAnalyticsViewModel` risk caller** could not be reproduced by source search. Ticket26 relies only on verified call sites.

---

## 2. Manual `TeacherCycleAffiliation` — bounded correction

### 2.1 Production call chain

```
TeacherDetailViewModel / TeachersViewModel
  --> AffiliationService.AddManualAsync / RemoveManualAsync   (.Application/Teachers/AffiliationService.cs)
    --> IAffiliationRepository (= EfAffiliationRepository)
        (.Infrastructure/Repositories/EfAffiliationRepository.cs)
          --> Pencil2DbContext.TeacherCycleAffiliations (+ AuditLog via explicit AuditAsync)
          (IUnitOfWork.ExecuteAsync in the service; each repo method calls SaveChanges separately —
           not the single-save plan discipline required for correction)
```

Registration: `AppComposition.cs` lines 166–167: `AddTransient<AffiliationService>()`, `AddTransient<AssignmentReviewService>()`. Repositories: `ServiceCollectionExtensions.cs` lines 63–65: `IAffiliationRepository` → `EfAffiliationRepository`; `IAssignmentReviewRepository` → `EfAssignmentReviewRepository`.

There is no correction store today. Ticket27 adds `IAffiliationCorrectionStore` + `EfAffiliationCorrectionStore` + `AffiliationCorrectionPlan` (and the assignment twins in §3) and threads them through optional ctor params + `IUnitOfWork` (mirroring `TeacherService` lines 85–101 and `GradeService`).

### 2.2 Domain + persistence facts

- `TeacherCycleAffiliation` (`Teacher.cs` lines 52–62): plain POCO — `Id`, `TeacherId`, `SchoolYear`, `CycleCode`, `Source` (`Ministry`|`Manual`), `IsActive`, `Reason`, `Note`. **Not** `AuditableEntity` (no timestamps, no concurrency token, no soft delete). One row per (TeacherId, SchoolYear, CycleCode). The backstop still inspects it because it has a `SchoolYear` property.
- `EfAffiliationRepository.UpsertAsync` (lines 88–126): finds by `Id` if `Id>0` else by (Teacher, Year, Cycle); adds or overwrites **all** of `TeacherId/SchoolYear/CycleCode/Source/IsActive/Reason/Note`; `SaveChangesAsync`. `DeleteManualAsync` (lines 128–147): finds by keys, `Remove` (real SQL `DELETE`), `SaveChangesAsync`. The class comment (lines 12–17) is normative: *“Ministry/manual rows live in teacher_cycle_affiliations (not soft-deletable), so manual removal is a real DELETE; the operation is audited explicitly by AuditAsync in the same unit of work.”*
- `AuditAsync` (lines 149–175): writes `AuditLogEntry { UtcAt=context.UtcNow, ActorUserId=context.CurrentUser.UserId, Action=Updated, EntityType="TeacherCycleAffiliation", EntityId=teacherId, CycleCode=single cycle or null, BeforeJson=null, AfterJson={schoolYear, source, cycles}, Reason=kind }`. It is an **explicit** audit (separate `SaveChangesAsync`), not the interceptor (the entity is not `IAudited`). The correction plan must emit **one** compact audit in the **same** save as the row effect — the ordinary two-save sequence is not reused.
- Service gates shared by add/remove/import (`AffiliationService.cs` lines 82–120, 122–157, 164–232):
  - `AccessPolicy.Require(actor, TeachersWrite)` + `_guard.Require(ForYear(TeachersWrite, year))`.
  - `CycleAccess.RequireActorCycle(actor, cycle)` for every target cycle (managers bypass per `CycleAccess.cs` lines 38–45; non-managers limited to their session cycle).
  - `RequireTeacherInYearAsync`: teacher must exist and `teacher.SchoolYear == year` (lines 234–255).
  - `RequireInstitutionCycleAsync`: `IsKnownCycleAsync` (includes soft-deleted masters via `IgnoreQueryFilters`, `EfAffiliationRepository.cs` lines 64–77) **and** `IsInstitutionCycleAsync` (live + `IsActive`, lines 79–86). Manual-note ≤500 chars (`AffiliationErrors.ManualNoteMaxLength`, `Teacher.cs` line 82).
  - `AddManualAsync` then `Upsert(..., Source=Manual, IsActive=true, Note=note)` + `Audit("manual_upsert", ...)` (lines 106–117).
  - `RemoveManualAsync` then `Find` → missing = `AFFILIATION_NOT_FOUND`; `Source != Manual` = `AFFILIATION_NOT_MANUAL` (“لا يمكن حذف انتماء وزاري يدويا”, lines 140–150) → `DeleteManualAsync` + `Audit("manual_delete", ...)` (lines 152–154).
  - `ApplyMinistryImportAsync` (ministry-owned; manual wins on same key and blocks the ministry upsert, lines 204–207; vanished ministry cycles are disabled, never deleted, lines 221–226) is **out of scope** for ticket27 and must not be given a correction bypass.

### 2.3 Both reachable UI sites (exact)

- **Teacher detail drawer** (`TeacherDetailViewModel.cs`, view `TeacherDetailView.xaml`, hosted inside `TeachersView.xaml` lines 121–350 as `DetailDrawer`):
  - `AddAffiliationCommand` / `RemoveAffiliationCommand` (lines 57–58, 105–112). `AddAffiliationAsync` (lines 511–535) captures `(TeacherId, SchoolYear, AffiliationCycleCode, AffiliationNote)` from the loaded teacher and calls `AddManualAsync`, then `RefreshAffiliationsAsync`. `RemoveAffiliationAsync` (lines 541–580) **refuses locally** any row with `CanRemove == false` (i.e. ministry, line 550–556, via `MinistryAffiliationNotice`) and otherwise asks `ConfirmRemoveAffiliationAsync` before calling `RemoveManualAsync`. `AffiliationRows` maps `CanRemove = Source == Manual` (lines 368–373, 587–592). `SchoolYear` here is `teacher.SchoolYear` from the loaded row (lines 326–327), not a session guess.
  - Assignment review commands live in the same VM (see §3.3).
- **Teachers list page** (`TeachersViewModel.cs`, view `TeachersView.xaml`):
  - `AddAffiliationCommand` / `RemoveAffiliationCommand` (lines 50–51, 124–129). `AddSelectedAffiliationAsync` (lines 859–868) / `RemoveSelectedAffiliationAsync` (lines 870–879) delegate to `AddAffiliationAsync(teacherId, cycle, note)` (lines 881–890) / `RemoveAffiliationAsync(teacherId, cycle)` (lines 892–901), which call the same service with `SchoolYear` (the page’s session year, line 885/896). **No local ministry refusal** here — the service is the only guard. The list surface is deletion/overwrite-capable for ministry rows only via the service refusal (`AFFILIATION_NOT_MANUAL`), which the correction must preserve.
  - The list page also hosts `ResolveGradeCommand` → `ResolveGradesAsync` (lines 149–152, 777–802) — a **separate bulk path**, out of scope (§3.4).

Both sites bind `AffiliationCycleCode` + `AffiliationNote` and have no historical correction entry today. Ticket27 adds correction commands to **both** VMs (see §2.5), with the detail drawer as the canonical review surface (it already displays source labels and blocks ministry deletion locally) and the list page as a second reachable entry that shares the same service/plan.

### 2.4 Genuine bounded correction (what “correction” means here — and what it does not)

Given the annual/cycle row and ministry-ownership rule, the only genuine historical facts that need a correction path are:

1. **Missed manual affiliation** — the row never existed; a director-owned manual fact for a prior year was recorded in the wrong year or not at all. Correction = create the manual row.
2. **Erroneous manual note / active flag** — the manual row exists with a wrong note (or was left inactive). Correction = update `Note`/`IsActive`/`Reason` on the existing manual row. (`AddManualAsync` already upserts `Note`/`IsActive=true`; the correction adds the `YearReopen` + frozen operation + exact audit that the ordinary path lacks for history.)
3. **Erroneous manual row** — the manual row should not exist for that year/cycle. Correction = delete it (existing `RemoveManualAsync` semantics: physical DELETE + explicit audit).

**Explicitly refused:** overwriting a ministry row by converting its `Source` to `Manual` (the ordinary `AddManualAsync` upsert would do this in place if invoked on a ministry key — the correction must refuse it with `AFFILIATION_NOT_MANUAL` semantics rather than silently adopting it), deleting a ministry fact, changing `TeacherId`/`SchoolYear`/`CycleCode` keys, bulk-creating affiliations for a whole roster, and any teacher deletion (`TeacherService.Delete` requires `TeachersDelete` and stays refused historically; `TeacherDetailViewModel.DeleteTeacherAsync` lines 478–508).

### 2.5 Callable seams, confirmation UI, fingerprints

**Application (`Application/Teachers/AffiliationCorrection.cs`, new):**

```csharp
public sealed record AffiliationCorrectionSnapshot(
    int TeacherId, string SchoolYear, string CycleCode,
    TeacherCycleAffiliation? Existing,       // null == missing; in-memory only
    string StateHash);                        // SHA-256 over existence + all columns

public sealed record AffiliationCorrectionProposal(
    bool ShouldExist,                        // true = create/update manual; false = clear manual row
    string? Note,                            // null-allowed; ≤500 when ShouldExist
    bool IsActive = true);

public sealed record AffiliationCorrectionRequest(
    int TeacherId, string SchoolYear, string CycleCode,
    string ExpectedStateHash, AffiliationCorrectionProposal Proposed,
    string Reason);

public static class AffiliationCorrection {
    public const string Operation = "teacher_affiliation.manual";
    public static CorrectionOperation For(AffiliationCorrectionRequest r, string actorCycle);
}
```

- `Fingerprint` hashes `{TeacherId, SchoolYear, CycleCode, Source-or-null, IsActive-or-null, Reason-or-null, Note-or-null}` (note included in the hash input but never in the audit JSON beyond its hash).
- `For(r, actorCycle)` hashes `{TeacherId, SchoolYear, CycleCode, ExpectedStateHash, ShouldExist, SHA256(Note-or-null), IsActive}` with `Capability.TeachersWrite`, target `("TeacherCycleAffiliation", "{TeacherId}:{CycleCode}")`. `Reason` checked separately.
- `AffiliationService` gains `GetAffiliationCorrectionSnapshotAsync(teacherId, year, cycle)` + `CorrectHistoricalAffiliationAsync(request)` with optional `IAffiliationCorrectionStore?` + `TimeProvider?` ctor params. `SupportsHistoricalCorrection` mirrors the teacher/grade services.

**Store (`EfAffiliationCorrectionStore`, `IUnitOfWork` + `AmbientDbScope`, mirroring `EfGradeCorrectionStore`):**

- `ReadSnapshotAsync` (fresh `AsNoTracking` read by keys + teacher-exists/year check + institution-cycle check) → `AffiliationCorrectionSnapshot` or null.
- `CorrectAsync` inside `IUnitOfWork.ExecuteAsync` + `RuleRevisionPublisher.InTransactionAsync` (savepoint helper reused by grade/absence): require `ConfirmedCorrection.Current` + `Matches` + `Reason`; fresh read the teacher (`Teachers` by id), verify year match, institution-cycle, then fresh-read the affiliation row (`IgnoreQueryFilters` for existence, tracking for the update). Refuse if existing `Source == Ministry` (with `AFFILIATION_NOT_MANUAL`), if expected hash ≠ fresh hash, if proposal proposes no change, or if `ShouldExist==false` and no manual row. Apply exactly one mutation:
  - missing + `ShouldExist` → `Add(new TeacherCycleAffiliation { TeacherId, SchoolYear, CycleCode, Source=Manual, IsActive=proposal.IsActive, Reason=null, Note=proposal.Note })`
  - manual + `ShouldExist` → update `IsActive`, `Note` (and `Reason` if the proposal explicitly carries it; `Reason` is otherwise left as-is — the ordinary `AddManual` leaves `Reason` null on manual rows)
  - manual + `!ShouldExist` → `Remove(row)` (physical delete, same as `EfAffiliationRepository.DeleteManualAsync`)
  Register the row effect with the plan, call `plan.RequirePendingEffectsUnchanged()`, **one** `SaveChangesAsync`, then `RequireCompletedAsync` + `confirmation.RequireValid()`.

**UI (both sites, shared confirmation helper):**

- Detail: new `BeginAffiliationCorrectionCommand` / `CorrectAffiliationCommand` on `TeacherDetailViewModel` (new partial `TeacherDetailViewModel.Correction.cs`), enabled only when `HasTeacher && dataYear < currentYear && YearReopen && TeachersWrite && SelectedAffiliationCycle is set/selected`. The correction mirrors `RemoveAffiliationAsync`’s local ministry notice: when the selected cycle’s row is ministry-sourced, the command is disabled with the `MinistryAffiliationNotice` text, not a silent act.
- List: new `BeginAffiliationCorrectionCommand` / `CorrectAffiliationCommand` on `TeachersViewModel` (new partial `TeachersViewModel.Correction.cs`), enabled only when a teacher is selected, a cycle is entered, and the same authority checks pass. Both VMs share one `AffiliationCorrectionEditorViewModel` + one confirmation-builder (old: source/isActive + omission; new: manual/note-length/isActive) so the two surfaces cannot diverge. The dialog names data year, teacher, cycle, source transition, and the fact that ministry rows and other annual rows are untouched.
- In both VMs the pre-dialog capture must freeze `(TeacherId, SchoolYear-from-loaded-teacher, CycleCode, ExpectedStateHash, proposal)` + `PendingCorrection`, exactly as `TeacherEditorViewModel.CorrectAsync`/`ConfirmCorrectionAsync` (lines 408–507) and `GradesSheetsViewModel.Correction` (lines 84–167) do, with `ActiveYearChanged` subscription during the dialog and post-dialog + pre-commit `RequireValid` revalidation. Success refreshes `AffiliationRows` via the existing `RefreshAffiliationsAsync` / `RefreshAsync` paths.

### 2.6 Field / effect matrix (affiliation)

| Row state → proposal | Allowed effects | Must remain identical | Audit (`Action`, `BeforeJson`/`AfterJson` content) |
|---|---|---|---|
| missing → `ShouldExist` | 1× `TeacherCycleAffiliation` **Added** (`Source=Manual`) + 1× `AuditLogEntry` Added | `TeacherId`/`SchoolYear`/`CycleCode` keys; no other row | `Created`; `{operation, schoolYear, teacherId, cycleCode, source:Manual, isActive, noteHash, stateHash}` |
| Manual → `ShouldExist` (note/active change) | 1× **Modified** + 1× audit Added | keys + `Source` (must stay `Manual`); `Reason` unless proposal changes it | `Updated`; before/after `{..., source, isActive, noteHash, stateHash}` |
| Manual → clear (`!ShouldExist`) | 1× **Deleted** (physical) + 1× audit Added | — (row gone) | `Deleted`; before snapshot + after `{present:false}` |
| Ministry → anything | **refused** before plan | — | no row, no audit |
| Any other row / `Teacher` row / assignment row | refused (pending-effects check) | — | — |

Note text is bounded (≤500) and hashed into the audit (`SHA256(Note)`); raw note stays only in `TeacherCycleAffiliations.Note`. `Reason` column on manual rows is left null by the ordinary path; the correction does not invent a use for it.

---

## 3. `TeacherTeachingAssignment` review — bounded correction

### 3.1 Production call chain

```
TeacherDetailViewModel.ReviewAssignmentAsync (confirm/reject/move)
  --> AssignmentReviewService.ReviewAsync   (.Application/Teachers/AssignmentReview.cs)
    --> IAssignmentReviewRepository.UpdateDecisionAsync (= EfAssignmentReviewRepository)
        (.Infrastructure/Repositories/EfAssignmentReviewRepository.cs)
          --> Pencil2DbContext.Set<TeacherTeachingAssignment> (plain POCO; SaveChanges inside repo)
```

`AssignmentReviewService` ctor (`AssignmentReview.cs` lines 83–102) takes `repo, actor, schoolYears, grades?, teachers?, clock?, guard?`. Registration: `AppComposition.cs` line 167. UI entry: `TeacherDetailViewModel` commands `ConfirmAssignmentCommand` / `RejectAssignmentCommand` / `MoveAssignmentCommand` (lines 79–81, 113–124) → `ReviewAssignmentAsync` (lines 415–437). List page hosts only the bulk `ResolveGradeCommand` (§2.3) — there is **no** single-assignment review UI on the list page today; the drawer is the sole reachable single-row surface.

### 3.2 Domain + persistence facts

- `TeacherTeachingAssignment` (`TeacherTeachingAssignment.cs` lines 30–62): plain POCO, **not** `AuditableEntity` — `Id`, `TeacherId`, `SchoolYear`, `CycleCode`, `LevelCode`, `Section`, `SubjectCode`, `SubjectLabel`, `Source`, `SourceFileName`, `DecisionSource`, `DecidedByUserId`, `DecidedAt` (legacy ISO `yyyy-MM-ddTHH:mm:ss.fffZ`, nullable), `Confidence` (`confirmed`/`review_required`/`rejected`, `AssignmentConfidence`), `IsActive`. No timestamps, no concurrency token, no soft delete. Closed confidence set (`AssignmentConfidence.IsValid`).
- `AssignmentReviewService.ReviewAsync` (lines 145–203): manager-only (`IsManager`: Admin/Principal/Developer, lines 104–107); validates id + confidence; `FindAsync` must return the row (line 166–170); `_guard.Require(ForYear(TeachersWrite, row.SchoolYear))` (line 171); resolves `targetCycle` (default = current `CycleCode`, lines 173–177); `CycleAccess.RequireActorCycle` for **both** current and target cycles (lines 178–179); derives `DecisionSource` **from the role** (Admin → `admin_decision`, else `principal_decision`, lines 181–183); stamps `decidedAt` from the injected clock (lines 184–185) and `decidedBy` from the actor `UserId` (lines 186–188); calls `UpdateDecisionAsync(..., isActive = confidence != Rejected)` (lines 190–198); re-reads and returns the updated row. There is **no** unit of work, **no** concurrency check, and **no** explicit audit row (the entity is not `IAudited`).
- `EfAssignmentReviewRepository.UpdateDecisionAsync` (lines 102–128): lease, find by `Id`, silent no-op if missing, sets **exactly** `CycleCode`, `Confidence`, `DecisionSource`, `DecidedByUserId`, `DecidedAt`, `IsActive`; `SaveChangesAsync`. Any other column (`TeacherId`, levels/sections/subjects, `Source`) is untouched.
- `AddSuggestionsAsync` (lines 66–100) inserts missing manager-review suggestions (`Source=manager_review`, `Confidence=review_required`) — used by `ResolveGradesAsync`, not by `ReviewAsync`. Out of scope for the single-row correction.

### 3.3 Cycle binding — do not assume row-cycle == actor-cycle

- `CycleAccess.RequireActorCycle` (`CycleAccess.cs` lines 37–45): Admin/Principal/Developer bypass the cycle check entirely; other roles must match the session cycle. `AssignmentReviewService` therefore **intentionally** allows a manager whose session cycle is, say, `collegial` to confirm/reject/move a row whose source cycle is `qualifiant`, and to move it to any target cycle. The `CorrectionExecution` contract (`CorrectionExecution.cs` lines 43–51) separately requires `Operation.CycleCode == actor.CycleCode`. Ticket27 must satisfy **both**:
  - `Operation.CycleCode` = actor session cycle (frozen pre-dialog).
  - Guard branch must **not** require `row.CycleCode == Operation.CycleCode` (unlike grade/absence/profile, which do). Instead the store re-validates `CycleAccess.RequireActorCycle(actor, sourceCycle)` + `CycleAccess.RequireActorCycle(actor, targetCycle)` on the fresh read, and the `InputDigest` binds `sourceCycle` + `targetCycle` + expected fingerprint.
  - The confirmation warning must name **all three**: session cycle, source cycle, target cycle. When `targetCycle != sourceCycle` (a move), the warning adds the explicit sentence that the assignment leaves one cycle’s queue and joins another, affect­ing that cycle’s timetable/grade-suggestion consumers for that data year only. When `targetCycle == sourceCycle`, no cross-cycle warning is needed. No other cycle bypass is introduced.

### 3.4 Single grade-identity correction — uncovered (separate required work, not implemented here)

`AssignmentReviewService.ResolveGradesAsync` (lines 250–317) is a **bulk** operation: it groups unresolved `GradeRecord`s by (raw teacher name, subject, section), resolves every row in the group to one teacher (`GradeStore.ResolveTeacherAsync`), then creates manager-review assignment suggestions (`AddSuggestionsAsync`). It requires `GradesWrite` + `TeachersWrite` + manager role, uses the **session** year (`RequireSchoolYearAsync` via `ISchoolYearProvider`), and is surfaced on the teachers list page (`ResolveGradeCommand`) with a target-teacher picker.

The delivered grade-cell adapter (`GradeCorrection`, ticket21/25) corrects one `GradeRecord`’s `Grade`/`Absence` scalars only; its `Fingerprint` covers all 22 grade columns including teacher provenance (`TeacherId`, `TeacherName`, `TeacherResolution`) and **rejects** any change to them (`GradeCorrectionPlan.Expected` allows only `Grade`, `Absence`, `UpdatedAt` — `GradeCorrectionPlan.cs` lines 134–140). `GradeService.ReassignTeacherAsync` (the redistribution participant) is a bulk, timetable-driven reassignment across semesters with its own guard loop (`GradeStore.cs` lines 281–297), not a single-row factual fix.

**Therefore:** fixing one historical grade row’s wrong teacher identity (`TeacherId`/`TeacherName`) after a wrong bulk resolve is **not** covered by `grade.update` and must not be smuggled into `teacher_assignment.review`. The genuine need is concrete (a wrongly resolved import name leaves a wrong teacher label on the grade row even after the assignment decision is corrected), but its bounded shape — one `GradeRecord` row, `TeacherId`/`TeacherName`/`TeacherResolution` effects, `GradesWrite` + `TeachersWrite`, import-provenance preservation, `grade.update`-distinct operation — is a **separate adapter** requiring its own ticket. This report classifies it as `separate-required` (§9) and ticket27 explicitly refuses it: if the requested assignment correction would require a grade-row change, ticket27 returns `NOT_COVERED_SEPARATE` with no write rather than performing the bulk resolve.

### 3.5 Callable seams, UI, fingerprints (assignment)

**Application (`Application/Teachers/AssignmentCorrection.cs`, new):**

```csharp
public sealed record AssignmentCorrectionSnapshot(
    int AssignmentId, string SchoolYear,
    string CycleCode, int TeacherId,           // provenance, never changed
    string? LevelCode, string? Section, string? SubjectCode, string? SubjectLabel,
    string Source, string DecisionSource, int? DecidedByUserId, string? DecidedAt,
    string Confidence, bool IsActive,
    string StateHash);

public sealed record AssignmentCorrectionProposal(
    string Confidence,                          // confirmed | review_required | rejected
    string? TargetCycleCode);                   // null == keep source cycle (a move iff != source)

public sealed record AssignmentCorrectionRequest(
    int AssignmentId, string SchoolYear,
    string ExpectedStateHash, AssignmentCorrectionProposal Proposed,
    string Reason);

public static class AssignmentCorrection {
    public const string Operation = "teacher_assignment.review";
    public static CorrectionOperation For(AssignmentCorrectionRequest r, string actorCycle,
        string sourceCycle);
}
```

- `Fingerprint` hashes all 14 columns of the row. `For` hashes `{AssignmentId, SchoolYear, sourceCycle, targetCycle-or-source, ExpectedStateHash, Confidence}` with `Capability.TeachersWrite`, target `("TeacherTeachingAssignment", "{AssignmentId}")`.
- `AssignmentReviewService` gains `GetAssignmentCorrectionSnapshotAsync(id)` (delegates to the correction store; preserves the non-manager `GetForTeacherAsync` filter — non-managers see only `confirmed+active`, lines 113–128) + `CorrectHistoricalAssignmentAsync(request)`, with optional `IAssignmentCorrectionStore?` + `TimeProvider?` ctor threading (clock already exists).

**Store + plan (single-save discipline):**

- `EfAssignmentCorrectionStore.ReadSnapshotAsync` (fresh tracked-identity read by `Id` + teacher-name join for display, like `FindAsync`) → snapshot (+ `StateHash`) or null.
- `CorrectAsync` in `IUnitOfWork` + `RuleRevisionPublisher.InTransactionAsync`: requires confirmed correction; fresh-reads the row; verifies fingerprint, that `row.SchoolYear < currentYear`, that the row’s teacher still exists for that year (join re-check, like `ListForTeacherAsync`), that `CycleAccess` passes for source + target, and that confidence is valid; `NoChanges` when the normalized proposal equals the current decision (confidence + target cycle + `DecisionSource` + `IsActive` derivation). Applies **exactly**: `CycleCode=target`, `Confidence=proposal`, `DecisionSource=role-derived`, `DecidedByUserId=actor`, `DecidedAt=ISO clock`, `IsActive=confidence != rejected`. No insert/delete, no `TeacherId`/subject/section/source change. `RequirePendingEffectsUnchanged()` → one `SaveChangesAsync` → `RequireCompletedAsync` (row + audit exact, identity-observed) → `confirmation.RequireValid()`.
- Because the entity has no `UpdatedAt`, staleness is proven **only** by the full-state fingerprint (like `AbsenceDay`, which also lacks `UpdatedAt` — its plan does the same). A timestamp-based overwrite check must not be invented.

**UI (sole canonical surface — detail drawer):**

- New `BeginAssignmentCorrectionCommand` / `CorrectAssignmentCommand` on `TeacherDetailViewModel` (same partial as affiliation, §2.5) taking the selected `TeacherAssignmentRow`. Enabled only when `CanReviewAssignments` (manager), `dataYear < currentYear`, `YearReopen`, and the row is loaded for the drawer’s teacher/year. The editor exposes only confidence + optional move-cycle (reusing `MoveCycleCode` and its nonblank gate, lines 121–124). `DecisionSource`/`DecidedAt`/`IsActive` are shown read-only as derived values. Confirmation names assignment (teacher, level/section/subject), source→target cycles, confidence, session cycle, and the derived fields. On success, `LoadAssignmentRowsAsync` refreshes (lines 381–413). The bulk `ResolveGradeCommand` on the list page is untouched and never invoked by this path.

### 3.6 Field / effect matrix (assignment)

| Entity | Allowed to change | Must remain identical (plan rejects) | Audit |
|---|---|---|---|
| `TeacherTeachingAssignment` (Modified, same row) | `CycleCode`, `Confidence`, `DecisionSource`, `DecidedByUserId`, `DecidedAt`, `IsActive` | `Id`, `TeacherId`, `SchoolYear`, `LevelCode`, `Section`, `SubjectCode`, `SubjectLabel`, `Source`, `SourceFileName` | exactly 1 compact row (see below) |
| Any insert / any delete / second row / grade row / affiliation row | **refused** (pending-effects / scope checks) | — | — |

Audit: `EntityType="TeacherTeachingAssignment"`, `EntityId="{AssignmentId}"`, `CycleCode=actorCycle` (operation cycle, not source/target), `Action=Created` never, `Updated` (or `Deleted` never). `BeforeJson`/`AfterJson` = `{operation, schoolYear, assignmentId, sourceCycle, targetCycle, confidence, decisionSource, decidedByUserId, decidedAt (ISO), isActive, stateHash}` bounded to these scalars. `DecidedAt` is ISO text, not a timestamp column.

---

## 4. Audit minimization — global rules for 26/27

1. **Never serialize** `StudentProfileData.DataJson` content, profile-graph field values, note texts, health/social/economic/guidance/family JSON, or `Note` free text into `BeforeJson`/`AfterJson`. Only operation metadata + SHA-256 hex fingerprints/hashes. The sanitized profile payload is stored **only** in `student_profile_data.data_json`.
2. `StudentProfileDataConfiguration` marks `DataJson` `IsAuditRedacted()` (`StudentProfileDataConfiguration.cs` line 20). `AuditSaveChangesInterceptor.Snapshot` renders redacted properties as `AuditRedaction.Mask` (lines 419–421, 443–445). Plans must not bypass this by copying the value into a hand-built JSON — and need not, because the plan audit never reads `DataJson` at all.
3. Affiliation `Note` (≤500) and assignment scalars are not health data, but the same minimization applies: audit stores `SHA256(Note)` + length, never the note. Assignment audit stores decision scalars only; there is no sensitive free text to minimize beyond that.
4. Every correction audit is created by the **plan** in the same `SaveChangesAsync` as the row effect (grade/absence discipline). The interceptor’s generic audit for the row (if the entity ever becomes `IAudited`) must be **skipped** for the managed operation — exactly the pattern used for `GradeRecord` (`AuditSaveChangesInterceptor.cs` lines 222–227) and `AbsenceDay`/`Absence` (lines 229–234). `StudentProfileData`/`TeacherCycleAffiliation`/`TeacherTeachingAssignment` are currently not `IAudited`, so no duplicate is generated today; the skip must still be added so a future `IAudited` marker cannot silently double-audit raw content.
5. Audit failure rolls back the row effect and vice versa: `AuditSaveChangesInterceptor.SaveWithAudit` wraps the two saves in one transaction and calls `ConfirmedCorrection.Current?.RequireValid()` before commit (lines 86–117, 119–160). Plans additionally verify the persisted audit by key + full equality in `RequireCompletedAsync` and verify `RequireValid()` before/after save. A cancelled/failed save must produce **no** successful correction event (spec §1).

---

## 5. Consolidated field / effect matrix

| Operation | Row(s) touched | Before-fingerprint (immutable, pre-dialog) | After-fingerprint (immutable, proposed) | Exact permitted effects |
|---|---|---|---|---|
| `profile.tab.update` (26) | 1× `StudentProfileData` (Code, Year, Tab, Cycle) | `StateHash(old sanitized JSON, identity, UpdatedAt)` + `ExpectedUpdatedAt` (null if absent) | `StateHash(new sanitized JSON, identity, new UpdatedAt)` + `SHA256(new sanitized JSON)` | Modified/Added row (`DataJson`,`UpdatedBy`,`UpdatedAt` + `CreatedAt` on insert) + 1 audit |
| `teacher_affiliation.manual` (27a) | 1× `TeacherCycleAffiliation` (Teacher, Year, Cycle) | `StateHash(existence, Source, IsActive, Reason, Note)` | `StateHash(Manual, IsActive, Note)` or `{present:false}` | Added/Modified/Deleted (manual only) + 1 audit; Ministry refused |
| `teacher_assignment.review` (27b) | 1× `TeacherTeachingAssignment` (Id) | `StateHash(all 14 columns)` | `StateHash(6 decision columns updated, 8 identity columns fixed)` | Modified only + 1 audit; no insert/delete |

All three plans bind the **exact** `DbContext` instance, the **exact** row/entity instance(s), the independently loaded database values, the immutable request, and the ambient `ConfirmedCorrection` instance (`ReferenceEquals` checks, grade-plan lines 65–72; absence-plan lines 88–95). `Allows(entry)` compares every original/current property against the trusted snapshot and rejects forged `OriginalValues` (`GradeCorrectionPlan.cs` lines 74–91; `AbsenceCorrectionPlan.cs` lines 100–118, 375–390).

---

## 6. Guard / backstop / interceptor hooks (shared edits supplied to parent — do not edit these files directly in 26/27)

The active lanes 22/23 own the main guard/backstop files (`AbsenceCorrection`/`RulePackage` branches). Tickets 26/27 **must not** rewrite those files. They supply a **parent-merged hook patch** (same pattern as ticket23’s `validation/23-guard-hooks.patch`) containing only the additive hunks below, preserving every existing branch.

### 6.1 `AcademicWriteGuard.cs` (`Application/Auth/AcademicWriteGuard.cs`)

Add three `year < currentYear` branches inside `EvaluateYear` (after the absence branch, lines 339–358, before the `IsClosed` refusal at line 360), each mirroring the grade branch (lines 322–337) but with the operation-specific predicate:

1. `profile.tab.update` + `Capability.ProfileWrite` + `CorrectionTarget.EntityType == "StudentProfileData"` + `EntityId == "{StudentCode}:{TabKey}"` (parsed back; year/cycle/actor checked against the operation) + `ActorId + CycleCode + Matches`.
2. `teacher_affiliation.manual` + `Capability.TeachersWrite` + `EntityType == "TeacherCycleAffiliation"` + `EntityId == "{TeacherId}:{CycleCode}"`. **Cycle predicate:** do **not** require `row.CycleCode == actorCycle` (manager full access). Only `Operation.CycleCode == actor.CycleCode` + `ActorId` + `Matches` are enforced here; source/target cycle validity is rechecked in the store via `CycleAccess`. Document the divergence in the hunk comment.
3. `teacher_assignment.review` + `Capability.TeachersWrite` + `EntityType == "TeacherTeachingAssignment"` + `EntityId == AssignmentId`. Same cycle divergence as (2).

Also add the `AcademicWriteIntent` plumbing if not already present: the guard reads `Intent.Operation`, `Intent.StudentId`/`Intent.TeacherId`/`Intent.GradeId`/`Intent.Date`. For profile/affiliation/assignment the service passes `StudentId` (enrollment id for profile, `TeacherId` for affiliation, `Id`-as-`TeacherId` or a new `AssignmentId` field) — recommend adding two explicit nullable fields to `AcademicWriteIntent` (`ProfileKey`, `AssignmentId`) rather than overloading `TeacherId`, to keep each branch’s parsing unambiguous. This is an additive record change; all existing construction sites (`ForGrade`/`ForAbsenceDate`/`ForYear` + explicit `new AcademicWriteIntent(...)` with named args) are unaffected.

### 6.2 `ClosedYearBackstop.cs` (`Infrastructure/Data/ClosedYearBackstop.cs`)

- In `ThrowIfBlocked` (lines 83–93), extend the operation-name allowlist (line 88) with the three new operation names so a managed correction audit row is not misclassified as an out-of-scope effect. The `IsConfirmedEffect` dispatch (lines 159–225) gains three `if` branches routing to `ProfileCorrectionPlan.IsConfirmed`, `AffiliationCorrectionPlan.IsConfirmed`, `AssignmentCorrectionPlan.IsConfirmed` (mirroring lines 173–181). No other backstop logic changes.

### 6.3 `AuditSaveChangesInterceptor.cs`

- In `Capture` (lines 222–234), add skips for the three managed operations (entity-type + operation-name check, like grade/absence) so the plan’s explicit audit is the sole evidence and no auto-audit can ever serialize `DataJson`. `StudentProfileData`/`TeacherCycleAffiliation`/`TeacherTeachingAssignment` are not `IAudited` today, but the skip is required for future-proofing and for the `IsAuditRedacted` defence in depth.

### 6.4 Interaction with ticket20 / ticket09 (file ownership)

| Lane | Owns (do not overwrite) | 26/27 touch |
|---|---|---|
| **20 (issuance)** | `CalculationIssuanceRecord`, `CalculationIssuanceGuard`, `EfCalculationIssuanceStore`, `StudentProfilePrintService/Coordinator`, `StudentProfileIssuanceHistoryViewModel/Dialog`, profile-preview lifetime, migration `0023` + snapshot | Nothing. 26 must not edit issuance files or change preview/print behaviour. 26’s audit never enters issuance (spec: *“never serialize … into compact audit or issuance”*). |
| **09 (teacher editor)** | `TeacherService.CorrectHistoricalTeacherAsync` + `TeacherCorrection*` + `TeacherEditorViewModel` correction mode + `TeacherCorrectionComposition` | Nothing. 27 must not edit `TeacherEditorViewModel.cs`, `TeacherService.cs` correction paths, or the `teacher.update` operation. Read-only reuse of validation helpers is fine. |
| **21/25 (grades)** | `GradesSheetsViewModel.Correction.cs`, `GradeCorrection*`, grade guard/backstop branches | Nothing. 27’s grade-identity gap (§3.4) is classified, not implemented. |
| **22/23 (absences/packages)** | Absence correction files, package files, main guard/backstop ownership | 26/27 supply hook patches only; 22/23 stay the owners of concurrent guard edits. |

---

## 7. Atomicity, rollback, one-shot disposal, final pre-commit checks

Uniform sequence for all three corrections (copied from the delivered grade discipline, `EfGradeCorrectionStore` lines 62–119 + `GradeCorrectionPlan` lines 50–164, and the absence twin):

1. `IUnitOfWork.ExecuteAsync` → `RuleRevisionPublisher.InTransactionAsync` (nested savepoint; a caught failure leaves the outer unit usable, and `EfUnitOfWork` retains confirmed-write validation for the final commit).
2. Fresh EF read inside the transaction (never trust the pre-dialog snapshot). Compare fingerprint + identity + `UpdatedAt` (profile) / source (affiliation) / full state (assignment). Any mismatch → `BusinessRuleException` (`CONCURRENT_CHANGE`) with **no** partial save.
3. `Plan.Enter` (binds context + row + trusted DB values + request + ambient confirmation; rejects re-entrancy, digest/reason mismatch).
4. Apply the single row mutation + `context.AuditLog.Add(plan.Audit)`. `plan.RequirePendingEffectsUnchanged()` — pending entries must equal plan effects exactly (row + audit). No pre-existing pending changes allowed (`EfAbsenceCorrectionStore.RequireNoPendingChanges`, lines 162–170).
5. `await context.SaveChangesAsync(ct)` (once). `DbUpdateConcurrencyException` → `CONCURRENT_CHANGE`.
6. `await plan.RequireCompletedAsync(ct)` — re-reads persisted row + audit by key, checks every stored property against `Expected`, checks audit by `Id` + full equality, checks no unsaved changes remain, checks exact persisted scope (one row, one audit), then `confirmation.RequireValid()` (final session check: actor, cycle, `CorrectionStamp`, `YearReopen`, capability, not closed/cancelled).
7. `ConfirmedCorrection` is one-shot (`ExecuteAsync` disposes + clears `Ambient`; re-execution throws, lines 133–156). `PendingCorrection` is also one-shot (`Confirm` disposes, lines 73–87; `Dispose` marks consumed). Any cancellation, destination switch (via `ActiveYearChanged` → `CorrectionStamp` drift), logout, role loss, or second request invalidates both.

---

## 8. Production DI hooks / files (what 26/27 will create — parent merges shared hooks)

**New files (26):**

- `dotnet/src/Pencil2.Application/Profile/ProfileCorrection.cs` — `ProfileCorrectionRequest/Snapshot`, `IProfileCorrectionStore`, static `Operation`/`For`/`Fingerprint`/`Validate`.
- `dotnet/src/Pencil2.Infrastructure/Repositories/EfProfileCorrectionStore.cs` — `IUnitOfWork` + `AmbientDbScope`, single-save correction (mirrors `EfGradeCorrectionStore`).
- `dotnet/src/Pencil2.Infrastructure/Data/ProfileCorrectionPlan.cs` — trusted exact effect + persisted completion + pre-save pending check (mirrors `GradeCorrectionPlan`/`AbsenceCorrectionPlan`).
- `dotnet/src/Pencil2.App/StudentProfile/StudentProfileViewModel.Correction.cs` + `ProfileTabCorrectionEditorViewModel.cs` — `CanCorrectTab`, `BeginTabCorrectionCommand`, `CorrectTabCommand`, editor context + `ConfirmAsync`, cancellation/disposal (mirrors `GradesSheetsViewModel.Correction.cs` lines 1–210).
- `dotnet/src/Pencil2.App/Services/ProfileCorrectionComposition.cs` — `AddProfileCorrections()` (mirrors `GradeCorrectionComposition.cs`).

**New files (27):**

- `dotnet/src/Pencil2.Application/Teachers/AffiliationCorrection.cs` — request/snapshot/proposal, `IAffiliationCorrectionStore`, `Operation/For/Fingerprint` (includes `AssignmentCorrection.cs` in the same folder).
- `dotnet/src/Pencil2.Application/Teachers/AssignmentCorrection.cs` — request/snapshot/proposal, `IAssignmentCorrectionStore`, `Operation/For/Fingerprint` (source/target cycle binding).
- `dotnet/src/Pencil2.Infrastructure/Repositories/EfAffiliationCorrectionStore.cs` + `EfAssignmentCorrectionStore.cs`
- `dotnet/src/Pencil2.Infrastructure/Data/AffiliationCorrectionPlan.cs` + `AssignmentCorrectionPlan.cs`
- `dotnet/src/Pencil2.App/Teachers/TeacherDetailViewModel.Correction.cs` + `TeachersViewModel.Correction.cs` (`TeacherAffiliationCorrectionEditorViewModel`, `TeacherAssignmentCorrectionEditorViewModel` shared by both surfaces)
- `dotnet/src/Pencil2.App/Services/TeacherRelationshipCorrectionComposition.cs` — `AddTeacherRelationshipCorrections()` (additive; does not replace `AddTeacherCorrections`).

**Modified files (additive only, no whole-file rewrites):**

- `ProfileService.cs` — optional ctor params + `GetTabCorrectionSnapshotAsync` + `CorrectHistoricalTabAsync` + `SupportsHistoricalCorrection`.
- `AffiliationService.cs` / `AssignmentReview.cs` — optional ctor params + snapshot/correct methods + `SupportsHistoricalCorrection`.
- `ServiceCollectionExtensions.cs` (`Infrastructure/Data/ServiceCollectionExtensions.cs`) — 3 store registrations (`IProfileCorrectionStore`, `IAffiliationCorrectionStore`, `IAssignmentCorrectionStore`), mirroring lines 75/87 for grade/absence.
- `AppHostFactory.cs` — `services.AddProfileCorrections(); services.AddTeacherRelationshipCorrections();` after `AddGradeCorrections()` (line 166), mirroring lines 165–166.
- `AcademicWriteGuard.cs`, `ClosedYearBackstop.cs`, `AuditSaveChangesInterceptor.cs` — hook hunks in §6 supplied to parent as a patch (like `validation/23-guard-hooks.patch`). No direct edit by 26/27 implementers while 22/23 own those files.
- Views: `StudentProfileView.xaml`, `TeacherDetailView.xaml`, `TeachersView.xaml` — correction buttons + editor bindings only; no 20/09 view logic is moved.

**No schema/migration/snapshot change.** No new dependency. No live-database change.

---

## 9. Classification of every remaining inventory operation (evidence)

Each row cites the production write entry, its year/cycle authority, and its disposition for full 01/05 acceptance. “Intentional refusal” means the closed-year backstop already behaves correctly and no genuine bounded factual correction is needed; “separate-required” means a concrete single-row fact needs its own adapter (not implemented here); “unavailable” means no production persistence exists.

| # | Operation (source) | Disposition |
|---|---|---|
| 1–2 | `StudentCommandService.CreateAsync/UpdateAsync` (`StudentCommands.cs:45,173`) | Create: current-year only, intentional. Update: **delivered** via `CorrectHistoricalStudentAsync` (ticket07). No new work. |
| 3–6 | `DeleteAsync`, `DeleteByYearAsync`, `BulkUpsertAsync`, `UpdateStatusBulkAsync` (bulk/clear) | **Intentional refusal** for history. No single-row correction needed (student identity already correctable via #2). |
| 7 | `AddMovementAsync` (`StudentCommands.cs:340` — inserts `StudentMovement` + side-effect `Student.Section`/`Status` in one unit) | **Separate-required (not in 26/27).** A wrong historical movement date/type/section is a genuine single-fact error, but it owns two rows (movement + student side-effect) with different effects than the delivered student correction. Needs its own adapter; do not shoehorn into `student.update`. |
| 8 | `SetDocumentStatusAsync` (`StudentCommands.cs:400` — single `StudentFile` cell) | **Separate-required (minor).** A wrong filing checklist cell is a genuine single-cell fact, but there is no viewer surface demand in the current scope. Classified, not implemented; no silent waiver. |
| 9–10 | `ProfileTabService.SaveTabAsync` / `SaveRiskSnapshotAsync` (`ProfileService.cs:199,225`) | **Ticket26** for the tab (single-row correction). Risk snapshot: **intentional no-write** for single-tab correction (see §1.5); a historical risk recompute would be a separate operation if ever needed. |
| 11–13 | `TeacherService.Add/Update/Delete` (`TeacherService.cs:147,172,207`) | Add: current-year only. Update: **delivered** (`teacher.update`, ticket09). Delete: **intentional refusal** (no historical teacher deletion). |
| 14–15 | `AffiliationService.AddManualAsync / RemoveManualAsync` (`AffiliationService.cs:82,122`) | **Ticket27(a).** Bounded manual-row create/update/delete; ministry refused. `ApplyMinistryImportAsync` stays refused for history (ministry import is not a correction). |
| 16 | `AssignmentReviewService.ReviewAsync` (`AssignmentReview.cs:145`) | **Ticket27(b).** Single-row decision (+ optional move) with source/target cycle binding. |
| 17 | `ResolveGradesAsync` (`AssignmentReview.cs:250` — bulk group resolve + suggestion inserts) | **Separate-required (grade-identity), not in 27.** See §3.4. 27 refuses it. |
| 18–20 | `GradeService.Save/SaveMany/Delete`, `ReassignTeacherAsync` (`GradeStore.cs:206,246,281`) | Save: ordinary save stays refused; scalar correction **delivered** (`grade.update`). Delete: refused (scalar fix preferred). `ReassignTeacherAsync` (bulk redistribution participant): refused for history; single-row teacher-identity fix is the §3.4 separate need, not bulk reassignment. |
| 21–22 | `GradesCommitter` / `GradeImportUndoService` (bulk import/undo) | **Intentional refusal.** No correction route; 21’s notes: batch undo would rewrite import history. |
| 23 | `AbsenceService.SaveDailyAbsencesAsync` (`AbsenceService.cs:228`) | **Ticket22 (active).** Single-student/day + monthly delta effect; ordinary class-grid save stays refused. |
| 24–25 | `ImportMonthlyAsync`, `DeleteById/DeleteByYear` (bulk monthly / deletes) | **Intentional refusal.** Single-day correction (22) covers the genuine fact; bulk monthly import/deletes stay blocked. |
| 26 | `CorrespondenceService.SaveAsync` (`CorrespondenceService.cs:61` — inserts `CorrespondenceLetter` via `IUnitOfWork`, owner-bound) | **Intentional refusal as configured.** There is no edit/update seam (insert-only + `MarkPrintedAsync`). A genuine single-letter correction need would require first deciding whether printed letters are mutable — no evidence supports it. No adapter proposed. |
| 27–29 | `StaffAttendanceService.Save/Update`, `CompensationService.SaveSession`, `TagNoteService.Save/Update` (session-year writes; `StaffAttendanceService.cs:79` uses `RequireSchoolYearAsync` from `ISchoolYearProvider`; `TagNoteService.cs:41,57` likewise) | **Intentional refusal for this scope.** These are operational session logs (attendance ranges, compensation seeds, @mention note groups), not academic facts. No single-row historical correction is requested by the spec scope; forgiving them requires a separate scope decision, not a hidden adapter. |
| 30–31 | `TimetableSaveService.SaveAsync`, `FetTimetableCommitter` (document writes, `TimetableSaveService.cs:51` + `EnsureWritableAsync`) | **Intentional refusal** for historical wholesale redesign. Historical *mapping* correction (tickets15/18) is the bounded exception; manual redesign stays blocked. |
| 32 | `FetTeacherMappingService` / `FetSectionMappingService` (`FetMappingCorrection.cs`) | **Ticket18 (repair in flight).** Honoured as in-flight; 26/27 do not touch it. |
| 33 | 6 rule edit/reset (`EfReferenceDataService.Correction.cs`) | **Delivered** (ticket11). |
| 34 | `EfRulePackageService.PublishAsync` (`EfRulePackageService.cs:75` — hard `year != current` throw) | **Ticket23 (active).** 26/27 do not touch it. |
| 35 | `StartupCoordinator.EnsureYearRulesAsync` (skips history) | **Intentional no-op.** Browsing history never seeds rules. |
| 36–38 | Calendar close/reopen/date (`SchoolCalendarService`) | Metadata, allowlisted. Not academic correction. |
| 39 | `StageTransitionService.Apply` (`OrientationService.cs:386`, `UnavailablePort`, `AppComposition.cs:248`) | **Unavailable inherited limit.** Not a correction, not a rollover authorization. |
| 40 | `EfCalculationIssuanceStore.SaveAsync` (ticket17/20) | Append-only issuance evidence (ticket20). Bypasses the academic backstop by design; publishing a correction does not rewrite prior issuance. |

Other inventory entries not in §9’s 40: `OrientationService` bulk upsert / clear / delete (`OrientationService.cs:257,264,270`) are bulk operations with an `IOrientationRepository` that has **no production EF adapter** (no registration in `ServiceCollectionExtensions.cs`; `AppComposition.cs` line 247 registers `IOrientationRepository` as unavailable). They are **unavailable**, not refused-by-policy, and gain no historical correction here. A genuine single orientation-record correction would require first building the orientation persistence — outside this scope and explicitly not invented.

**Net genuine remaining needs outside 26/27:** student movement (1), student-file cell (minor), and single grade-row teacher identity (§3.4). Each is concrete, single-row, and evidence-backed; none is relabelled as “future work” without a name, and none is implemented in 26/27. No speculative engine covers them.

---

## 10. Bounded implementation split (what to build, in what order)

### Ticket26 — Historical single-tab profile correction

**Scope (closed):** `Application/Profile/ProfileCorrection.cs` + `ProfileTabService` correction methods + `EfProfileCorrectionStore` + `ProfileCorrectionPlan` + `StudentProfileViewModel.Correction.cs` + editor VM + `ProfileCorrectionComposition` + guard/backstop/interceptor hook hunks (parent-merged) + `StudentProfileView.xaml` correction button binding. No schema change. No issuance file. No risk-snapshot write. One tab, one student, one prior year per correction.

**Acceptance tests (PROPOSED NOT RUN — implementer must run with the parent’s build ownership):**

- Guarded migrated SQLite (temp encrypted, real snapshot accessor + fixed clock, like `GradeCorrectionIntegrationTests`): open-year correction succeeds; closed-year correction succeeds via the same plan (calendar closed does not block a confirmed effect); ordinary historical save without correction refuses (`NON_CURRENT_SCHOOL_YEAR` / `YEAR_CLOSED`); future year refuses; viewer/`YearReopen`-less actor refuses; wrong cycle refuses.
- Fingerprint staleness: forged `OriginalValues`, missing row replaced mid-dialog, pre/post-context change (student/year/cycle), stale `UpdatedAt`, `NO_CHANGES` (proposed == old sanitized), extra effect (second tab / risk snapshot / unrelated row), missing/extra audit, audit-failure rollback (both directions), duplicate/replayed confirmation, session drift after confirm and before commit (final `RequireValid`), nested-savepoint rollback reuse.
- Audit minimization: assert persisted `BeforeJson`/`AfterJson` contain only `{operation, schoolYear, cycleCode, studentCode, tabKey, updatedAt, stateHash, sanitizedJsonHash}` and **no** `data_json` content, key values, or note text. Assert health/social/economic/guidance raw graphs never appear in any audit row.
- Real VM/UI: `StudentProfileViewModel` correction via the actual `ConfirmAsync` seam — success reloads the corrected tab, cancel/blank-reason/destination-switch/logout/disposal writes nothing, invalid-tab block preserved, dirty/conflict semantics preserved, `CanWriteProfile` false does not enable ordinary save, preview/print browse/print still works read-only.
- Production registration: `AddProfileCorrections()` resolves `IProfileCorrectionStore` through `AppHostFactory.ConfigureServices` with a temp `DbPath`.

**Test commands (PROPOSED NOT RUN — do not claim passes):**

```powershell
dotnet build dotnet/Pencil2.sln -c Release -m:1 -warnaserror
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj -c Release --no-build --filter 'FullyQualifiedName~ProfileCorrection'
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj -c Release --no-build --filter 'FullyQualifiedName~StudentProfile'
dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj -c Release --no-build --filter 'FullyQualifiedName~Profile'
```

### Ticket27 — Historical teacher relationship corrections

**Scope (closed):** `Application/Teachers/AffiliationCorrection.cs` + `AssignmentCorrection.cs` + `AffiliationService`/`AssignmentReviewService` correction methods + `EfAffiliationCorrectionStore`/`EfAssignmentCorrectionStore` + `AffiliationCorrectionPlan`/`AssignmentCorrectionPlan` + `TeacherDetailViewModel.Correction.cs`/`TeachersViewModel.Correction.cs` + shared editors + `TeacherRelationshipCorrectionComposition` + guard/backstop/interceptor hook hunks (parent-merged) + `TeacherDetailView.xaml`/`TeachersView.xaml` correction bindings. No schema change. No `TeacherEditorViewModel` (09) edit. No `ResolveGradesAsync` invocation. One affiliation row **or** one assignment row per correction.

**Acceptance tests (PROPOSED NOT RUN):**

- Guarded migrated SQLite: affiliation missing→manual created, manual note/active updated, manual deleted, each with exact audit; ministry overwrite/delete refused (`AFFILIATION_NOT_MANUAL`); institution-cycle refusal; teacher-year mismatch refusal; stale fingerprint refusal. Assignment confirmed/rejected/review_required (incl. move to a different cycle for a manager) succeed; stale fingerprint/identity/provenance refusal; `DecisionSource` role-derived (admin vs principal); `IsActive` derivation; `DecidedAt` ISO check; extra effects (second row, grade row) refused; audit rollback; final session drift refused; cross-cycle manager allowed only with source/target warning.
- `ResolveGradesAsync` is never called by the correction path (assert no `GradeRecord` teacher columns change after an assignment correction).
- Real VM/UI: detail drawer affiliation correction (incl. local ministry notice preserved), list-page affiliation correction, drawer assignment correction (incl. manager-only gate for non-managers). Cancel/blank-reason/destination-switch/disposal writes nothing.
- Production registration: `AddTeacherRelationshipCorrections()` resolves all three stores via `AppHostFactory`.

**Test commands (PROPOSED NOT RUN — do not claim passes):**

```powershell
dotnet build dotnet/Pencil2.sln -c Release -m:1 -warnaserror
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj -c Release --no-build --filter 'FullyQualifiedName~AffiliationCorrection|FullyQualifiedName~AssignmentCorrection'
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj -c Release --no-build --filter 'FullyQualifiedName~Teachers|FullyQualifiedName~TeacherDetail'
dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj -c Release --no-build --filter 'FullyQualifiedName~Affiliation|FullyQualifiedName~AssignmentReview'
```

### Ordering

26 and 27 are **independent** (disjoint Application/Infrastructure/App files, disjoint operations). Either may land first. Both depend only on the parent-merged hook patch (§6). Neither depends on 22/23 completing, but guard-merge order is owned by the parent (22/23 stay owners of concurrent guard edits). No implementation starts until Sol review accepts the operation names, `EntityId` formats, and cycle-binding semantics above.

---

## 11. Real ambiguities (grounded — none invented)

1. **Profile unique index vs cycle.** The unique filter is `(StudentCode, TabKey, SchoolYear)` without cycle. A code that historically moved cycles could have its tab row pinned to the earlier cycle. Ticket26 treats the row as single-cycle (repository already does) and refuses cross-cycle corrections as `ForeignCycle`. No ambiguity remains for implementation.
2. **Affiliation `Reason` on manual rows.** The ordinary manual path leaves `Reason` null (only `Note` is set). Whether a manual-row update should preserve `Reason` or clear it is unspecified. Ticket27 preserves it (never written) unless the proposal explicitly carries it; the fingerprint covers it. No behaviour change.
3. **Assignment source/target cycle for managers.** `Operation.CycleCode` must equal the session cycle, but managers legitimately act across cycles. Ticket27 documents the divergence explicitly rather than pretending the row cycle equals the session cycle. Implementation must keep the session-cycle binding **and** the `CycleAccess` source/target checks; neither alone is sufficient.
4. **No test-pass claim.** Every test command above is a proposal. This report asserts no build, test, or acceptance result.

---

## 12. Artifact list (this investigation)

- `.scratch/academic-policy/validation/24-historical-maintenance-scope.md` (this report; source evidence, call chains, field/effect matrix, audit minimization, implementation split).
- `.scratch/academic-policy/issues/26-historical-profile-tab-correction.md` (draft, `Status: needs-triage`, pending Sol review).
- `.scratch/academic-policy/issues/27-historical-teacher-relationship-corrections.md` (draft, `Status: needs-triage`, pending Sol review).
- `.scratch/academic-policy/issues/24-other-historical-maintenance.md` (Delivery + Comments appended; `Status` stays `needs-triage`).

**Remaining limits:** No code, test, schema, guard, or composition file was changed. The inventory classification (§9) is a scoped reading of current production source, not a complete 01/05 acceptance record. The three hook hunks (§6) require parent merge. The three separate-required needs (student movement, student-file cell, single grade-row teacher identity) have no adapter after this dispatch. Final triage, implementation dispatch, validation, and acceptance remain with the parent. Parent owns subsequent triage, implementation dispatch, validation and final acceptance.
