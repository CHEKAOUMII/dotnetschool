# تدبير الحصص — rebuild specification

Status: approved-for-planning
Date: 2026-11-02
Target: existing .NET WPF application in this repository
Approval: Q1–Q4 answered individually; Q5–Q10 accepted by “yes to all”.
Implementation has not started. This specification describes required future behavior.

## 1. Outcome and boundaries

Rebuild the workflows of the legacy `timetable.html` and
`timetable-redistribution.html` using the current application's Arabic RTL
components, navigation, permissions, import center, and database.

Ship two sidebar destinations under **تدبير الحصص**:

1. **الشبكات الزمنية**: one page with exactly three tabs, in this order:
   **جدول الأساتذة**, **جدول التلاميذ**, **جدول القاعات**.
2. **إعادة توزيع الأقسام**: a separate page, headed **إعادة توزيع أقسام المادة**.

The teacher tab edits lessons; student/class and room tabs are read-only
projections of the same live draft. Redistribution edits that same draft.
The weekly grid covers Monday–Saturday, morning and afternoon, four periods
per half-day; retain the existing 08:30–12:30 / 14:30–18:30 labels.

Scope includes import entry, viewing, search, editing, moving, deletion,
multi-select Clear, Undo/Redo, change review, redistribution, optional grade
teacher reassignment, XML/change-report exports, and printing.

Automatic timetable generation, old-database migration, effective-date or
term-specific timetable versions, batch printing of every teacher/class/room,
JSON change-log replay, and a new general room-management module are outside
this release. Existing supported imports remain available.

## 2. Approved decisions

| Decision | Agreed behavior |
| --- | --- |
| Q1 | Preserve the legacy workflows, use the current UI, fix confirmed bugs and unfinished actions. |
| Q2 | All three tabs share a draft; explicit Save; guard leaving/import replacement; one active timetable per school year and cycle. |
| Q3 | One validation path for editing, moves and redistribution; block teacher/class/group double bookings across applicable cycles; rooms warn unless strict checking is enabled; expose existing conflicts for repair. |
| Q4 | Existing FET import is sufficient; no migration of manually edited old-project timetables. |
| Q5 | Redistribution shares the draft, projections, Undo/Redo and save boundary. |
| Q6 | Configurable school rules; default maximum seven occupied periods per class/group/day is blocking; internal half-day gaps warn. |
| Q7 | Whole-week class + subject redistribution, with separate subgroup assignments where groups exist; keep times and rooms; support valid simultaneous swaps. |
| Q8 | Grade synchronization is off by default, requires explicit affected-semester selection and review, and commits atomically with the timetable. |
| Q9 | Teacher timetable XML export and CSV/JSON change reports; JSON replay deferred. |
| Q10 | A4 landscape printing of the selected teacher/class/room and every filtered redistribution result, using the active school year. |

Implementation recommendations below make these decisions concrete; proposed
service names and added fields are design proposals, not existing APIs.

## 3. Existing implementation to reuse

- WPF/MVVM and current PageScaffold, StateView, stat cards, fields, dialogs,
  typography, button styles, localization and themes.
- `ITimetableDataStore` and `TimetableDataRow`: JSON document keyed by
  school year + cycle. The current write overwrites the document and needs
  stronger save semantics for the editor.
- Import Center FET reading, review, teacher/subject matching, and destination
  selection. Supported inputs include Teachers_Timetable XML, solved FET
  projects, and supported project/activities companion workflows.
- Version-3 timetable teacher/subject metadata, unresolved references and
  source provenance.
- `TimetableSlots`, useful move/gap helpers and existing identity resolvers,
  after checking their assumptions against this spec.
- `IUnitOfWork` / `EfUnitOfWork`, existing actor/cycle authorization,
  academic write guards and audit infrastructure.
- `PageViewModel`, dirty-page navigation contracts and session destination
  switching.
- `JsonStaffTimetableReader` and existing staff consumers must continue
  reading saved timetables. Daily absences also reference the current
  `ITimetableQuery` read seam; preserve or migrate that caller.

