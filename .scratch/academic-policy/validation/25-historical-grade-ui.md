# Parent delivery — reachable grade correction UI

Date: 2026-11-05. Implemented directly by parent after the UI delegate also ended at planning. Canonical Status remains `ready-for-agent`.

The actual GradesSheetsView DataGrid now binds SelectedRow and exposes the separate historical correction toolbar/editor. Ordinary historical grid and Save remain read-only. The existing editor is wired to a freshly loaded authoritative GradeCorrectionSnapshot, with validated text input, justified absence, Arabic assessment label, explicit old/new warning and mandatory reason. Full session generation, actor/roles, selected row, destination/filter and proposed values are checked across asynchronous snapshot loading/confirmation. Reload, context changes and disposal invalidate the editor.

Production PageViewModelFactory/ActivatorUtilities resolves the existing correction service dependencies. A WPF-dispatcher test creates the real view, selects its real DataGrid row and invokes the actual toolbar command to reach the editor while the grid remains read-only. No new navigation framework or direct editable historical bulk rows were introduced.

`GradeCorrectionUiTests` contributes21 cases; together with17 existing GradesSheets cases,38 UI cases pass. The final normal App run includes those38 within99 passing profile/preview/grade cases. The real persisted backend contributes10 passing migrated guarded SQLite cases. Exact source changes, commands, results and scope limitations are in [21-historical-grade-correction.md](21-historical-grade-correction.md). This UI slice is integrated with21; it does not imply whole academic-policy completion.
