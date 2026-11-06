# Interrupted AGY matching lane — parent review

AGY-IAMDAR-PLUS / gemini-3.8-flash / high stopped with a quota failure before returning a delivery report. The owner authorized transferring its remaining lane to OpenCode / opencode/pulse-alpha-free / max. This is incomplete implementation, not an accepted ticket.

## Verified state

- Parent ran `dotnet build dotnet/src/Pencil2.App/Pencil2.App.csproj --no-restore -m:1 -v:q` after the failure: passed, 0 warnings/errors. The earlier malformed source syntax was already repaired by AGY before quota exhaustion.
- Baseline-relative source changes are captured for inspection in `agy-stopped-source.diff`. This diagnostic scope also includes some concurrent Copilot Auth/backstop edits; do not attribute those to AGY. The authoritative initial state remains `baseline/manifest.json` / `baseline/files/`.
- No new section-matching tests, matching UI or DI registrations were found in the reviewed lane changes. Compilation does not establish that the feature is reachable.

## Findings to fix in the continuation

1. **P1 — real feature integration missing.** `ISectionStore`, `IFetSectionMappingStore` and `FetSectionMappingService` exist but are not registered/consumed by App matching UI. `FetTimetableCommitter` defaults to absent stores. Connect the real import/mapping path, candidate review and persistence consumers, without rewriting existing teacher review or unrelated timetable work.
2. **P1 — invalid upsert against partial uniqueness.** `EfFetSectionMappingStore.UpsertAsync` uses `ON CONFLICT(school_year,cycle_code,source_name)` without the partial index predicate, while the schema unique index is filtered by `deleted_at IS NULL`. Parent reproduced the SQLite error `ON CONFLICT clause does not match any PRIMARY KEY or UNIQUE constraint` in a temporary in-memory database with the same index shape. Prefer tracked EF writes in AmbientDbScope to retain concurrency/audit/backstop behavior, instead of more raw-SQL bypasses.
3. **P1 — write success can be faked.** That store returns successfully for blank input or a missing table, and raw SQL bypasses the EF current-year/correction backstop and automatic audit. Invalid input/schema must fail visibly; publication and audit must share the real unit of work.
4. **P1 — migration incomplete.** `20261104120000_0021_FetSectionMappings.Designer.cs` only annotates ProductVersion in BuildTargetModel, and the existing model snapshot was not extended. Generate/verify a real complete target model and aligned snapshot; preserve pre-existing 0019/0020 work. Add migrated temporary database/schema tests. Add an appropriate canonical section FK or equivalent enforced in-transaction integrity consistent with existing annual natural keys.
5. **P1 — stale targets/context accepted.** `FetSectionMappingService` validates sections before entering the transaction but does not recheck destination identity/year/cycle/target validity at persistence. `ExtractSectionItems` and `FetTimetableCommitter.BuildSectionMetadata` trust manual metadata/confirmed rows without verifying the target remains active in the captured year/cycle. Reject stale or invalid targets and require a fresh review after context/revision changes.
6. **P2 — source identity parsing is too broad.** `ExtractBaseClassName` / `ExtractSourceClassName` strip anything following the last colon. Reuse `StudentGroupReference.Parse` subgroup semantics instead of dropping arbitrary source-name fragments. Verify G1/G2 membership, whole-class conflicts and joint activities survive canonical mapping, JSON encode/decode, editing and export.
7. **P2 — codec/output and grade sync need behavior evidence.** Canonical `StudentGroups` are updated while original source labels are retained, but no lane test demonstrates actual output/grade-sync consumers use the intended canonical identity without flattening source evidence. Add meaningful behavior tests, not property/constructor assertions.

## Ownership

Copilot currently owns reusable correction contracts, Auth/Calendar/Student editor/rollover/backstop/audit. OpenCode owns finishing FET section/teacher matching, its real UI and data persistence/migration. Current correction integration can use the unchanged IAcademicWriteGuard API; coordinate any new operation wrapper through the parent and ticket 05. Historical mapping read paths never create aliases.
