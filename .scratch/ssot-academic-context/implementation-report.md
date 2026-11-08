# Academic context SSOT — implementation and parent review

Status: implementation and independent parent review complete; no blocking
findings remain in the reviewed scope.

The implementation follows the owner's [specification](spec.md): the current
school year comes from the local date, each login starts in that year, and the
top bar changes only the selected session context. Document headers follow the
year of their data. The seven tickets have implementation notes; their
`ready-for-agent` labels are triage labels, not completion states.

## Implemented behavior

1. **Current school year.** `SchoolYearCalendar.FromDate`, `FromDateTime`, and
   `FromTimeProvider` calculate the 1 August–31 July boundary. `FromTimeProvider`
   uses the provider's local date, including its configured time zone.
   `StartupCoordinator.ResolveProvisionModeAsync` syncs default rules for the
   date-derived current year and uses create-only provisioning for historical
   years. Existing custom calendar dates and closed-year/reopen rules remain.
   The legacy snapshot fallback also delegates to the same Domain helper;
   its former September calculation has been removed.
2. **Session and settings.** `AppSession` implements `ISchoolYearProvider` and
   `ICycleProvider`. Login selects the date-derived year. Top-bar selection
   updates memory without saving `school_identity`. Identity settings preserve
   the latest stored year exactly and do not change the session selection.
   The legacy identity-store constructor parameter remains for compatibility.
   There is no automatic midnight switch of an open session.
3. **Navigation.** `ShellViewModel.SwitchDestinationAsync` checks whether the
   page may be left once. On acceptance it changes the session and calls
   `NavigationService.RefreshAsync`, which recreates the page and preserves its
   navigation parameter. Ordinary timetable-tab navigation retains its existing
   workspace and dirty state. Cancelled or failed-save switches keep the context.
4. **Consumers.** Page activation resolves scope through the year/cycle providers.
   Scope fields are read-only, including the dormant exams/reports views. Editing
   an existing student preserves the record's year; new records start in the
   session year. Grade views raise binding notifications after activation.
   Unavailable page ports remain unavailable.
5. **Documents.** Student, teacher, compensation, and performance print requests
   retain the loaded data year. Timetable output retains its workspace context.
   `PrintPreviewService.BuildReportData` uses the request year and excludes an
   `ExtraFields["schoolYear"]` override.
6. **Imports.** Inline destination switching is disabled in favor of top-bar
   guidance. Pending previews cannot survive a year/cycle/user transition or
   replay after switching away and back. Source digest, actor/cycle checks,
   closed-year rules, and validation remain in the commit path.

## Import lifecycle after parent corrections

`AppSession.ContextChanged` invalidates stages through the composition root on
login initialization and explicit year/cycle changes. Year switching raises it
before waiting for calendar refresh or activation handlers. The existing
`ActiveYearChanged` notification remains after those awaited handlers.

`ImportStageStore.InvalidatePending()` increments a context revision and removes
pending stages under the same lock as claim/registration. A preview captures the
revision before asynchronous reading; registration after a context transition
returns an expired opaque handle without retaining the stale stage. A commit
already claimed may finish in its original destination. If it fails or is
cancelled after a context change, `Release` removes it instead of making it
retryable. Same-context retry and successful in-flight completion remain covered.
Disposal discards the view model's pending previews; cancellation checks also
clean up previews finishing after disposal.

## Independent review and corrections

The parent reviewed production and test changes against the pre-implementation
snapshot, together with the [core](parallel-review-core.md) and
[pages](parallel-review-pages.md) peer reviews.

- Reproduced two import races: late preview registration after invalidation, and
  retry of a cancelled in-flight commit after a context change. Both regression
  tests failed before the revision-based fix.
- Reproduced three date-boundary failures where `DateTimeOffset.LocalDateTime`
  converted the supplied/provider offset back to the machine zone. The fix uses
  the supplied local calendar date. Both offset directions and a custom provider
  zone are tested.
- Moved invalidation ahead of asynchronous calendar refresh and tested its
  timing with a deliberately paused refresh.
