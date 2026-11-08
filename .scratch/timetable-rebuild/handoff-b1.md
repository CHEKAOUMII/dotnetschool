# B1 partial handoff

The display teacher selector updates TeacherTab.SelectedTeacher using the canonical key, including after activation. This is partial, not a completed editing workflow. No regression tests were added.

Current-source dotnet build dotnet/src/Pencil2.App/Pencil2.App.csproj --no-restore failed with IDE0008 at TimetableViewModel.cs:871 and TimetableRedistributionViewModel.cs:565. Neither is in the added lines. No UI verification was performed.

Remaining B1: expose a role- and busy-aware teacher editor grid and toolbar, dialog operations, selection and confirmed clear, move preview and drag/drop, shortcuts, changes/history, and Save/Discard/Stay across all exits. Add behavioral tests and verify current source. Review selector synchronization under catalog refresh and workspace replacement.

B2 remains queued: grade-sync and redistribution UI integration and final output facade integration, alongside tickets 07–08. Preserve handoff-b.md.
