# Validation Report: Issue 16 - Mapped Timetable Consumers & Grade Synchronization Evidence

## 1. Executive Summary

This report documents the implementation and verification for `.scratch/academic-policy/issues/16-mapped-timetable-consumers.md` performed under provider/model `AGY-CHEKAOUMI-PRO` (`gemini-3.8-flash`, `thinking_level: high`) on Windows PowerShell checkout `D:\Projects\dotnetschool`.

The task addressed two concrete parent findings in timetable consumption, resolved unmapped FET source labels in print output, and audited and proved end-to-end grade synchronization intent construction and persistence with real temporary migrated SQLite databases.

---

## 2. Touched Files & Architectural Decisions

### Production Changes

1. **`dotnet/src/Pencil2.Application/Timetable/TimetableSlots.cs`**
   - **Change**: Extended `LessonCell` record with additive optional properties:
     - `string? CanonicalClassName = null`
     - `string? Subgroup = null`
     - `string? OriginalSourceSection = null`
     - `IReadOnlyList<string>? JointSections = null`
     - `string? ActivityId = null`
   - **Rationale**: Preserves 100% backward compatibility for all existing 8-parameter constructor callers while providing downstream consumers with explicit access to canonical class names, subgroup differentiators (`G1`/`G2`), raw source evidence, and joint class sibling names without requiring lossy string parsing or heuristic reverse lookup.

2. **`dotnet/src/Pencil2.App/Timetable/JsonTimetableQuery.cs`**
   - **Parent Finding 1 Fix**: Previously, `JsonTimetableQuery` matched canonical groups but emitted `activity.StudentsLabel` as `LessonCell.Section`, leaking raw unmapped FET spelling into UI grids and downstream consumers.
   - **Resolution**:
     - Projected `group.FormattedLabel` as canonical `LessonCell.Section` (e.g. `TCSF-1:G1` or `TCSF-1`).
     - Populated all additive metadata on `LessonCell` (`CanonicalClassName`, `Subgroup`, `OriginalSourceSection`, `JointSections`, `ActivityId`).
     - **Discipline & Multiplicity**:
       - Isolated class queries to emit only the queried class's group cell, while attaching `JointSections` for multi-class awareness. This strictly prevents unrelated rows from joint sibling classes from polluting the class view.
       - Preserved distinct `G1` and `G2` subgroup cells in the same slot without flattening into whole-class occupancy.
       - In `Teacher` and `Room` queries, all simultaneous activities and joint classes are preserved and emitted.
       - Teacher resolution matches `TeacherKey`, `DisplayName`, `TeacherName`, `SourceName`, `SourceDisplayName`, and `TeacherId` (using invariant culture formatting to satisfy CA1305).

3. **`dotnet/src/Pencil2.Infrastructure/Repositories/JsonStaffTimetableReader.cs`**
   - **Parent Finding 2 Fix**: Previously, `HasTimetableDataAsync` and `GetTeacherLessonsAsync` required a legacy `root.timetables` JSON object before inspecting typed activities. As a result, valid typed-only documents (Version 4 with only `activities` and `teachers`) appeared empty. Furthermore, corrupt typed JSON could risk silent fallbacks or merge distinct teachers sharing names.
   - **Resolution**:
     - `HasTimetableDataAsync`: checks for typed activities (`activities` array length > 0) in addition to legacy `timetables`.
     - `GetTeacherLessonsAsync`: checks for `activities` first. If present, decodes typed `TimetableDocument` using `TimetableDocumentCodec.TryDecode`. If typed decoding fails on corrupt data, throws `InvalidOperationException` rather than silently swallowing errors or falling back to lossy legacy representations.
     - **Teacher Disambiguation**: Implemented `DisambiguateCandidateKeys` and candidate filtering:
       - Direct `TeacherId` matches take highest precedence.
       - When matching by name, candidate keys belonging to multiple distinct non-null `TeacherId`s are flagged as ambiguous duplicate people and excluded (returns `[]` rather than merging distinct teachers).
     - **Preservation**: Retains canonical section labels (`group.FormattedLabel`), joint activities, and multiple simultaneous lessons in the same slot.

