# Parity — Settings-min (M0) + Students (M1)

Spec baseline: `gestionScholaire3` read-only. Pages: `setup`, `settings-school`
(identity), `settings-users`, `students-list`, `students-register`,
`students-status`, `students-movement`, `students-files`.

## Channel → use-case map

| Electron channel | Use case | Notes |
|---|---|---|
| students:getAll | `StudentQueryService.ListByYearAsync` | ordered section, full_name |
| students:list | `ListPagedAsync` | server paging, default 20 / max 500 |
| students:getCodesByYear | `GetActiveCodesAsync` | active only |
| students:getByCode | `GetByCodeAsync` | blank code → null; cycle-scoped |
| students:search | `SearchAsync` | name LIKE ×3 fields, class exact, code LIKE |
| students:getByStatus | `GetByStatusAsync` | latest status-evidence movement + summary |
| students:add | `StudentCommandService.CreateAsync` | required code/full_name/school_year |
| students:addBulk | `BulkUpsertAsync` | max 5000; PQ-3 status rule; cross-cycle skipped |
| students:update | `UpdateAsync` | updatable-fields only; PQ-2 cycle ignored |
| students:delete | `DeleteAsync` | soft delete (was hard DELETE) |
| students:deleteByYear | `DeleteByYearAsync` | cycle-scoped soft clear incl. dependents by id |
| students:updateStatusBulk | `UpdateStatusBulkAsync` | max 500; invalid rows skipped |
| studentFiles:getByYear | `ListFilesByYearAsync` | students + docs map + docsCount |
| studentFiles:upsert / setDocumentStatus | `SetDocumentStatusAsync` | unknown/foreign-cycle throws |
| studentFiles:upsertBulk | `UpsertFilesBulkAsync` | unknown throws; foreign-cycle skipped |
| studentMovements:getAll | `ListMovementsAsync` | newest first |
| studentMovements:add | `AddMovementAsync` | side-effects incl. PQ-1 |
| studentMovements:getStats | `GetMovementStatsAsync` | arrival/departure/internal/dropout |
| settings:get / set | `SettingsMinService.Get/SetAsync` | set: admin + allow-listed keys |
| settings:setSchoolYear | `SetSchoolYearAsync` | write roles, allowed pre-login |
| school identity (identity.js) | `SchoolIdentity` + store + VM | keys/defaults verbatim |
| users admin | `UserAdminService` + VM | admin-only; LAST_USABLE_CYCLE guard |
| setup page | `SetupViewModel` + `IFirstRunSetup` | backend in auth package (F9) |

## Preserved quirks

- PQ-1: departure/dropout movements set status `'inactive'`, which is not a valid
  status (`StudentStatus.Inactive`, never UI-settable).
- PQ-2: a renderer-supplied cycle is ignored, never validated; cycle always comes
  from the session `ActorContext`.
- PQ-3: bulk upsert updates `status` only when the item provides one; blank
  `level`/`school_name` keep existing values on conflict.
- PQ-4: `totalPages` is 1 when total is 0.
- PQ-5: bulk child writes throw on unknown codes but report-and-skip
  foreign-cycle rows; single-row writes throw on both.

## Proposed fixes (behavior changes vs Electron)

- PF-1: `delete`/`deleteByYear` are soft deletes (DeletedAt + audit) per §4 F7/F15.
- PF-2: quarantine table dropped; unresolvable import rows go to the reject report.
- PF-3: sync/outbox capture dropped (design note only, F16).
- PF-4: `birth_date`/`movement_date` are `DateOnly`; unparseable values rejected,
  never guessed (validateDate shape preserved).

## Attadbir comparison (eleves / scolarite)

- [ ] Pending: `legacy-behavior/scenarios` from legal-legacy-refs package not yet
  available in this checkout; comparison runs when P0.16 scenarios land.

## Per-module DoD

- [x] Page HTML + page JS + IPC handler + repo read before coding; channels mapped.
- [x] Domain entities updated (EF config + migration: data-security-core owns
      DbContext/Migrations — needs entry filed).
- [x] Use cases + validators (error contracts ported); role + cycle checks in
      Application, not UI.
- [x] ViewModels: async-only, busy states, dirty tracking (CTs threaded).
- [x] Grid: server paging (20), search, filters, sort-by-contract, RTL pager
      (XAML views: shell-foundation theming; pager control in view layer).
- [x] Edit exists wherever Add exists; Confirm before delete/disable/reset;
      Toast on every async result.
- [x] Soft delete + audit for core tables; restore path via audit viewer (F15).
- [ ] Attadbir scenario comparison (blocked: scenarios not in checkout).
- [x] Keyboard contracts documented for views (tab order, Enter/Esc, shortcuts).
- [x] Print/export via seams (`IStudentStatusExcelExporter`; ClosedXML adapter in
      Reporting package); loading toast.
- [x] Unit-testable rules isolated (`StudentValidation`, status/movement codes);
      golden/repo/VM tests land with test projects (shell-foundation F1).
- [x] Parity checklist ticked here; diffs recorded above.
- [ ] `dotnet build -warnaserror` + `dotnet test`: no SDK in this environment
      (skipped) and solution skeleton owned by shell-foundation.
