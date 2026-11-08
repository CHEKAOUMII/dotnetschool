# تدبير الحصص — implementation plan

Status: ready-for-agent
Date: 2026-11-02
Implementation in progress. Review found partial work across tickets 01–11;
see [current review](review-2026-11-03.md) and
[Terra repair/completion assignments](assignments-2026-11-03.md).

[Approved specification](spec.md) · [Source evidence and defects](source-audit.md)

## Delivery sequence

Build a working vertical slice first: compatible document -> validated save ->
shared draft -> three-tab grid. Add editor and redistribution on that foundation,
then optional grade synchronization, import integration, output and release
verification. Tests belong with each behavior; the final ticket covers scenarios
that span those boundaries.

| Order | Ticket | Depends on | Reviewable outcome |
| --- | --- | --- | --- |
| 01 | [Typed timetable document and identity](issues/01-document-and-identity.md) | — | Existing snapshots read and write without metadata loss; activity spans and group identity are explicit. |
| 02 | [Shared validation and rule policy](issues/02-validation-and-policy.md) | 01 | Final-state conflicts and configurable workload/gap rules produce consistent results. |
| 03 | [Guarded persistence and concurrency](issues/03-safe-save-and-authorization.md) | 01, 02 | Transactional revision-aware timetable save, policy storage and application authorization. |
| 04 | [Shared workspace and history](issues/04-shared-workspace.md) | 01, 02, 03 | One draft across tabs/pages with Save/Cancel/Undo/Redo and dirty guards. |
| 05 | [Three-tab WPF page and navigation](issues/05-three-tab-grid-and-navigation.md) | 04 | Real weekly grids, filters, summaries and separate redistribution registration. |
| 06 | [Teacher editor and move interactions](issues/06-teacher-editing.md) | 02, 04, 05 | Add/edit/delete, full-span moves, working multi-select Clear and shortcuts. |
| 07 | [Whole-week subgroup-aware redistribution](issues/07-redistribution.md) | 02, 04, 05 | Filtered/paged reassignment, atomic batches and valid teacher swaps. |
| 08 | [Optional transactional grade reassignment](issues/08-grade-synchronization.md) | 03, 07 | Reviewed, opt-in, precisely scoped teacher-field updates in the timetable transaction. |
| 09 | [Import/mapping and reader integration](issues/09-import-and-consumer-integration.md) | 01, 02, 03, 04 | Existing FET flow uses compatible identity/revision rules; consumers stay correct. |
| 10 | [RTL timetable and redistribution printing](issues/10-printing.md) | 05, 07 | A4 landscape previews of selected schedules and all filtered assignments. |
| 11 | [Teacher XML and change-report exports](issues/11-exports.md) | 01, 04, 06, 07 | Working XML/CSV/JSON output with metadata/character handling and error states. |
| 12 | [End-to-end validation and delivery](issues/12-release-verification.md) | 06, 08, 09, 10, 11 | Regression evidence, visual print verification and a complete feature handoff. |

These are implementation tickets, using the repository's triage labels.
`Blocked by` expresses delivery dependencies; a `ready-for-agent` ticket
does not authorize starting before its dependencies are implemented.

## Phase A — data and transaction foundation (01–03)

Establish the codec before replacing UI bindings. Keep the saved teacher/day/
period/slot projection and version-3 mapping metadata. Add stable internal
activity/span identity and class/group resources without deriving activity
identity from visual adjacency.

The validator consumes candidate final state plus other-cycle occupancy and
baseline violations. It has no WPF dependency. Capture collision identity
precisely enough that repairs can be distinguished from new violations.

The save service owns authorization, school/year/cycle binding, current-policy
validation, revision checks, the transaction and audit. Pair revision with a
non-reused document generation identity to protect delete/recreate cases.
Add the migration and conditional writes to every applicable timetable writer before
exposing editing. Re-read other-cycle teacher/room occupancy in the transaction;
do not rely on a stale screen-time occupancy cache.

Use the existing ambient unit of work. The later grade ticket joins the same
transaction; avoid a design that commits timetable first and grades afterward.

Exit check: load -> candidate change -> validate -> guarded commit -> read
through the saved-data reader, including stale-save and rollback cases.

## Phase B — live workspace and views (04–05)

The shell/session owns one active-year/cycle workspace. View models project it,
rather than keeping separate editable copies. Both destinations participate in
the same dirty guard; internal tab/page switches retain work.

Replace the placeholder free-text/read-only list with the weekly grid and real
resource selectors. Student and room grids use the draft. Wire real ports,
factories, templates, resource strings and availability checks.

Under تدبير الحصص show the two requested destinations. Existing teacher/student/
room route identifiers, where still referenced, should open the corresponding
tab through navigation aliases without creating duplicate sidebar entries or
new independent drafts. Do not repurpose the separate teachers-schedule feature
as a fourth tab.

