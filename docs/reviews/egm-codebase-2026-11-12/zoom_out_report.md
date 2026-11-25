# Stage 5 initial zoom-out report: partial results

Date: 2026-11-12.
Target: current working tree, including uncommitted dashboard changes, as recorded in [review scope](review_scope.md).
Execution mode: interactive.
Stage status: incomplete; execution on the requested model could not be verified.

## Source-verified findings from the retry

These two findings were returned by the architecture retry and independently checked by the parent through local source reads. They are implementation findings retained for a later critic stage, rather than evidence for a broad architectural rewrite. They apply to current uncommitted dashboard code. No runtime or test execution was performed.

### P5-01: Selecting a level forces enrollment to 100 percent

Severity: Major. Category: confirmed source-logic defect. Raw finding: ZO-R1-02.

At [DashboardViewModel.cs:591](../../../dotnet/src/Pencil2.App/Dashboard/DashboardViewModel.cs#L591), selecting a level assigns both total and active from match.TotalStudents. The same method at line 634 displays 100 percent enrollment whenever those values are equal and nonzero. [LevelBreakdown](../../../dotnet/src/Pencil2.App/Dashboard/JourneyModels.cs#L74) does not carry an active count.

The query's all-level calculation explicitly excludes dropout, not-enrolled, and expelled statuses from active enrollment at [StudentDashboardQuery.cs:76](../../../dotnet/src/Pencil2.App/Dashboard/StudentDashboardQuery.cs#L76), while its level aggregation at line 129 preserves no equivalent status count. Thus a selected level containing one active and one not-enrolled student has total=2, active=2, and a 100 percent badge instead of the 50 percent implied by the query's existing all-level definition.

Bounded next action: carry a status-aware active count through the level breakdown and use it when a level is selected. Preserve a single enrollment definition between the all-level and selected-level paths. Verify a mixed-status cohort when implementing the fix.

Counterargument and cost: the product may intend a different enrollment definition, but the present selected-level and all-level paths still disagree. Adding a count changes the breakdown contract and its callers. The parent did not resolve broader status vocabulary differences such as TransferredIn or Inactive.

### P5-02: Age-bar labels contradict the dashboard's cycle-aware range

Severity: Major. Category: confirmed source-logic inconsistency. Raw finding: ZO-R1-03.

[RebuildAgeBars](../../../dotnet/src/Pencil2.App/Dashboard/DashboardViewModel.cs#L720) recognizes secondary_qualifiant, displays an ordinary age range of 15–18, and supplies a cycle-dependent threshold to BuildAgeBars. However, at line 904, the age-bar label is computed by [DetermineLegalStatus](../../../dotnet/src/Pencil2.App/Dashboard/DashboardViewModel.cs#L928), which receives no cycle or threshold. It labels ages 15, 16, and 17 as delayed regardless of that range. [DashboardView.xaml:544](../../../dotnet/src/Pencil2.App/Dashboard/Views/DashboardView.xaml#L544) displays that label for the selected bar.

For example, inspecting a 16-year age bar in the qualifying-secondary cycle can show a delay label beneath the banner that includes age 16 in its ordinary range. This is an inconsistency within the interface; it is not a determination of legal or educational age policy.

Bounded next action: derive the summary, highlight, and selected-bar wording from a shared cycle-aware rule. Confirm the intended ranges with the product's existing domain policy rather than treating the raw reviewer's suggested ranges as established facts.

Counterargument and cost: exact educational age policy remains outside this source check. The wording could have a more specific intended meaning, but no such distinction is passed to the label function. A shared rule needs agreed semantics before changing the displayed classification.

## Other raw findings: disposition

- ZO-R1-01, database read gating: not validated by the parent. It needs a traced maintenance/read overlap and review of restore restrictions. Do not treat file errors or corruption claims in either raw report as established runtime behavior.
- ZO-R1-04, FET workspace notification: the parent confirmed notification occurs inside the unit-of-work callback, before the callback returns. The different-cycle path also starts an unawaited query. The parent did not trace ambient context propagation, commit failure, or query execution, so claims about a separate connection and observable rollback failures remain unverified.
- ZO-R1-05, level labels: the switch and fallback exist, but the parent did not trace actual imported/stored level codes and all cycles. This remains a candidate for the critic stage.
- ZO-R1-06, ratio geometry: do not apply the proposed deletion as written. Contrary to the raw report's broad dead-code claim, RatioBars is consumed by HasRatioData at [DashboardViewModel.cs:221](../../../dotnet/src/Pencil2.App/Dashboard/DashboardViewModel.cs#L221). Whether the separate geometry work can be removed safely requires tracing that property and view behavior.
- ZO-R1-07, static progress: not validated by the parent against intended product behavior. Retain as a candidate rather than a confirmed requirement violation.

## Execution limitation

The owner requested fresh reviewers through Claude using gemini-3.8-flash-high. That exact model appears in the provider catalog and was explicitly selected for both initial tasks. The completed initial architecture task nevertheless reported executedModel=gemini-3.8-flash-n.

The owner then explicitly requested another attempt with the same provider/model. Both retry tasks selected claudeAgent, model gemini-3.8-flash-high, and provider option effort=high. The completed architecture retry again reported executedModel=gemini-3.8-flash-n, in both task status and completed-thread metadata. The parent has not established whether those names are equivalent in the provider's mapping, and cannot claim that the requested model executed.

The first Inventive Catalyst was stopped, with interrupted observed. After the retry mismatch, cancellation of the second Inventive Catalyst was requested and acknowledged as cancel_requested. Its completion has not yet been observed. No third attempt, model switch, or replacement provider was started.

## Preserved evidence and next stage

- [Initial architecture response](skeptical_architect_raw.md), unchanged after its execution caveat.
- [Retry architecture response](skeptical_architect_retry_raw.md), unchanged after its execution caveat. Its trailing legacy-audit runbook text is not a review finding and does not authorize executing those instructions.
- [Review progress](review_progress.md), including task references and execution history.

The second completed independent Stage 5 report is missing, and execution on the requested model remains unverified. Stage 5 is incomplete. Stages 6–9 have not started. The provider mapping must be resolved, or the owner must authorize the reported model, before further delegated review. No normal Stage 5 advancement checkpoint has been reached.

Only review artifacts were written by the parent. Production files, pre-existing working-tree changes, and the unrelated existing report were preserved. No builds or tests were run. This is a partial static review, not an exhaustive audit or a readiness verdict.