The existing timetable screen is a read-only placeholder and its query port is
unavailable in composition. There is no reusable weekly WPF timetable grid,
complete scheduling validator, redistribution service or timetable exporter.
Use a dedicated timetable print adapter rather than depend on the unfinished
general report renderer. See [source audit](source-audit.md).

## 4. Document, identity and compatibility contract

### 4.1 Canonical lessons

Introduce a typed application-level document and codec. Keep the saved
teacher/day/period/slot projection compatible with current staff readers.

A lesson needs stable internal identity, teacher identity, subject identity
plus original label, class/group resources plus original students label,
room identity/label, day, half-day, start period, duration and source metadata.
Retain FET activity IDs/tags when the input carries them. New manual activities
receive internal IDs; internal IDs must not masquerade as original FET IDs.

Normalize all supported legacy/global slot keys into half-day H1–H4 internally.
Reject unsupported positions visibly; never clamp a multi-period lesson at H4.
No lesson may cross midday or continue into another day.

Keep canonical teacher IDs distinct from source keys/display names. Use
confirmed IDs and aliases for shared-resource matching; partial-name matching
alone is insufficient evidence that two teachers are the same person.
Unresolved imports remain labeled and reviewable. Never display storage keys
such as `dbteacher:123` as the teacher's name when canonical metadata exists.

Class identity includes school year and cycle. A whole-class session occupies
every subgroup; G1 and G2 can run in parallel when their student sets are
disjoint. Repeated class labels in different cycles are not automatically the
same class. Teacher and room resources can be shared across cycles of the
same school/year. Normalize room strings conservatively and retain originals.

Where source activity identity proves that several teacher/group records
represent one joint activity, preserve that relationship; do not report the
same activity as colliding with itself. Never infer joint activities merely
because adjacent cells have equal labels. Ambiguous grouping is visible.

### 4.2 Read/write evolution

- Read the stored formats already supported by the current import/staff paths.
- Define a documented next document version for added identity/span metadata;
  preserve the existing timetable projection and teacher/subject metadata.
- Preserve unknown JSON fields on ordinary edits, moves and redistribution.
- Normalize old files without inventing source activity identity or losing data.
- For old adjacent slots with no activity identity, visual merging is allowed
  only for equal teacher/subject/students/room, with no implication that they
  form an indivisible activity. Make the editable span explicit.
- Known activity spans move/edit as a complete unit. Multi-select Clear
  includes all periods of any selected indivisible activity and previews the
  affected lessons.
- Maintain slot multiplicity: distinct simultaneous group lessons cannot be
  collapsed into a single teacher-slot map entry. Assigning both to one teacher
  is a conflict, not permission to overwrite one.
- Keep FET source provenance as source history and record subsequent manual
  changes separately. Re-saving must retain unresolved subject mappings.
- Add backward-compatibility tests through both staff and daily-absence readers.

## 5. Shared workspace and lifecycle

Use a session-scoped workspace for the active school year/cycle. It owns the
saved baseline/revision, live draft, projections, selected resources, pending
operations, validation results, grade-sync intentions and in-session history.

1. Load saved data, reference catalogs, applicable policy and other-cycle
   teacher/room occupancy.
2. Each editor command proposes one change set. Validate the entire candidate
   result before mutating the draft.
3. Apply an accepted change set once, create one Undo unit and refresh every
   projection/counter immediately.
4. Show changes grouped by operation, resource and affected periods.
5. Save reviews the entire draft, including redistributions and any requested
   grade synchronization. It does not save only the visible tab or filter.
6. Success establishes a new baseline/revision and an Undo checkpoint; retain
   the session's committed change-report entries.
7. Failure retains the exact draft and pending work. Retry is possible.
8. Cancel changes restores the last confirmed baseline across both pages.
   Turning off edit mode must never silently save or discard changes.

