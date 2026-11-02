# 08 Navigation, student picker and entry points

Status: resolved
Blocked by: 07
Spec: ../spec.md §7 (1, 2, 7), §9

## What

1. Add a typed navigation parameter (for example
   `NavigateAsync(pageId, object? parameter)` plus an `INavigationTarget`
   with `OnNavigatedToAsync(parameter)`), or the existing equivalent if one
   exists. Pass `StudentProfileRequest(StudentCode)` only. Year and cycle come from the shell header (D-SP8).
2. Replace the `CurrentViewModel` cast in
   `StudentsListViewModel.NavigateToProfileAsync` with that parameter. Wire
   `StudentCardViewModel.FullProfileRequested` the same way.
3. Without a parameter (sidebar entry), show a `ui:SearchBox` picker over
   the current year's students (port of `showNoStudentState`).
4. Header switch: when the user changes السلك or السنة الدراسية in the shell
   header, reload the same student in the new context. If the student is not
   enrolled there, show the picker with "التلميذ غير مسجل في السلك أو السنة
   المحددين". Remove the `CycleCode` property and its test.
5. العودة returns to the previous page and goes through the dirty prompt
   (D-RF15).
6. Find out why the screenshot shows three identical toasts for one open,
   and make sure one failure raises one toast.

## Acceptance

- VM tests: a parameter loads that student; no parameter shows the picker;
  back with unsaved edits prompts; a header cycle switch reloads the student
  or shows the picker when the student is missing.
- `StudentsListViewModel` tests updated for the new navigation call.

## Comments

- Review follow-up: Back is disabled when there is no previous page.
  The Release build and full suite passed (2812 tests).

## Answer

- Added typed profile navigation and previous-page navigation in `Navigation/Navigation.cs`; updated `Shell/ShellViewModel.cs`, `Students/StudentsListViewModel.cs`, `Students/StudentCardViewModel.cs` and `Students/Views/StudentCardDialog.xaml.cs`. Updated the profile view model and view with a year-scoped student picker, context refresh and Back action; removed the profile cycle property.
- Updated `StudentsListViewModelTests.cs`, `NavigationGuardTests.cs`, `ShellViewModelTests.cs` and profile VM/view tests. They cover the student-only parameter, picker and missing enrollment, cycle refresh, dirty Back confirmation, and one toast for one failed activation.
- Release build passed with no warnings; full Release suite passed: 53 domain, 1405 application, 604 infrastructure and 744 app tests.
- The historical cause of the three identical toasts in the screenshot could not be established from the available code. Profile loading now has one shell activation path, and a regression test verifies that one activation failure raises one toast. Interactive verification against the original scenario was unavailable because the computer-control runtime failed to initialize.
