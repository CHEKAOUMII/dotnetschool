# 02 — Domain Model & Invariants

## Verdict

**Thin, largely anemic domain with strong *pure* calculation helpers and unusually deep write-side defense, but invariant ownership is split across four layers (Domain → Application guards → EF interceptor → DB CHECK).** No confirmed P0 data-corruption path through normal service flows, but four P1 issues remain: a direct contradiction between the domain's year-writability rule and both write guards, two competing sources of truth for page authorization, save-time guards that are bypassable by context construction, and nullable `school_year` inside supposedly year-scoped unique keys. The model preserves legacy Electron shapes faithfully; it does not yet express the ubiquitous language as types.

## Model map (short)

| Area | Shape |
|---|---|
| `Calendar` | `SchoolYearCalendar` (immutable record, pure date math + `ParseYears`/`FromDate`), `SchoolYearStateEvaluator` (pure state/lifecycle), `SchoolYearRow` (EF audited bag) |
| `Students`, `Absences`, `Teachers`, `Staff`, `Profile`, `Lookups`, `Identity`, `Importing`, `Issuance` | EF-mapped data bags: public setters, soft-delete via `AuditableEntity`/`ISoftDeletable`, no behavior |
| `Grading` | Pure value layer (`GradeValues`, `GradeBands`, `StageThresholds`, `SubjectCatalog`, `LookupNormalizer`) + rule-row bags; **real averaging engine lives in `Application/Grades`** (`StudentAverages`, `SubjectAveraging`) |
| Cross-cutting | `IAcademicWriteGuard` (Application), `ClosedYearBackstop` + 3 lifecycle guards (Infrastructure `SaveChanges`), DB CHECK constraints, `AsyncLocal` `ConfirmedCorrection` |

## Findings