Changing tabs or moving between timetable and redistribution retains the shared
draft without prompting. Leaving this workspace, closing, changing year/cycle,
signing out, or replacing imported data invokes Save / Discard / Stay.
A failed/cancelled Save leaves the destination unchanged. Switching the selected
teacher remains safe during editing; commands bind stable selected identities,
not a stale “current teacher” variable.

Undo/Redo operate on unsaved operations and include add/edit/delete, complete
moves, bulk Clear and redistribution batches. New edits invalidate Redo.
After a successful Save, reverting saved database changes requires a new edit;
Undo must not secretly reverse committed grade updates.

Drafts are memory-resident for this release. Durable audit is not a timetable
version browser or crash-recovery draft store.

## 6. Validation and policy

Use one application validation pipeline for preview, manual edits, moves,
redistribution and final save. Import uses the same normalized identity/slot
rules, while preserving its existing review/rejection contract.

| Rule | Required result |
| --- | --- |
| Teacher overlap | Block overlapping distinct activities, including the same teacher's other lesson and matching teacher identities in other active cycles. |
| Class/group overlap | Block overlapping student resources; whole class overlaps each subgroup; separate disjoint subgroups may overlap. |
| Room overlap | Warning by default; blocking when strict room checking is enabled; include other-cycle occupancy. |
| Duration/bounds | Block overflow, midday crossing, truncated moves and partial corruption of activity spans. |
| Maximum daily workload | Default 7 occupied periods per effective class/group; configurable; count edits/deletions from the candidate state, not “old count + 1”. |
| Internal gaps | Default warning; configurable severity; evaluate affected source and destination half-days; leading/trailing free time and midday break are allowed. |
| Duplicate subject/day | Informative warning, never an unexplained hard block. |
| Required/reference values | Require subject and student resource, preserve source labels, surface unresolved/ambiguous identities. |

The daily-period maximum and gap severity are school policy scoped by
school year/cycle; edit them through the existing rule-edit authorization.
Room strictness is an explicit editing/checking preference carried through
preview and save. Validation severity must not depend on the active tab or
redistribution filter.

Existing conflicts in an imported/stored baseline remain visible. Permit
repairs and unrelated changes when they introduce no new or worsened blocking
violations; do not force a school to repair its entire imported timetable in
one edit. Do not treat newly discovered concurrent changes as grandfathered
baseline violations. Missing/unreadable other-cycle schedules or unresolved
shared identities must produce an explicit incomplete-check result; operations
requiring an unprovable availability claim cannot silently report “conflict free”.

Conflict feedback identifies teacher/class/room, day/time, cycle and conflicting
lesson, with a way to navigate to it when access permits. Rejected operations
leave both the draft and Undo stack unchanged.

## 7. Teacher tab

- Summary: teacher/subject/class counts, import/source status and unresolved
  mapping/conflict indicators.
- Filter teachers by subject; select a teacher; search teachers/classes/subjects;
  class search selects the matching class in the student tab.
- Weekly cells show subject, students/group and room; full content remains
  accessible for long labels and dense cells.
- Edit mode: add/edit dialog, delete, click-to-move, drag/drop, multi-cell
  selection and Clear, Save, Cancel, Undo, Redo, changes and history.
- Subject/class choices reuse mapped reference data and imported labels;
  unresolved source values remain distinguishable. Rooms use imported strings,
  with validated text entry for a new label; no new room-catalog module.
- Occupied destinations never get overwritten. Preview source and target,
  validate the full duration, then apply as one operation.
- Move keyboard/click alternative offers the same functionality as drag/drop.
- Ctrl+P prints the active tab; Ctrl+E enters/leaves edit mode safely;
  Ctrl+Z / Ctrl+Y undo/redo; Ctrl+K or / focuses search;
  Escape exits the current transient action; ? exposes shortcut help.
  Shortcuts must not hijack text-entry Undo or normal text fields.
- Selection styling, focus and status distinguish selected, moved, warned,
  blocked and unsaved lessons using text/icons as well as color.

## 8. Student and room tabs

