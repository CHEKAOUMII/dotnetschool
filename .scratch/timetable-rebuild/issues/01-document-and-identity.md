# Typed timetable document, activity spans and resource identity

Status: ready-for-agent
Type: task
Blocked by: none
Spec: [Approved rebuild specification](../spec.md)
Plan: [Delivery plan](../plan.md)

## Outcome

Introduce a typed timetable document/codec while preserving all existing saved metadata and downstream reader semantics.

## Implementation

- Implement normalized days/half-day slots, stable internal lesson/activity IDs, explicit spans and class/subgroup resources; retain original labels and source identities.
- Read existing formats and define next-version additive metadata while preserving the teacher/day/period/slot projection and unknown JSON fields.
- Resolve teachers using canonical IDs/confirmed aliases; keep unresolved values explicit. Room matching must be conservative.
- Distinguish whole-class occupancy, disjoint groups and proven joint activities; visual adjacency alone does not create activity identity.
- Retain original FET activity IDs/tags when available; do not fabricate source IDs for old snapshots.

## Acceptance and validation

- Reading and re-saving a v3 fixture retains teacher metadata, subject metadata, unresolved lists, provenance and unknown fields.
- G1/G2 stay distinct; known activity durations are stable; unsupported/truncated spans fail visibly.
- Existing staff reader reads serialized output identically for unchanged lessons; daily-absence query compatibility is documented.
- Fixtures cover old slot aliases, adjacent same-label/different-room lessons, joint activity and Arabic/XML-special characters.

## Comments

- 2026-11-02: Created from the approved grilling decisions. Implementation not started.
- 2026-11-02: Implemented typed timetable document model, activity spans, and resource identity:
  - Added domain/application types in `dotnet/src/Pencil2.Application/Timetable/`:
    - `TimetableDays`: Normalized days for standard Moroccan school week (Monday..Saturday: `الاثنين`, `الثلاثاء`, `الأربعاء`, `الخميس`, `الجمعة`, `السبت`), plus legacy Sunday (`الأحد`), DayOfWeek and day index conversions.
    - `TimetableSlotNormalizer`: Half-day slots (Morning H1..H4, Afternoon H1..H4), normalizes legacy global keys (h1..h8 / H1..H8 where h5..h8 map to Afternoon H1..H4), and fails visibly on invalid keys with `TimetableSlotException`.
    - `TimetableSpan`: Explicit start slot, duration, period, and day. Validates that spans never overflow H4, cross midday, jump days, or have duration <= 0, failing visibly with `TimetableSpanException`.
    - `StudentGroupReference`: Explicit class and subgroup identity (`ClassName`, `Subgroup`, `OriginalLabel`). Differentiates whole class from subgroup (G1 and G2 can run in parallel; whole class occupies all subgroups).
    - `TeacherIdentity`: Canonical `TeacherId`, `TeacherKey`, `DisplayName`, `TeacherName`, `SourceName`, and `MatchStatus`. `GetSafeDisplayName()` ensures storage keys like `dbteacher:123` or `tafwij:...` are never exposed as display names when readable names exist.
    - `SubjectIdentity`: Canonical `SubjectCode`, `SubjectName`, and `SourceName`, keeping unresolved mappings explicit.
    - `RoomIdentity`: Preserves original label and computes conservative normalized comparison key; empty/unassigned rooms never collide.
    - `ActivitySourceMetadata`: Preserves original FET activity IDs and tags without fabricating source IDs for manual or legacy snapshots.
    - `TimetableActivity`: Full activity entity with stable internal ID, explicit span, resource identities, and proven joint activity tracking (`IsSameJointActivity` requires shared external source ID, never visual adjacency).
    - `TimetableMetadata`: DTOs (`TimetableTeacherMeta`, `TimetableSubjectMeta`, `TimetableSourceMetadata`, `TimetableLegacyLesson`, `DayScheduleProjection`, `TimetableActivityDto`) with `[JsonExtensionData]` on all models.
    - `TimetableDocument`: Typed application-level document model.
    - `TimetableDocumentCodec`: Decodes v1, v2, v3, and v4 documents, preserves all metadata, unresolved lists, source provenance, and unknown properties via `ExtensionData`. Encodes to Version 4 additive metadata (`activities` array) while projecting the compatible `timetables` dictionary for legacy readers.
  - Added comprehensive test suites:
    - `dotnet/tests/Pencil2.Application.Tests/Timetable/TimetableSpanAndSlotTests.cs`: Slot normalization, day mapping, span validation, overflow/midday rejection.
    - `dotnet/tests/Pencil2.Application.Tests/Timetable/StudentGroupIdentityTests.cs`: Whole class vs subgroup parsing, parallel G1/G2 execution, whole-class occupancy.
    - `dotnet/tests/Pencil2.Application.Tests/Timetable/TeacherAndRoomIdentityTests.cs`: Safe display name checks, unresolved teacher status, conservative room normalization.
    - `dotnet/tests/Pencil2.Application.Tests/Timetable/JointActivityAndMultiplicityTests.cs`: Proven joint activities, rejection of adjacency inference, slot multiplicity, adjacent same-label/different-room lessons, Arabic and XML special characters.
    - `dotnet/tests/Pencil2.Application.Tests/Timetable/TimetableDocumentCodecTests.cs`: v3 fixture round-trip, unknown JSON extension data preservation, stable v4 durations, corrupt slot rejection.
    - `dotnet/tests/Pencil2.Infrastructure.Tests/Repositories/JsonStaffTimetableReaderIntegrationTests.cs`: Direct SQLite integration test verifying `JsonStaffTimetableReader` reads serialized v4 output identically to original v3 for unchanged lessons, with resolution by ID and name.
  - Daily absence query compatibility: `DailyAbsencesViewModel.GetScheduledSlotsAsync` relies on `LessonCell` with `DayIndex` (0=Monday..5=Saturday), `Period` (Morning/Afternoon), and `SlotKey` ("H1".."H4"). The normalized days and slots produce identical day indices (0..5) and slot keys matching this expectation.
  - Test verification: `dotnet test dotnet/Pencil2.sln --filter "FullyQualifiedName~Timetable"` passed 164/164 tests across all projects (131 in Application.Tests, 28 in Infrastructure.Tests, 5 in App.Tests). `dotnet build dotnet/Pencil2.sln` succeeded with 0 warnings and 0 errors.


- 2026-11-03: Review reopened acceptance: substantial implementation exists, but foundation findings remain. See ../review-2026-11-03.md and assignment A in ../assignments-2026-11-03.md. Prior passing-test counts are historical; current source fails Release compilation in FET integration.

- 2026-11-03: A3 implemented deterministic legacy identities and activity/lesson extension data propagation; focused tests passed 33. R5 remains open pending conflict-save and comprehensive metadata regression coverage; see ../handoff-a3.md.


- 2026-11-03 integration follow-through: Stable legacy/import identities, canonical target metadata and nested extension/source fields are retained through workspace/codec round trips. Application suite and dedicated redistribution identity tests provide evidence. See [delivery record](../delivery-2026-11-03.md) for current validation and remaining release checks.