| ID | Sev | Finding | Evidence | Recommendation |
|---|---|---|---|---|
| D1 | P1 | **Preparing-year contradiction.** Domain says writes to Preparing/Active/Reopened are allowed, but both guards reject any year ≠ date-derived current year. In July a session on the upcoming Preparing year cannot write; documentation/test asserts the opposite. | `Calendar/SchoolYearStateEvaluator.cs:75-76`; `SchoolYearStateEvaluatorTests.cs:229-235`; `Application/Auth/AcademicWriteGuard.cs:262-265,513-514`; `Infrastructure/Data/ClosedYearBackstop.cs:294-312` | Make both guards call one domain method `CanWriteTo(year, today)`; either allow Preparing or hide future destinations. Add a cross-layer test. |
| D2 | P1 | **Two SSOTs for page authorization.** Navigation uses DB `page_role_access` overrides; `AccessPolicy`/`Capability.PageView` uses a frozen static matrix. A DB override can show a page whose service capability is still denied (or vice versa). | `App/Navigation/Navigation.cs:146-153,125-143`; `Application/Auth/RoleCapabilities.cs:233-241`; `Application/Auth/AccessPolicy.cs:33-42`; `Timetable/TimetableSaveService.cs:99-101` | One authorization resolver injected into both navigation and `AccessPolicy`; delete the static page matrix or the DB table. |
| D3 | P1 | **Lifecycle guards are not domain-enforced and are bypassable by construction.** `ClosedYearBackstop` returns immediately when no snapshot accessor is supplied; the source itself admits it is "not a security boundary". `PublishedRuleRowGuard`/`CalculationIssuanceGuard` are `internal` EF-hook code; the entity itself is fully mutable. README claims "strictly immutable"/"strictly protected". | `Infrastructure/Data/ClosedYearBackstop.cs:29-30,73-76`; `StageRules/PublishedRuleRowGuard.cs:8-55`; `Issuance/CalculationIssuanceGuard.cs:8-58`; `Issuance/CalculationIssuanceRecord.cs:21-59`; `README.md:14` | Fail closed when the accessor is missing in productionComposition; make immutable record properties `init`-only; soften the README claim or close the gap. |
| D4 | P1 | **`school_year` is not `IsRequired()` in legacy year-scoped unique keys.** SQLite treats NULLs as distinct, so `(code, NULL)` rows escape `(code, school_year)`; the §Data-school-year framing is lost. Previously reported as P2-4 and still open. | `Infrastructure/Data/StudentEntityConfiguration.cs:29,37`; `AbsenceEntityConfiguration.cs:28,32`; `school-year-pivot-review-2026-11-07.md:59` | `IsRequired()` + backfill/delete NULL rows + add CHECK; verify with a migration test. |
| D5 | P2 | **Anemic aggregates / no entity boundaries.** Every persistent entity has public setters and no validating constructor; `Student.UpdatableFields` is a static allowlist consumed by callers, not a behavior of `Student`; `SchoolYearRow` can be constructed with contradictory dates/state. Rules leak to Application services and DB CHECKs. | `Students/Student.cs:71-123`; `Grading/StageRuleEntities.cs:92-128`; `Calendar/SchoolYearRow.cs:8-26`; `Common/AuditableEntity.cs:25-36`; migration designer `CK_subject_coefficients_range` (0006 design:430) | Convert the highest-value invariants (year format, status, 0–20 grade, weight sum) into guarded constructors/private setters; keep DB CHECKs as a second line. |
| D6 | P2 | **Duplicate rule-set aggregate in the Domain.** `StageRuleSet`/`CoefficientRuleRow`/`CycleProfile` (Grading) and `RuleSet`/`CoefficientRule`/`CycleProfile` (Lookups) model the same tables with divergent shapes (`int` vs `string` profile version, `IsActive` computed vs stored). Drift risk in the rules SSOT. | `Grading/StageRuleEntities.cs:10-20,28-41,72-86`; `Lookups/LookupRules.cs:11-47`; `Lookups/LookupProfiles.cs:12-23` | Keep one EF aggregate; make the other a read DTO with an explicit mapper. |
| D7 | P2 | **Teacher identity is split by year and every FK to it is year-blind** — a per-year teacher row can be referenced by an assignment/grade from another year. Known unresolved P1-1 from the prior review. | `Teachers/Teacher.cs:10-18`; `Teachers/TeacherCycleAffiliation.cs:52-60`; `Infrastructure/Data/LookupChildEntityConfigurations.cs:211-214,267-290`; `Grading/StageRuleEntities.cs:123`; `school-year-pivot-review-2026-11-07.md:94-95` | Adopt person-with-affiliations or composite `(teacher_id, school_year)` FK; decide in an ADR. |
| D8 | P2 | **Core grading engine is outside the Domain, with determinism/empty-input gaps.** `StudentAverages.BuildSubjectAverages` dedups by `Subject||Semester` with last-write-wins over enumeration order — non-deterministic if grade order varies; `ComputeOfficialSubjectAverage` and `ComputeWeightedGeneralAverage` return `0` for empty input (conflates "no marks" with a zero average). Official paths fail closed on missing rules (good). No retake concept. | `Application/Grades/StudentAverages.cs:213-217,159-166`; `SubjectAveraging.cs:93-100`; `Application/Grades/README.md:33` | Move pure averaging into Domain with a stable tie-breaker (deterministic ID), return `null` for empty, add tests. |
| D9 | P2 | **Primitive obsession.** School year is a free-form `string` everywhere (including four differently-named properties), dates on `Teacher` are legacy strings, `AbsenceDay.Slots` is an unstructured string, and IDs are mixed `int`/`long` for the same concepts. | `Issuance/CalculationIssuanceRecord.cs:23-25`; `Teachers/Teacher.cs:30-32`; `Absences/AbsenceDay.cs:17`; `Common/AuditableEntity.cs:27` vs `Absences/Absence.cs:13-14` | Introduce `SchoolYear` value object (parse-once, normalize), `SlotSet`, and unify ID widths. |
| D10 | P2 | **Domain tests cover pure functions and defaults only.** No tests for `Identity/`, `Importing/`, `Issuance/`, `Profile/`, `LookupRules`/`RuleSet`; no test for `GradeValues.IsGradeEntered/CoerceEntered` edge cases (NaN/Infinity, numeric strings); no cross-layer test tying `IsWritable(Preparing)` to guard behavior (D1). | `tests/Pencil2.Domain.Tests/` (files list); `ValueNormalizationTests.cs:10-15`; `GradeBandsTests.cs:8-23` | Add contract tests for write guards and table-driven tests for value coercion; prioritize D1/D4. |
| D11 | P3 | **Role model under-specified.** One `UserAccount.Role` string is stored, but `ActorContext.Roles` is a set and the matrix promises union semantics — production can never supply mixed roles. `PageView` uses normalized string page IDs; admin/developer bypass every capability. | `Identity/IdentityRecords.cs:16`; `App/Services/Session.cs:117`; `Auth/AccessPolicy.cs:29,41`; `Auth/Capability.cs:65-76`; `Auth/RoleCapabilities.cs:196-215,357-359` | Decide single- vs multi-role; type page IDs as an enum/const set; document & test the bypass. |
| D12 | P3 | **Naming/language drift.** "Current year" is recomputed at each call site, so a workflow spanning 31 Jul→1 Aug can mix years (known P2-1); `SmallDomains.cs` puts `Inspector`, `SchoolEvent`, `Notification` under `Domain.Teachers`, and `SchoolEvent` is never persisted. | `Auth/AcademicWriteGuard.cs:262`; `Infrastructure/Data/ClosedYearBackstop.cs:294`; `Teachers/SmallDomains.cs:18,43`; `school-year-pivot-review-2026-11-07.md:57,86,110` | Resolve session year once per operation; move grab-bag types; delete dead `SchoolEvent`. |

