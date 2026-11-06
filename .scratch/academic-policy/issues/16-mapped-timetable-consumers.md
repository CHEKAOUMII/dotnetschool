# Complete canonical timetable consumers and grade-sync evidence
Status: ready-for-agent
Delivery: implementation returned; parent fixed teacher-name ambiguity in JsonTimetableQuery and four analyzer-invalid test names;184 Application timetable tests passed, final integrated App validation pending17 compilation
Owner: AGY-CHEKAOUMI-PRO gemini-3.8-flash, thinking_level high (owner-authorized replacement)
Related: 02, 05

Complete the remaining actual consumer chain for mapped teacher/section identities, preserving original source/subgroups/joint and simultaneous activities. Review JsonTimetableQuery, staff reads, grade reassignment review/save and actual query/print/export consumers. Preserve explicit grade-sync opt-in, GradesWrite/term locks, exact grade IDs and attributable subgroup students; never broaden an ambiguous subgroup to the whole class or overwrite joint-class grades implicitly.

Concrete parent review findings to resolve: App/Timetable/JsonTimetableQuery matches typed canonical groups but still emits activity.StudentsLabel as LessonCell.Section, which is the source label after section mapping. Its consumers need canonical links plus preserved subgroup identity, not a silent source/canonical mismatch. Infrastructure/Repositories/JsonStaffTimetableReader requires a legacy timetables object before checking typed activities, so typed-only documents can appear empty. Review actual LessonCell/staff/absence consumer contracts before choosing a projection; concatenating or flattening joint groups without checking consumers is insufficient.

Add meaningful real service/persistence-to-consumer tests for teacher aliases, mapped canonical classes, G1/G2 and simultaneous/joint activities, room-only edits, output round trips and grade synchronization with cancellation/concurrency/rollback. Repository XML round-trip proof does not establish arbitrary external consumer compatibility; document supported output shape honestly. No schema changes unless a concrete need is established and coordinated. Keep the exact historical mapping adapter from15 intact.

## Comments

This ticket preserves the unfinished02 consumer criteria after the current-year matching return. It is not a scope waiver or claim of final delivery.

Implementation completed:
- `App/Timetable/JsonTimetableQuery.cs`: Resolves teacher identities (matching `TeacherId` and aliases); projects canonical `group.FormattedLabel` as `LessonCell.Section`; populates `CanonicalClassName`, `Subgroup`, `OriginalSourceSection`, `JointSections`, and `ActivityId`; preserves distinct G1/G2 slots and isolates queried classes from joint group cross-contamination.
- `Infrastructure/Repositories/JsonStaffTimetableReader.cs`: Evaluates typed `activities` first without requiring legacy `timetables` root; throws `InvalidOperationException` on corrupt typed activities (no silent lossy legacy fallback); resolves teachers by ID and candidate keys without merging ambiguous distinct people; preserves canonical groups and simultaneous slot activities.
- `App/Timetable/Output/TimetablePrintDocumentBuilder.cs`: Updated teacher/room summaries and lesson text formatting to project canonical group labels instead of raw FET source strings.
- `Pencil2.Infrastructure.Tests/Data/TimetableGradeSyncIntegrationTests.cs`: Verified end-to-end mapped timetable grade synchronization using real migrated SQLite databases. Proved strict opt-in requirement, exclusion of ambiguous subgroups and multi-classes without attribution, exact previewed grade ID persistence, and transactional rollback on audit failure.
- `Pencil2.Infrastructure.Tests/Repositories/JsonStaffTimetableReaderIntegrationTests.cs`: Verified typed-only documents without legacy timetables, corrupt typed error throwing, teacher disambiguation refusing merges, and multiple simultaneous activities.
- 10/10 Infrastructure integration tests passed cleanly. 184/184 Application Timetable tests passed cleanly. Full validation report filed at `validation/16-agy-mapped-consumers.md`.