Student tab: level -> class selection, subgroup split cells, summary of
occupied timetable periods, distinct teachers/subjects/rooms, and subject-to-
teacher detail. Whole-class and subgroup labels must remain legible.

Room tab: room selection, weekly occupancy, teachers/subjects and utilization.
Show conflicting bookings as stacked entries with conflict status.
Utilization is unique occupied slots / available displayed slots (48 for the
fixed complete week), not the sum of overlapping bookings. Distinguish this
from the number of scheduled lesson entries.

Both tabs use canonical display names and the live draft. Summary “period”
counts use unique occupied slots for the selected resource; parallel-group
lesson counts can be separately labeled, never called extra hours by accident.
Neither tab exposes direct lesson-edit controls.

## 9. Redistribution page

- Filters: level, subject, current teacher; explicit search; paginate 20 rows.
- Counters: filtered assignments, scheduled periods and pending changes, with
  clear distinction between unique periods and parallel lesson entries.
- Default unit: complete week for a class + subject. Grouped classes expose
  independently assignable subgroup rows; distinguish whole-class lessons.
  Display existing teacher(s), eligible new teachers, weekly periods,
  time chips and pending/validation status.
- Candidate teachers come from current-year database identities. Subject
  eligibility is derived consistently from current reference/assignment data,
  independently of display filters. Keep the legacy alternative-specialty
  choice available in a visibly labeled group; warn on mismatch.
- Queue target-teacher choices, preview the full resulting batch, remove all
  affected original assignments conceptually before validating targets, then
  apply the accepted batch once. This supports legitimate simultaneous swaps.
- Never change subject, students/group, room, activity identity, duration,
  metadata, or weekly placement as a side effect of teacher reassignment.
- Include target-teacher conflicts in other cycles. Keep invalid selections
  visible with reasons; do not partially apply a failed batch.
- “Reset selections” clears un-applied row selections only. Applied draft
  batches are reversed by Undo, or by the shared Cancel changes action.
- Save reviews all pending workspace changes. Filter/page changes do not hide
  or discard pending assignments. Printing covers all filtered rows.

## 10. Optional grade synchronization

Default off. Before applying it, review class/group, canonical subject,
old/new teacher, selected semester(s), matching record count and exclusions.
Require timetable write access, redistribution page access and existing grade
write authorization, including applicable year/term locks.

Match only the active school year/cycle, exact section identity, canonical
subject/assessment resolution, selected semesters and explicit old assignment.
Update teacher identity/resolution metadata only. Never rewrite marks,
grade absence values, student identity or unselected records.

Grade rows do not provide an automatic subgroup-membership model. For subgroup
changes or multi-teacher classes, synchronize only an exactly attributable
student/old-teacher subset. If that subset cannot be proved from existing data,
disable grade sync for that assignment with a clear reason; timetable-only
redistribution remains available. Never broaden a subgroup request to a whole
class to make the update succeed.

Preview is not authority to update subsequently changed rows. Re-check the
target set and expected teacher identities inside the save transaction; if it
differs, keep the draft and require renewed review.
Save timetable, requested teacher-field updates and audit in one transaction.
Any validation/write/audit failure rolls everything back. Historical
attendance, lost sessions, compensation and archived report artifacts remain
unchanged. Reports reading live grade teacher fields naturally reflect the
explicitly approved reassignment.

## 11. Safe persistence, authorization and import

Add an integer concurrency revision using an additive database migration,
paired with a non-reused document generation identity. Compare both on updates;
deleting/recreating a destination must not make an old draft appear current.
The active document revision and applicable other-cycle occupancy must be
re-read/validated inside the transaction. A stale draft cannot overwrite an
intervening import, mapping resolution, policy change or editor save.
Policy changes must also invalidate the validation baseline.

All timetable-mutating paths must participate: editor, redistribution, FET
commit, mapping services and any supported replacement/deletion path. Review
call sites rather than add editor-only concurrency. Keep authorized startup/
database migration behavior intact and test it separately.