## Strengths

- `SchoolYearCalendar` is deterministic and single-sourced: one August-boundary rule (`SchoolYearCalendar.cs:43-73,106-140`) with boundary tests including leap day, offsets and custom time zones (`SchoolYearCalendarTests.cs:90-102`; `SchoolYearStateEvaluatorTests.cs:237-254`).
- `SchoolYearStateEvaluator.EvaluateState` is pure, handles clock rollback and reopen expiry (`SchoolYearStateEvaluator.cs:16-52`); `ResolveDefaultYear` has explicit priority rules and tests.
- `ConfirmedCorrection` is a well-designed `AsyncLocal`, single-consumption, session-stamped ambient guard (`Application/Auth/CorrectionExecution.cs:89-168`).
- Save-time defense in depth is real: four guards run in both `SaveChanges` overrides (`Pencil2DbContext.cs:113-137`), and `CalculationIssuanceGuard` compares against database values to defeat forged originals (`CalculationIssuanceGuard.cs:29-50`).
- Soft-delete is convention-based for every `ISoftDeletable` (`ModelBuilderExtensions.cs:12-35`), with delete→`DeletedAt` conversion in the audit interceptor (`AuditSaveChangesInterceptor.cs:253-262`).
- Pure helpers (`AbsenceRanges`, `AbsenceAnalytics`, `LookupNormalizer`, `GradeValues`, `GradeBands`) are genuinely deterministic and well tested for boundaries (`AbsenceDomainTests.cs:8-344`).

## Top recommendations

1. **D1** — unify year-writability in one domain method consumed by both guards; add a cross-layer test.
2. **D4** — make year columns required in legacy unique keys; migration + backfill.
3. **D2** — one page-authorization resolver for navigation and services.
4. **D5/D3** — guarded constructors for school year/status/immutable issuance; fail closed when the backstop has no snapshot.
5. **D7** — settle teacher identity in an ADR; **D8** — move averaging into the Domain.

## Open questions

- Is the Preparing year intended to be writable before 1 August, or is the UI destination simply premature? (D1)
- Should `page_role_access` overrides govern service authorization too, or be retired? (D2)
- Are there supported code paths that construct `Pencil2DbContext` without the snapshot accessor in production? (D3)
- Does the Electron/ADO importer ever write NULL `school_year`? (D4)
- Is a grade "retake" a required domain concept, or deliberately out of scope for parity? (D8)
- Will multi-role users ever be supported, or should `ActorContext.Roles` collapse to one value? (D11)