4. **`dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintDocumentBuilder.cs`**
   - **Print Consumer Fix**: Corrected teacher and room print summary generation and lesson text formatting:
     - Replaced raw unmapped `activity.StudentsLabel` with canonical section formatting via `FormatPrintSections(TimetableActivity activity)`.
     - Uses `activity.StudentGroups` (`FormattedLabel`) to ensure print documents display canonical class identities with subgroups while preserving multiple joint classes.

---

## 3. Test Suites & Verification

### Test Additions

1. **`dotnet/tests/Pencil2.Infrastructure.Tests/Repositories/JsonStaffTimetableReaderIntegrationTests.cs`**
   - `ReaderReadsTypedOnlyDocumentWithoutTimetablesObject`: Proves that a Version 4 timetable document containing only `activities` and `teachers` (without any `timetables` property) is correctly recognized by `HasTimetableDataAsync` and parsed into canonical `StaffLesson` objects.
   - `ReaderThrowsOnCorruptTypedActivitiesWithoutSilentlyFallingBackToLegacy`: Proves that corrupt typed activities throw `InvalidOperationException` and do not silently fall back to legacy dictionaries.
   - `ReaderDisambiguatesDuplicateTeachersWithDistinctIdsAndRefusesMerge`: Proves that two distinct teachers (`TeacherId` 101 and 102) sharing the same display name are never merged when queried ambiguously (returns empty), but resolve precisely when queried by ID.
   - `ReaderRetainsSimultaneousActivitiesInSameSlot`: Proves that simultaneous activities for a teacher in the same day and slot (e.g. `TCSF-1:G1` in Lab 1 and `TCSF-1:G2` in Lab 2) are both returned without overwriting.

2. **`dotnet/tests/Pencil2.Infrastructure.Tests/Data/TimetableGradeSyncIntegrationTests.cs`**
   - `MappedTimetableEndToEndGradeSyncEnforcesReviewFiltersAndOptInPersistence`: Proves the full mapped timetable grade synchronization path using real temporary migrated SQLite:
     - Mapped document with canonical class `TCSF-1` (source `raw-tcs-1`) and mapped teacher alias `tafwij:ALAMI` -> `Teacher { Id = 1, FullName = "Old" }`.
     - Joint class evaluation with multiple distinct classes (`TCSF-1`, `TCSF-2`) strictly yields `CanSync = false`.
     - Subgroup evaluation with unverified subgroup (`TCSF-1:G1`) without attributable student codes strictly yields `CanSync = false` and `IsSubgroupAmbiguous = true`.
     - Valid candidate evaluation yields `CanSync = true` and previews exact grade ID.
     - Strict opt-in: no automatic grade sync occurs until user explicitly calls `workspace.RecordGradeSyncIntent(...)`.
     - Save updates target semester's grade (`TeacherId = 2`, `TeacherName = "New"`, `TeacherResolution = "resolved"`), while untouched semester (`Semester = "2"`) remains with Teacher 1.
   - `AuditFailureRollsBackGradeAndTimetableAndKeepsWorkspaceDirty`: Proves atomic transaction rollback where audit failure rolls back timetable and grade edits together.

3. **`dotnet/tests/Pencil2.App.Tests/Timetable/JsonTimetableQueryTests.cs`**
   - `ClassQuery_WhenSectionIsMapped_EmitsCanonicalSectionAndPreservesSourceEvidence`
   - `ClassQuery_WithSimultaneousSubgroups_PreservesG1AndG2DistinctWithoutFlattening`
   - `ClassQuery_WithJointClassActivity_IncludesOnlyQueriedClassAndPreservesJointSections`
   - `TeacherQuery_ResolvesCanonicalTeacherAliasesAndEmitsAllSimultaneousActivities`

---

## 4. Actual Execution Commands and Results

