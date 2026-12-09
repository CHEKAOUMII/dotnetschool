# Timetable redistribution row status remediation plan

**Finding severity** · Low. The conflict banner reports the blocking reason and Apply rejects the batch. The defect is the `صالح` (“valid”) label on pending rows when the proposed redistribution cannot be applied. This plan covers the row status wording and its regression tests. [Validation preview](../../dotnet/src/Pencil2.App/Timetable/TimetableRedistributionViewModel.cs#L781) · [Apply guard](../../dotnet/src/Pencil2.App/Timetable/TimetableRedistributionViewModel.cs#L870)

## Reproduce the defect

The school rule `منع الفراغات داخل نصف اليوم` makes internal half-day gaps blocking. The default policy treats them as warnings. Use distinct sections and rooms so the examples isolate the gap rule. [School rule control](../../dotnet/src/Pencil2.App/Timetable/Views/TimetableView.xaml#L245) · [Policy default](../../dotnet/src/Pencil2.Application/Timetable/TimetableValidationPolicy.cs#L17)

| Case | Monday morning baseline | Pending changes | Current result |
| --- | --- | --- | --- |
| Shared target teacher | A teaches Maths in C1 at H1. B teaches Maths in C2 at H3. An eligible Maths teacher T has no lessons. | Assign both rows to T. | The batch is rejected for T’s H2 gap. Both pending rows can read `صالح`. |
| Gap left on the original teacher | A teaches three separate Maths activities in C1, C2, and C3 at H1, H2, and H3. An eligible Maths teacher T has no lessons. | Reassign only the C2 activity at H2 to T. | The batch is rejected for A’s H2 gap. The pending row can read `صالح`. |

The validator reports a teacher gap with the teacher key, day, half-day, and slot. It supplies neither activity ID. `AnnotatePendingAssignments` can fall back to the target teacher key when exactly one pending row targets that key. The shared-target case disables that fallback, and the original-teacher case reports a different key. Both reach the `صالح` fallback. [Gap construction](../../dotnet/src/Pencil2.Application/Timetable/TimetableValidator.cs#L832) · [Row attribution and label](../../dotnet/src/Pencil2.App/Timetable/TimetableRedistributionViewModel.cs#L821)

## Target behavior

Use `راجع تعارضات التوزيع` (“See redistribution conflicts”) when a rejected batch would otherwise label a pending row `صالح`. The text directs the operator to the banner without attributing a teacher-wide gap to a specific row. Applying this rule to every otherwise-valid pending row also covers gaps on original teachers. A narrower rule would need to infer which original and target teachers and half-days each pending row affects. [Grid status column](../../dotnet/src/Pencil2.App/Timetable/Views/TimetableRedistributionView.xaml#L256) · [Conflict banner](../../dotnet/src/Pencil2.App/Timetable/Views/TimetableRedistributionView.xaml#L149)

| Row state | Status text | `HasConflict` |
| --- | --- | --- |
| No pending reassignment | Empty | `false` |
| Directly attributed blocking conflict | Existing conflict message | `true` |
| Pending reassignment with a specialty warning and no directly attributed conflict | Existing specialty warning | `false` |
| Other pending reassignment in a rejected batch | `راجع تعارضات التوزيع` | `false` |
| Other pending reassignment in an accepted batch | `صالح` | `false` |

## Implementation steps

1. Add focused coverage to `TimetableRedistributionInteractionTests`. Reuse `Fixture` with its default real `TimetableValidator`. Initialize the workspace with the scenario’s baseline and `TimetableValidationPolicy` set to `ViolationSeverity.Blocking` for internal gaps. Passing the policy into `TimetableWorkspace.Initialize` starts with the strict policy on a clean workspace. [Test fixture](../../dotnet/tests/Pencil2.App.Tests/Timetable/TimetableRedistributionInteractionTests.cs#L608) · [Workspace initialization](../../dotnet/src/Pencil2.Application/Timetable/TimetableWorkspace.cs#L58)
2. For the shared-target case, select the first target and assert `صالح`. Select the second target and assert that both pending rows show the neutral message with `HasConflict == false`. Assert that the banner reports the H2 gap and `ApplyBatchAsync` returns `false` with a clean workspace. Clear the second selection and verify that the first row returns to `صالح`, the cleared row has empty status, and the banner clears. [Selection and preview](../../dotnet/src/Pencil2.App/Timetable/TimetableRedistributionViewModel.cs#L755)
3. For the original-teacher case, select T for H2. Assert that the banner identifies A’s H2 gap and the pending row shows the neutral message with `HasConflict == false`. Verify that Apply rejects the batch and the draft still has A teaching H2. [Apply guard](../../dotnet/src/Pencil2.App/Timetable/TimetableRedistributionViewModel.cs#L879)
4. In `AnnotatePendingAssignments`, derive the fallback status from `result.Success` and use it in place of the current final `صالح` literal. Keep the directly attributed conflict message and the specialty warning ahead of that fallback. Use the existing `ValidationMessage` binding for display. [Status assignment](../../dotnet/src/Pencil2.App/Timetable/TimetableRedistributionViewModel.cs#L840) · [Text binding](../../dotnet/src/Pencil2.App/Timetable/Views/TimetableRedistributionView.xaml#L260)
5. Extend the existing unattributed-conflict test to assert the neutral status alongside the banner and false row flag. Use the existing overlap tests to check exact activity attribution, including the external-cycle ID case. Assert that a pending specialty warning still takes precedence over the generic status. [Unattributed blocker](../../dotnet/tests/Pencil2.App.Tests/Timetable/TimetableRedistributionInteractionTests.cs#L416) · [Local overlap](../../dotnet/tests/Pencil2.App.Tests/Timetable/TimetableRedistributionInteractionTests.cs#L357) · [Cross-cycle overlap](../../dotnet/tests/Pencil2.App.Tests/Timetable/TimetableRedistributionInteractionTests.cs#L393)

## Verification and acceptance

From the repository root, run the redistribution interaction tests and the validator’s strict-gap test.

```powershell
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj --filter FullyQualifiedName~TimetableRedistributionInteractionTests
dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj --filter FullyQualifiedName~InternalGapsWarningByDefaultStrictBlocksLeadingTrailingFreeAllowed
```

- [ ] Both gap scenarios show the neutral row status, explain the block in the banner, and leave the timetable draft untouched when Apply is attempted.
- [ ] A resolved batch returns remaining valid pending rows to `صالح`. Clearing a selection clears that row’s status.
- [ ] Directly attributed conflicts show their specific messages and retain their conflict styling. Specialty warnings retain their text.
- [ ] The existing batch-builder test still accepts unchanged baseline violations and rejects new or worsened blockers. [Baseline coverage](../../dotnet/tests/Pencil2.App.Tests/Timetable/TimetableRedistributionInteractionTests.cs#L434)
- [ ] In the WPF view, the Arabic status wraps legibly in the existing status column and the banner provides the reason for rejection. [Status column layout](../../dotnet/src/Pencil2.App/Timetable/Views/TimetableRedistributionView.xaml#L256)
