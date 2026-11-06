# Academic policy, historical corrections, and timetable identity matching

Date: 2026-11-04. Owner-authorized implementation, including the clarifications in this conversation.

## Outcome

Ordinary edits target the date-derived current school year. Browsing another year is read-only by default, with documents retaining their data school year. Authorized users can deliberately correct historical data after a warning, reason, and explicit confirmation. Academic rules are year-scoped published versions, and timetable imports link source names to existing teachers and sections without silently renaming them.

This specification supersedes the earlier blanket suggestion to forbid all historical changes. It extends D-SA1/D-SA2/D-SA11 and the previous academic-context spec: closed-year and capability protections remain, but a narrow, explicit correction route is now authorized. Existing school-calendar reopening is not, by itself, silent permission for every user to edit historical data.

## 1. School-year write policy

- Reuse `SchoolYearCalendar.FromTimeProvider` and the injected clock. Never equate session school year with current school year. On 2026-11-04 the current school year is 2026/2027; never hardcode it.
- Require the normal capability and cycle scope for every write. Current-year writes also obey calendar/term/teaching scope restrictions already implemented.
- Previous years are readable/exportable without granting writes. Future-year preparation must not become an accidental bypass of the current-year rule; expose a clear refusal unless a separately authorized existing workflow explicitly applies.
- Offer an explicit historical correction action for existing privileged users (`YearReopen` authorization), additionally requiring the capability of the actual operation. Do not give viewers new permissions.
- Before writing: show the target year, operation/entity and affected scope, explain document/result impact, collect a nonblank reason, and require confirmation. Cancellation changes nothing.
- Authorization is tied to the actor, cycle, data school year and the confirmed operation. It must end on completion/failure/cancellation and must not survive logout, destination switch or another request. A global boolean or a permanently reopened historical year is insufficient.
- Preserve existing calendar close/reopen history. Reuse existing contracts where they actually meet these requirements; do not replace calendar state management with another independent clock/state system.
- Audit successful corrections atomically with academic writes: actor, year, scope, reason, and existing old/new values. A cancelled or failed save must not create a successful correction event. Keep existing rollback, concurrency, import stage and batch guarantees.
- Enforce the policy in services and the EF save backstop, not only button state. Resolve a rule row's owning year through `RuleSetId`; do not skip it because it lacks a direct `SchoolYear` property.
- Cover students, teachers and their affiliations/assignments, grades, absences, timetable edits/imports/mappings, and other year-scoped writes. Inventory every production write entry point. Shared person data needs an accurate affected-year warning; do not claim global identities if the current model stores yearly rows. A historical correction must not silently propagate to other yearly rows.

## 2. Academic rule revisions and history

- Reuse the existing rule-set/coefficient/exam-count/weight design. Published rule versions are immutable. Editing or importing a replacement creates a new revision, validated and published atomically; retain prior rows and provenance.
- A version is scoped by data school year and existing cycle/level/stream/subject keys as appropriate. Include explicit applicability/effective period and a source/memo reference, distinguishing imported official values from local corrections.
- Preserve official/custom precedence and missing-rule fail-closed behavior. Existing legacy values remain readable; missing historical rules are reported as unavailable, never manufactured from today's embedded seed.
- Current-year automatic seed synchronization must not mutate a published version. Historical browsing never provisions or synchronizes rules.
- Official published result/document calculations carry the identity of the rule revision and calculation algorithm used. If the app has no durable official-result concept, implement the smallest durable issuance/calculation record needed by the real official export path; do not pretend a transient metadata property preserves issued history.
- Correcting a historical rule requires the exceptional correction path and produces a new explicit corrected issuance. Prior issuance evidence remains available; existing exported files are not rewritten.

## 3. Data updates and calculation boundaries

