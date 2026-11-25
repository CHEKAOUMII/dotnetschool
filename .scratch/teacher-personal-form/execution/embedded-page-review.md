# Teacher profile navigation revision

The user's latest instruction supersedes the earlier independent-window choice.
Teacher data now replaces the directory within `TeachersView`, inside the existing
application window. The separate teacher window/service were removed.

Returning refreshes the directory, retains search/filter/page settings, and
restores the displayed teacher's selection when that teacher remains on the page.
The page owns/disposes its workspace. Its navigation dirty guard includes pending
annual-form and core-editor changes. Failed teacher switches clear the previous
identity and retain a working retry path.

Validation:

- Solution build succeeded with zero warnings/errors.
- Final related App tests: 268 passed (teachers, production composition, view
  smoke checks in both themes, and architecture rules).
- Document tests rerun after emitting both review samples: 7 passed.
- Headless populated-view check: all five tabs passed layout/binding checks.
- FlowDocument personal form: two full-width pages at both 793.7 x 1122.5 and
  740 x 1060 DIP printable areas.
- The synthetic comprehensive card and personal-form PDFs each contain two A4
  pages. All pages were rendered and inspected; no text blocks lie outside the
  page bounds. Samples: `sample-teacher-card.pdf`, `sample-personal-form.pdf`.

Interactive verification remains pending. Both node_repl and cua_repl failed
before obtaining any app/window state, including after reset and after the user
closed the school app:

`failed to write kernel assets: The system cannot find the path specified. (os error 3)`

No live-app navigation, native print-preview interaction, or hardware printing is
claimed. Restoring the Computer Use runtime is required to complete those checks.
