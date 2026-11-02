# Pencil2 desktop UI test report

Date: 2026-10-28. Environment: Windows, existing Debug build (`Pencil2.App.exe`), existing local database, admin account. The app launched and sign-in succeeded. The dashboard showed 877 students and 23 classes; teacher-related pages showed no imported teachers in the selected context.

## Coverage and limits

This is a partial functional audit, not a completed test of every button. Windows UI Automation opened all 23 sidebar pages listed below and captured their visible control trees. It invoked 31 enabled load, refresh and filter-reset button instances (including repeated controls). Invocation returned without an automation error; this alone does not establish correct data, persistence, or completion of each asynchronous operation. The dashboard and login were also inspected. No exhaustive visual, keyboard, validation, print, export or end-to-end verification was performed.

The database already contains records. Save, delete, bulk update, import, account creation and similar potentially persistent operations were not executed. File picker, printing, exports, individual row actions, dialogs and controls revealed only by data or selection remain untested. Disabled controls were not invoked. A disposable copy of the database and representative import files are needed to complete the requested button-by-button audit safely. No conclusion of correctness should be inferred for untested controls.

Pages opened: student list, student files, registration, student movements, student status; daily attendance, weekly attendance, student absences, absence correspondence, absence analysis; exam invigilation; grade entry and student results; teacher list, inspectors, performance, staff attendance, daily report and replacement sessions; school settings, import center, users and reference data.

## Findings

### P1 — School orientation import is unavailable

**Reproduce:** Open Settings and Administration → Import Center. The School Orientation card says `وحدة التوجيه غير متوفرة بعد.` (the orientation module is not yet available). The card is explicitly disabled in `dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.cs` near line 560. Users cannot import the described student choices, guidance and council records through this card. Implement the module and its import pipeline, or remove the advertised card until it is available. This is a known missing feature, not a claim that another workflow is broken.

### P2 — Cycle selector has no accessible name

**Reproduce:** Inspect the top-bar `CycleSwitch` using Windows UI Automation: its Name is empty, although the adjacent visual text says `السلك`. The adjacent school-year selector has an explicit automation name. `dotnet/src/Pencil2.App/Shell/ShellWindow.xaml` near line 187 does not associate the cycle label with the combo box or set its automation name. Screen-reader users may not know what the selector controls. Associate the label or provide a localized `AutomationProperties.Name`, then verify with a screen reader.

### P3 — Calendar button is announced in English in the Arabic interface

**Reproduce:** Open Daily Attendance and inspect the date picker button: Windows UI Automation reports `Show Calendar`. This is an English default in an otherwise Arabic interface and may confuse Arabic screen-reader users. Localize the date-picker button's accessible name and check other date pickers for the same default. The observation is limited to the accessible name; visual text was not assessed.

## Next steps

1. Set up an isolated copy of the current database and representative files for each supported import format; confirm a baseline and restore it between destructive scenarios.
2. Exercise every enabled control, including row-specific actions, dialogs, validation, save, delete, import, print and export; verify resulting database state and files, not just button invocation.
3. Recheck orientation availability and accessible names after fixes; complete a visual and keyboard pass at supported window sizes.
