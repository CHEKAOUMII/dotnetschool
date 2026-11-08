# Parent disposition of page review — 2026-11-03

> Historical review notes. The dormant-input fixes are included in the final
> build. See [implementation report](implementation-report.md) for final evidence.

The parent read `parallel-review-pages.md` and checked the relevant current
source. Implementation and final validation remain active; this is not final
approval.

## Dormant scope inputs — fixed by parent

The year/cycle fields in `Exams/Views/ExamsScheduleView.xaml` and
`Reports/Views/ReportsView.xaml` were still editable. The parent added read-only
attributes to those four fields and aligned the reports subtitle with top-bar
selection. Required ports remain unavailable; no page was enabled and no adapter
was added. This completes the agreed scope-control rule for those views.

The primary implementer was notified of ownership before these edits. These two
views must be included in final build and delta review. No new behavioral tests
were added for the four declarative read-only attributes.

## Daily absence reactivation — not established as a production defect

The existing instance seeds its year only when empty. The reviewer explicitly
identifies in-place reactivation as a hypothetical/test-only path: production
destination refresh recreates the view model. Its cycle is also captured in an
immutable `_cycleCode` constructor field. Removing only the year guard would not
establish correct reactivation after a cycle change and might split context.

Keep the production recreation contract and verify it through actual navigation.
Do not expand this change to arbitrary in-place context switching merely for
symmetry. If a real reuse caller is later introduced, update the whole context
and dirty/async-load behavior together.

## Coverage notes

Missing one isolated seeding test per view model is not itself a defect. Prefer
meaningful coverage of real page activation/context switching and historical
data-year print requests. The parent will inspect the final tests and outputs;
no parallel build/test command was run during this disposition.

## Accuracy note

The review summary names concrete unavailable adapter classes, but current
`AppComposition` registers these ports using `UnavailablePort`. Availability is
preserved; the claimed concrete class names are not part of this implementation.
