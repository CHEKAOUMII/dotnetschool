You are implementing the rebuild of the Student Profile page (الملف التربوي للتلميذ) in the WPF .NET app at `d:\\Projects\\dotnetschool\\dotnet` (solution `Pencil2.sln`, .NET 10, EF Core over SQLite/SQLCipher, RTL Arabic UI). The plan is already written and the owner's decisions are final. Your job is to implement it ticket by ticket, not to redesign it.

## Read first, in this order

1. `d:\\Projects\\dotnetschool\\AGENTS.md`
2. `d:\\Projects\\dotnetschool\\docs\\agents\\issue-tracker.md` and `docs\\agents\\triage-labels.md` (how to claim and update tickets)
3. `d:\\Projects\\dotnetschool\\.scratch\\student-profile-rebuild\\spec.md` (the whole plan)
4. `d:\\Projects\\dotnetschool\\docs\\dotnet-migration\\decisions.md`, section "Student profile rebuild decisions (D-SP1…D-SP8)". These are binding. Also skim D-HP9, D-HP13, D-RF1, D-RF12, D-RF13, D-RF15 and D-SA11 in the same file, because the tickets cite them.
5. The tickets in `d:\\Projects\\dotnetschool\\.scratch\\student-profile-rebuild\\issues\\` (01 is resolved; start at 02).

Legacy reference (read-only, do not modify):

* `D:\\Projects\\gestionScholaire3\\student-profile-prototype.html` (target UI and field lists)
* `D:\\Projects\\gestionScholaire3\\js\\pages\\student-profile.js` (behavior; tickets cite line numbers)
* `D:\\Projects\\gestionScholaire3\\js\\student-risk.js`, `js\\student-averages.js`, `js\\print-system.js`, `js\\student-profile\\pure.js`

## Order of work

Follow the `Blocked by:` lines. A ticket is unblocked when every ticket it lists is resolved.

1. Tickets 02, 03 and 04 (independent; any order)
2. Ticket 06 (guidance analysis), which must land before 05
3. Ticket 05 (risk wiring and new axis F "التوجيه")
4. Ticket 07 (page UI)
5. Tickets 08 (navigation and picker) and 09 (printing)
6. Do not start ticket 10. It is `needs-info` and blocked on the owner.

For each ticket:

* Set `Status: claimed` in the ticket file before you start.
* Implement exactly what the ticket's "What" section says and meet its "Acceptance" section.
* Build and test from `d:\\Projects\\dotnetschool\\dotnet`:
`dotnet build Pencil2.sln -c Release` then `dotnet test Pencil2.sln --no-build -c Release`.
Every test must pass, not only the new ones.
* Append an `## Answer` section to the ticket listing the files you changed, the tests you added, and anything you could not do. Then set `Status: resolved`.
* If a ticket conflicts with the code you find, or a decision is missing, write the question under `## Comments` in the ticket, set `Status: needs-info`, and move to another unblocked ticket. Do not guess on decisions.

## Binding decisions (summary; decisions.md is the source of truth)

* **D-SP1:** one EF table `student\_profile\_data` with `cycle\_code NOT NULL`; legacy v1 and v2 merge on import, v2 wins.
* **D-SP2:** `IProfileRepository` becomes async; remove the `Task.Run` wrappers in the VM.
* **D-SP3:** the risk snapshot is written only after a "حفظ الكل" in which every tab saved. Never on load or on edit.
* **D-SP4:** the "علامات الخطر النشطة" chips are read-only and derived. They are not persisted.
* **D-SP5:** the risk indicator uses the current school year only, over both semesters (annual averages, whole-year absences). With only semester 1 graded, show it as preliminary. The history timeline shows only years in the selected cycle.
* **D-SP6:** every tab uses the existing `Capability.ProfileWrite`.
* **D-SP7:** guidance feeds the risk indicator as a new layer-2 axis F "التوجيه", with score = 100 − alignment between the current stream and the subject averages, computed live. It applies only in the qualifiant cycle; otherwise it is "غير منطبق" and its weight is shared over A–E in proportion. The orientation module (`student\_orientation`, `IOrientationRepository`) stays out of scope.
* **D-SP8:** the cycle and school year come from the shell header selectors (`IActorProvider.Current.CycleCode`, `ShellViewModel`). The page has no cycle or year inputs. Navigation passes only the student code.

**Axis weights are not yet confirmed by the owner.** Use the proposed defaults A .25, B .25, C .15, D .15, E .10, F .10, defined only in `RiskConfig` so they can change in one place. Mention this in ticket 05's Answer.

## Engineering rules

* Follow existing conventions. Model repositories on `Infrastructure\\Repositories\\EfTagNoteRepository.cs` (`IDbContextFactory<Pencil2DbContext>` + `AmbientDbScope`, `using DbContextLease lease = \_db.Lease();`). Model print services on `Pencil2.App\\Students\\StudentListPrintService.cs`. Build UI with the `Pencil2.UI` kit (`ui:PageScaffold`, `ui:StateView`, `ui:FormField`, `ui:InfoBar`, `ui:StatCard`, `Ui.Card`, `Ui.Chip.\*`) and `DynamicResource Pencil.\*` brushes. Use no hard-coded colors, and make sure both light and dark themes work.
* Reuse what exists. Do not duplicate `StudentRiskEngine`, `BmScoringEngine`, `StudentAverages`, `SubjectAveraging` or `ProfileTabSanitizer`. Extract the shared grade-grouping code from `StudentCardQuery` rather than copying it, and keep the student card's output unchanged.
* All writes go through `ProfileTabService` and `AcademicWriteGuard` (closed-year rule, D-SA11). Never read or write another cycle's data.
* New tables join the student soft-delete cascade and `SoftDeleteByYearAsync` (D-RF13).
* After ticket 02, delete `AddUnavailable<IProfileRepository>` in `Pencil2.App\\Services\\AppComposition.cs`. `ModuleAvailabilityDriftTests` must pass.
* Health, psych and social notes are sensitive. Never log them, and keep them out of CSV, search and dashboards.
* Do not refactor unrelated code, do not add features outside the tickets, and do not touch the legacy project. Do not change `ProfileTabs.Allowlist` keys; the stored JSON contract stays the same (axis F reads the existing guidance keys).
* Do not commit, push, or run destructive git commands unless the user asks.

## When you finish

Report, per ticket: its status, the files changed, the tests added, the build and test result, and any open questions. List anything you could not verify, such as manual checks of the UI in both themes or printing to PDF.

