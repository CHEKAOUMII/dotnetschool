# Page and Link Audit

**Date:** 2026-10-08  
**Application:** Pencil2 desktop app  
**Run command:** `dotnet run --project .\dotnet\src\Pencil2.App`  
**Revision:** HEAD `3f49022` plus uncommitted working-tree changes (including `App.xaml.cs` startup rewrite).

> **Status of this document:** it was reviewed against the working-tree source. The runtime observations below
> (blank content area, Orientation selecting only the sidebar row) came from a run that may predate the current
> `App.xaml.cs` (see "Authentication and startup"). Re-run on a fresh build before treating them as current.
> No link checking was done; this is a page-navigation audit.

## Scope

The shell, Dashboard, and Orientation menu item were checked in a running app. Admin-only navigation and
database-backed pages were not exercised.

## Findings

### High — Registered views probably never render (implicit template key)

`ShellWindow.RegisterPageTemplates` created a `DataTemplate` with `DataType` set and added it to the resources
under the **view-model `Type`** as key (`Shell/ShellWindow.xaml.cs`). WPF resolves implicit data templates through
`DataTemplateKey(DataType)`, not a raw `Type` key, so `ContentControl Content="{Binding CurrentContent}"`
(`Shell/ShellWindow.xaml:53`) would fall back to showing the view-model's `ToString()` or nothing. This matches
"Selecting Dashboard did not display its view" and affects all 25 registered pages.

**Fix applied:** the template is now registered under `new DataTemplateKey(entry.ViewModelType)`. Build is green.
**Still to verify:** run the app, navigate to a real page (e.g. `students-list`), and confirm the view renders.

### High — 23 of 47 registry pages have no view factory

There are 47 page IDs in `PageRegistry` (`Navigation/Navigation.cs:148-198`) and 25 factory registrations
(`Navigation/PageRegistrations.cs:18-43`). 23 registry IDs have no factory; `setup` is the one factory with no
registry entry (it is shown by `SetupWindow` at startup). `NavigationService.NavigateAsync` returns `false` when
the factory is missing, and `ShellViewModel.NavigateAsync` ignores the result, so the user sees no view and no error.

| Group | IDs | Visible to |
|---|---|---|
| Visible to ordinary staff roles | `students-orientation`, `student-support`, `results-hub`, `inspectors`, `teachers-schedule`, `teachers-performance`, `teachers-absence`, `staff-daily-report`, `timetable-teachers`, `timetable-students`, `timetable-rooms`, `timetable-redistribution`, `compensation-tracking`, `tracking-teachers-performance`, `analytics`, `reports-certificates`, `reports-semester`, `settings-sync` | one or more non-admin roles (`students-orientation` and several others include `viewer`) |
| Admin/developer only (empty role list) | `exam-papers`, `exams-tests`, `app-admin`, `settings-license`, `settings-logs` | admin and developer roles only |

The first group is the real user-facing gap. The second group is lower priority.

**Recommended:** make `ShellViewModel.NavigateAsync` show a "page not available yet" toast when navigation returns
`false`, so unfinished pages are not silent.

### Medium — Several registered pages depend on unavailable ports

`Services/AppComposition.cs:76-97` binds these to `UnavailablePort<T>`, which returns a faulted task carrying
`ModuleNotAvailableException`: teacher, affiliation, staff-records, small-domain, profile, orientation,
stage-transition, grade, stage-rule-set, dashboard, timetable, exam-schedule, report-renderer, and student-status
Excel exporter. Pages built on these (Dashboard, teachers, staff, grades, exams, timetable, reports, profile,
stage rules) will construct but fail on first data call. The `ImportPipeline` is registered with empty
parser/validator lists.

`IDashboardQuery` **is registered** (`AppComposition.cs:90`) as an unavailable port. An earlier draft of this report
said it had no registration; that was wrong. A blank Dashboard can therefore come from the template-key problem
above or from the `ModuleNotAvailableException` not being surfaced.

**To do:** for each of the 25 registered pages, record whether its ports are real adapters or `UnavailablePort`, and
what the page shows when the call fails.

### Low — Initial page

`App.OnStartup` shows the shell and does not navigate anywhere, so the content area is blank at startup. Consider
navigating to `index` after the shell loads.

## Authentication and startup

An earlier draft said no login screen was wired and the app opened directly into the shell. In the current working
tree `App.OnStartup` calls `StartSessionAsync`: unlock the database key, migrate, run the first-run `SetupWindow`
if needed, show `LoginWindow`, and pass `session.User?.Role ?? "viewer"` to the shell. The earlier observation
therefore conflicts with the code, or came from an older build. Rebuild and repeat the run through the unlock and
login dialogs. No credential is recorded in this report.

## Next steps

1. Rebuild from the working tree, log in as `principal` and as `admin`, and re-run the audit.
2. Confirm the `DataTemplateKey` fix renders the 25 registered pages.
3. Add the "page not available" toast for missing factories.
4. Navigate to `index` after startup.
5. Fill in the per-page real-vs-unavailable port table for the 25 registered pages.
6. Decide for each of the 18 staff-visible missing pages whether to build it, hide it from the sidebar, or mark it as coming soon.