Introduce a timetable write capability; mirror legacy non-viewer staff write
access within the main timetable page, with admin/developer behavior preserved.
Keep redistribution restricted by the current principal/supervisor/admin-
assistant page policy, including current authorization overrides. Enforce
writes at the application service, bind cycle from the actor, and require the
academic year to be writable. Grade synchronization additionally requires
grade capability/term permissions; a user may redistribute without that option.

Save success is emitted only after actual transaction commit. Stale state
offers review/reload or retain-draft/cancel; there is no silent force overwrite.
Audit contains actor, destination, operation/changed-lesson summary, revisions
and grade reassignment counts; do not place entire grade sheets in logs.

The timetable Import action navigates to the existing Import Center FET flow.
Use the dirty-workspace guard before leaving/replacement. Retain current
teacher/subject mapping, warnings, cycle filtering and school-code review.
D5/D6 remain authoritative: explicitly confirmed replacement affects only the
chosen school year/cycle; do not retain obsolete teachers missing from the new
file under a misleading “replace” label. Reload workspace and downstream saved-
data caches only after successful import/mapping commit.

## 12. Printing and exports

Printing:
- A dedicated WPF document/preview service for selected teacher, selected class,
  selected room and all filtered redistribution rows.
- A4 landscape, RTL, active school/year/cycle, resource/filter heading,
  readable density, repeating headings and complete pagination.
- Print the live displayed draft; preview clearly labels unsaved changes.
- No clipping of split group cells or long labels. Ctrl+P uses the active tab.
- PDF output uses the installed print-to-PDF path; do not promise a new native
  PDF-generation subsystem.

Exports:
- Teachers_Timetable XML exports every teacher in the active-cycle draft.
  Use supported day/half-day/period labels, escape all text, retain source
  activity IDs/tags when available, and include a visible unsaved-draft notice
  in the export confirmation when relevant.
- XML round-trip tests compare supported schedule semantics. Source information
  the XML format cannot express must not be represented as “lossless”.
- CSV/JSON reports include pending and session-committed changes with explicit
  state, actor, destination, source/target resource/time, timestamp and operation
  identity. JSON has a report schema version and is not an importable backup.
- CSV is UTF-8 with correct quoting and spreadsheet formula-injection handling.
  Avoid raw hidden database IDs as user-facing teacher/class names.
- Export cancellation or write failure retains the draft and reports failure.

## 13. Acceptance and release gates

1. Exactly three named tabs and the separate redistribution destination work
   through real composition/navigation, with current RTL themes and labels.
2. The same draft appears in all tabs/pages; Save, Cancel, Undo/Redo and dirty
   navigation behave consistently for every entry point.
3. Occupied teacher destinations, whole-class/group overlaps, other-cycle
   conflicts, duration overflow and group-overwrite scenarios are covered.
4. Room policy, max-seven counting and source/destination gap checks use the
   same final-state validation for editing, moving and redistribution.
5. Existing imported conflicts are visible and repairable without data loss.
6. Valid teacher swaps succeed; invalid batches change nothing.
7. Grade sync is reviewed, precisely scoped, authorized and transactional;
   injected grade or audit failure leaves timetable and grades unchanged.
8. Concurrent editor/import/mapping changes reject stale saves without losing
   the working draft; other-cycle races cannot create double bookings.
9. Stored versions/metadata round-trip and saved output remains readable by
   staff attendance, daily reports, compensation and daily-absence consumers.
10. FET import/mapping behavior and selected-year/cycle isolation remain intact.
11. Printed output includes the complete selected grid or every filtered
    redistribution row; dynamic year, Arabic text and subgroup cells render.
12. XML, CSV and JSON exports succeed for Arabic/special characters; errors and
    cancellation do not clear work.
13. Run the Windows Release build and relevant layer tests, then the solution
    checks matching CI; complete manual WPF verification before rollout.

See [implementation plan](plan.md), [source audit](source-audit.md), and the
dependency-ordered tickets linked from the plan.