Exit check: edit a draft through a service command, see all three projections
update, visit redistribution and return, then Save/Discard/Stay through an
external year/cycle/page switch.

## Phase C — editing and redistribution (06–08)

Build editor commands on the shared change-set API. A merged activity move,
multi-select Clear and a redistribution batch each form one Undo unit.
Preview all periods and resources before accepting a command.

Redistribution creates a complete candidate assignment set. Remove its affected
old assignments before target checks to allow swaps. Retain each subgroup/
activity identity, and reject a target teacher who would receive overlapping
distinct group lessons.

Add grade synchronization after timetable redistribution works. Preview exact
record identities and selected semesters; change teacher metadata only.
Disable ambiguous subgroup/old-teacher attribution rather than broaden the
query. Grade write/term permissions are independent from timetable-only access.

Exit check: valid swap, blocked other-cycle booking, subgroup conflict,
Undo/Redo, successful reviewed grade reassignment, and rollback on injected
grade/audit failure.

## Phase D — import, outputs and integration (09–11)

Reuse Import Center, including destination confirmation and unresolved mappings.
Preserve metadata carried by each accepted FET source; never pretend to recover
activity IDs absent from an older stored snapshot. Existing FET review/rejection
rules remain visible. Added overlap diagnostics must not silently erase rows.

Replace only the explicitly selected year/cycle, following existing D5/D6.
An active stale workspace must reload after import/mapping success, with dirty
work protected beforehand.

Printing and export use immutable snapshots captured from the live workspace.
Label unsaved state. Printing is independent of UI pagination; XML exports all
teachers. CSV/JSON change reports describe this session's pending/committed
operations and are not a general backup/restore format.

Exit check: source -> import -> manual edit -> redistribution -> save -> staff
read-back -> XML export/import semantic check -> Arabic print preview.

## Phase E — release gates (12)

Use small synthetic fixtures that combine:
- a known-duration activity, separate adjacent same-label activities, special
  characters and unresolved teacher/subject metadata;
- G1/G2 parallel sessions, a whole-class lesson and a multi-teacher activity;
- two cycles sharing a teacher/room and two distinct classes sharing a label;
- a pre-existing conflict, a valid teacher swap, and an invalid redistribution;
- grades from multiple semesters/teachers, including ambiguous subgroup scope;
- enough filtered redistribution rows to span multiple UI/printed pages.

Application tests cover final-state rules and change-set invariants.
Infrastructure tests cover migration, optimistic concurrency, atomic updates,
audit rollback, metadata round-trip and current readers. App tests cover live
projections, guards, commands and errors. Manual WPF verification covers RTL
grid placement, keyboard/mouse behavior, themes, long labels, display scaling
and actual printed pagination.

Run from `dotnet/`, matching the checked-in CI workflow:

```powershell
dotnet restore Pencil2.sln
dotnet build Pencil2.sln --no-restore -c Release
dotnet test Pencil2.sln --no-build -c Release --logger "trx;LogFileName=results.trx"
```

These are future implementation checks, not checks claimed to have run during
planning. Run focused relevant tests during each ticket; perform the complete
solution gate at release rather than repeat it unnecessarily after every edit.

## Risks and safeguards

| Risk | Required safeguard | Owner tickets |
| --- | --- | --- |
| One slot map silently loses parallel entries | Explicit activity/group identity; reject conflicting reassignment before serialization. | 01, 02, 07 |
| Inconsistent rules across editor and redistribution | One final-state validator and shared policy. | 02, 06, 07 |
| A saved import overwrites an open draft | Revision participation by every writer; retain stale draft for review. | 03, 04, 09 |
| Another cycle changes after preview | Transaction-time occupancy read and write serialization/retry handling. | 03 |
| Optional grade update changes the wrong records | Exact preview, teacher/semester scope, ambiguity exclusion and transactional recheck. | 08 |
| Existing bad imports make editing unusable | Visible baseline violations; permit non-worsening changes/repairs. | 02, 09 |
| Codec changes break attendance/compensation | Preserve projection plus integration read-back tests. | 01, 09, 12 |
| WPF grid/print clips Arabic or subgroup content | Real RTL/long-label/density/pagination checks. | 05, 10, 12 |

## Completion criteria

Every specification acceptance gate has recorded evidence; every ticket is
implemented or an explicit scope change is agreed. Update the feature spec and
ticket comments with actual decisions/findings as code lands. Keep unrelated
working-tree edits intact. Do not mark this plan implemented on the strength of
documentation, mockups or unit tests alone.


## Implementation evidence (2026-11-03)

See [delivery-2026-11-03.md](delivery-2026-11-03.md) for integrated behavior, test artifacts and open native release checks. Historical partial handoffs are superseded by the integration entries on tickets 01–11; ticket 12 remains open. The original completion criteria still apply.