- Provide a local import/export path for a versioned rules data package usable offline. Validate schema/algorithm compatibility, year and scope, keys, duplicates, numeric ranges, weights summing correctly and nonoverlapping threshold bands before publication.
- Show a preview/diff before confirmation; publish the whole package in one transaction. A malformed or partially invalid package writes nothing. Report failures using existing application error conventions.
- Use a fresh revision to return to earlier values rather than mutating or deleting history. Keep audit/source references.
- Coefficients, counts, weights, pass thresholds and applicable mention bands are data parameters. Define defaults matching current behavior so upgrading does not unexpectedly change existing arithmetic.
- Keep calculation algorithms in code with an explicit supported algorithm version. Do not add executable expressions, scripts, a formula language or a generic rule engine. A genuinely new algorithm can require a build; the UI must reject an unsupported algorithm version.
- Preserve current rounding, no-mark/justified-absence handling, semester aggregation, official-export gate and provisional-display separation unless the supplied policy explicitly changes a supported parameter.
- Risk-indicator absence thresholds are local analytical policy, not asserted ministry rules. Make their year-scoped policy parameters explicit if included; preserve documented defaults and distinguish analytics buckets from regulatory rules.
- Do not infer new ministry policy, attendance sanctions or requirements for missing assessment counts. Existing entered-only averages are not changed into a new completeness policy without a stated requirement.

## 4. FET timetable matching

- Teachers from ministry/administration exports and the existing teacher directory are canonical identities. FET names are source names. Reuse current teacher aliases, candidate scoring and manual review.
- Sections in the institution's data for the target school year/cycle are canonical. Match FET section names explicitly, reusing section catalog/alias infrastructure only where its scope is correct. A year-less alias must not silently become a confirmed annual mapping across years.
- Unique exact/previously confirmed valid matches may resolve automatically. Similarity is a suggestion; ambiguity or missing identity requires a user choice. Duplicate names must not merge teachers.
- Expose original name, canonical target and resolution status in review. A mapping changes links, not canonical person/section names, and creates no duplicate teacher or section simply because a source spelling differs.
- Preserve original FET group/subgroup identities, `:G...` membership, activity multiplicity and joint activities; a canonical display label must not flatten identity or change occupancy/conflict checks.
- Validate teacher and section mappings against the captured destination and current records on save/commit. Reject stale/deleted/foreign-year/foreign-cycle targets. Switching destination invalidates stale previews as it does today.
- Apply confirmed mappings to imported timetable persistence, editor/query/output consumers and grade synchronization where appropriate. Do not bypass existing timetable revision/concurrency handling.
- Historical mappings are writes and use the same exceptional correction policy. Viewing unresolved historical mappings must remain read-only and must not create aliases.

## 5. Acceptance scenarios

1. Clock-fixed current-year normal save succeeds; historical save without correction is refused despite session selection or an open-looking calendar row.
2. An authorized historical correction warns, requires a reason, records a successful audit and changes only the confirmed destination. Cancellation, wrong actor/cycle/year, expired/reused confirmation or failed transaction leaves data unchanged.
3. Read-only users can browse/print history and cannot enable correction; future/malformed years are not ordinary writable years.
4. Correcting shared identifying data accurately describes affected records, preserves other annual data and does not confuse source alias mapping with renaming a person.
5. A published revision remains byte/value stable after an edit, seed update, package import or rollback. New computations use the selected effective revision; earlier issuance remains explainable with its original revision.
6. Historical year with no rules shows unavailable; merely browsing it does not write today's rules.
7. Offline supported package preview/publish works without rebuilding. Wrong year, unsupported format/algorithm, duplicate keys or invalid weights/bands publish nothing.
8. Golden grading behavior and rounding stay unchanged with default parameters; incomplete official results remain blocked.
9. Different teacher/section spelling maps to an existing identity, keeps original source evidence, and imports no duplicate identity. Ambiguous matches remain pending until confirmed.
10. A mapping from another destination or deleted target is refused. Two FET subgroups in the same section keep their distinct membership and conflicts before/after matching and export.

## 6. Ownership and execution

Detailed sequence and assignments are in [plan.md](plan.md). The baseline in `baseline/manifest.json` and `baseline/files/` captures the existing dirty working tree and is comparison-only.

- Work in the shared checkout. Preserve unrelated and pre-existing edits. No reset/clean/stash/checkout, commits, push, PR, live database changes, package additions or nested delegates.
- Use temporary migrated test databases for persistence tests. Add additive migrations only when needed; coordinate names and the shared model snapshot through the orchestrator.
- Each implementer reports touched files, contract choices, actual test commands/results, open risks and ticket acceptance coverage. Do not claim delivery from build success alone.
- The orchestrator reviews against the baseline, applies `clean-code-guard` and `test-guard`, runs final solution build and relevant project suites, and records evidence in `validation/`.