### 1. Infrastructure Integration Tests (Real Temporary Migrated SQLite)
```powershell
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~JsonStaffTimetableReaderIntegrationTests|FullyQualifiedName~TimetableGradeSyncIntegrationTests"
```
**Result**:
```
Test run for D:\Projects\dotnetschool\dotnet\tests\Pencil2.Infrastructure.Tests\bin\Release\net10.0-windows\Pencil2.Infrastructure.Tests.dll (.NETCoreApp,Version=v10.0)
A total of 1 test files matched the specified pattern.

Passed!  - Failed:     0, Passed:    10, Skipped:     0, Total:    10, Duration: 20 s - Pencil2.Infrastructure.Tests.dll (net10.0)
```

### 2. Application Timetable Test Suite
```powershell
dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~Application.Tests.Timetable"
```
**Result**:
```
Test run for D:\Projects\dotnetschool\dotnet\tests\Pencil2.Application.Tests\bin\Release\net10.0-windows\Pencil2.Application.Tests.dll (.NETCoreApp,Version=v10.0)
A total of 1 test files matched the specified pattern.

Passed!  - Failed:     0, Passed:   184, Skipped:     0, Total:   184, Duration: 143 ms - Pencil2.Application.Tests.dll (net10.0)
```

### 3. Build & Concurrent Lane Status
- `Pencil2.Infrastructure` and `Pencil2.Infrastructure.Tests`: Compiled with 0 warnings/errors under `-warnaserror`.
- `Pencil2.Application` and `Pencil2.Application.Tests`: Compiled with 0 warnings/errors under `-warnaserror`.
- `Pencil2.App`: Compiled with 0 warnings/errors in Release mode (isolated obj/bin).
- `Pencil2.App.Tests`: Currently blocked at solution level by concurrent lane 15's in-progress changes in `ImportCenterFetMappingTests.cs` (missing implementation of `IImportLifecycleAuditSink.RecordFetTimetableClearedAsync` on `FakeAuditSink`). In accordance with BUILD COORDINATION instructions, lane 15's file was preserved untouched.

---

## 5. Honest Assessment: Interoperability Assumptions & Remaining Limitations

1. **Repository XML Round-Trip vs. Arbitrary Third-Party Consumers**:
   - `TimetableXmlExporter` and the internal FET/XML parser round-trip simultaneous activities and mapped groups via nested XML tags and backward-compatible flat fallback tags.
   - However, repository round-trip verification does **not** prove full interoperability with all third-party external FET scheduling tools or arbitrary external consumers. Custom external tools expecting strictly single-activity XML schemas may ignore or mishandle nested simultaneous activities.
2. **Grade Synchronization Scope**:
   - Grade synchronization remains strictly **opt-in**. No automatic background synchronization is performed when mappings are adjusted.
   - Synchronizing grades for a subgroup without proven student attribution remains disabled by design (`CanSync = false`) to avoid corrupting whole-class records.
   - Joint/multi-class assignments without individual student split attribution are similarly excluded from grade sync.
3. **Historical Data Mutation**:
   - In accordance with the academic calendar policy, timetable modifications and grade synchronization remain guarded by `IAcademicWriteGuard` for closed years/terms. Historical read and print operations function properly across all past years, while write mutations remain strictly controlled.

### Parent review follow-up

Parent inspected source and completed16 thread/report. JsonTimetableQuery still merged distinct canonical TeacherIds when names/source names matched, even though the staff reader disambiguated them. Parent added query-wide known-ID ambiguity refusal and a regression requiring an explicit canonical ID/key to choose one person. Four newly added query test method names also violated CA1707; parent renamed only those methods without changing assertions.

Normal Release Application Timetable selection passed184,0failed/skipped,263ms. Normal Release Infrastructure guarded-no-plan regression plus staff-reader/grade-sync selection passed11,0failed/skipped,20s (the10 consumer cases pass). A broader normal App selection ran105 tests:95 passed and10 existing profile edit/snapshot fixtures failed because fixed2025/2026 data was being compared against TimeProvider.System. Parent diagnosed a representative failure at AcademicWriteGuard.Require and injected a fixed2025 clock into those test helpers, preserving all production guards/roles/assertions. The subsequent App rerun is blocked by17's in-progress issuance test compilation; final validation remains pending.

The matching15 production route is separately rejected after an unused-plan/permissive-fallback finding; consumer success is not evidence of historical correction safety.18 will harden that route and19 will complete the remaining academic write inventory.