- Preserved propagation of login calendar-read failure; removed a newly added
  catch that would have allowed initialization to continue.
- Preserved the latest stored settings year, including empty/space values;
  verified settings do not change the active session year.
- Added missing grade-view activation notifications and verified the bound scope.
- Made dormant scope inputs read-only and corrected documentation symbol names.
- Found a remaining September fallback in `SchoolYearCalendarSnapshot` during
  the final source sweep. No production caller currently uses that legacy
  resolver, but its independent date formula violated the shared-rule goal.
  Replaced it with `SchoolYearCalendar.FromDateTime`; the August boundary test
  failed before the fix, and both July/August cases now pass. Explicit fallback
  parameters and the legacy stored-calendar selection algorithm remain intact.

The DailyAbsences in-place activation suggestion was not applied: production
context switching recreates that view model, and its cycle is immutable. The
[page-review disposition](pages-review-disposition.md) explains this decision.

## Verification evidence

The implementer's earlier run passed 3,251 tests (82 Domain, 1,646 Application,
683 Infrastructure, 840 App). Those results predate the parent's regression
fixes and are retained under `validation/resumed-implementer/`.

The final parent run uses:

```powershell
dotnet build dotnet/Pencil2.sln -c Release -m:1 -warnaserror
dotnet test dotnet/tests/Pencil2.<Project>.Tests/Pencil2.<Project>.Tests.csproj -c Release --no-build --logger "trx;LogFileName=<Project>.trx" --results-directory .scratch/ssot-academic-context/validation/parent
```

Build: **passed, 0 warnings and 0 errors**; [log](validation/parent/build.log).

The latest full run for each suite passed:

| Suite | Passed | Failed | Skipped | Evidence |
| --- | ---: | ---: | ---: | --- |
| Domain | 85 | 0 | 0 | [TRX](validation/parent/Domain.trx), [log](validation/parent/test-domain.log) |
| Application | 1,650 | 0 | 0 | [TRX](validation/parent/Application.trx), [log](validation/parent/test-application.log) |
| Infrastructure | 683 | 0 | 0 | [TRX](validation/parent/Infrastructure.trx), [log](validation/parent/test-infrastructure.log) |
| App | 846 | 0 | 0 | [TRX](validation/parent/App.trx), [log](validation/parent/test-app.log) |
| Total | **3,264** | **0** | **0** | [Parsed counters](validation/parent/test-summary.json) |

Sequence: the four full suites initially passed 3,262 cases after the main parent
corrections. The final legacy-fallback fix added two cases. After that fix, the
entire solution was rebuilt and the full Application suite rerun (1,650 passed).
Focused App session/settings/navigation/grades/print checks also passed
([62 cases](validation/parent/post-fallback-App.trx)), as did Infrastructure
closed-year backstop checks ([7 cases](validation/parent/post-fallback-Infrastructure.trx)).
The unaffected Domain, full App, and full Infrastructure suites were not repeated
after that last fallback change. Focused reruns are not double-counted above.

The initial failing regression evidence remains in
[domain](validation/parent/regression-domain.log) and
[import](validation/parent/regression-import.log) logs, plus the
[legacy-fallback regression](validation/parent/regression-fallback.log). These are intentionally
retained pre-fix failures, not final gate results.

## Change boundary and practical limits

The original [manifest](baseline/manifest.json) contains 1,124 files; its snapshots
remain unchanged (all 1,124 snapshot hashes verified). The final
[delta](validation/parent/delta.json) records **61 changed files, 2 added files,
0 missing files**, separately from substantial pre-existing timetable work.
The added files are `NavigationContextRefreshTests.cs` and
`SchoolYearCalendarSnapshotTests.cs`. The changed-path whitespace check and
local documentation link check both passed; see
[comparison log](validation/parent/comparison.log). No
database migration was added for this task. No commit, push, deployment, or live
printer/UI validation was performed.

The selected historical year remains fixed in an open session until the user
changes it from the top bar. A later login recomputes the current year from the
date; saved institution settings are not a default-year selector.
