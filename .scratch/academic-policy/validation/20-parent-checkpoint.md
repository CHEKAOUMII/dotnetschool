# Parent checkpoint before issuance continuation

Date: 2026-11-05. Ticket20 remains incomplete; no acceptance of the former delegate's terminal holding message.

The retained OpenCode source contains frozen content/session frames, authorized cycle-scoped store methods, history integrity checks and print lifecycle changes. Parent reviewed it and repaired concrete failures; a new continuation must preserve these repairs and finish the actual requirements in issue20 rather than rebuilding the same architecture.

## Parent repairs retained in current source

- CalculationIssuanceGuard reads actual persisted database values, refuses missing rows/soft or hard deletion/terminal reopening, and checks ALL frozen mapped fields even when OriginalValues or IsModified are forged. Comparison uses EF provider conversion so the existing millisecond UTC storage precision does not falsely reject a valid preparation containing sub-millisecond DateTime values.
- Three storage test fixture StudentName headers now match their actual academic snapshot, without weakened assertions. All7 existing migrated issuance storage cases pass after those repairs.
- ProfilePrintPreviewFrame.MatchesCurrent validates actual actor/cycle/roles/capability and requires the exact nonnull generation stamp with a real ICorrectionSession. Logged-out Current getters are handled as refusal. Coordinator performs a fresh final check after awaiting the school-year provider, and legacy contexts without generation proof cannot submit through a real session.
- StudentProfilePrintService.PreparePreviewAsync is the actual production render seam: capture before identity-store await; revalidate after it and again before showing a window; render frozen content. A previous comment claiming this check existed was insufficient.
- Five new ProfilePreviewSessionTests exercise the actual preparation seam with a deferred identity store: switch-away/back, same-ID login, role change, logout during await, and mutation of the original subject dictionary. The rendered content and recorded snapshot retain the captured mark.
- The coordinator no longer substitutes `standard` when calculation policy is missing. IssuanceFreeze now treats a nonblank profile with no averages as incomplete, preserving provisional printing. The new missing-policy regression first failed because frozen reconciliation erased this flag; it now passes with null rule/algorithm evidence. No missing ministry revision is invented.

## Latest parent checks

Normal Release solution build passes with0 warnings/errors. App filter StudentProfile|ProfilePreviewSessionTests|GradeCorrectionUi|GradesSheets:99 passed,0 failed/skipped. Complementary StageRules|GradesResultsViewModelTests|ImportCenterFetMappingTests:68 passed. Guarded migrated Infrastructure grade/FET/issuance filter:27 passed (10+10+7),0 failed/skipped. Application Grades|Fet|ImportPipeline:229 passed. Exact commands are in validation/21-historical-grade-correction.md.

These counts are bounded evidence, not proof that all20 acceptance scenarios are implemented/tested. Finish/document actual nonblank data/document year consistency, authenticated preparation attribution, cycle/role history boundary, corrupt snapshot handling, exact output/key and click behavior, and honest cancellation/failure before/after spool submission. Preserve useful historical/blank/legacy/provisional print. Test-only or old low-level port APIs must not be mistaken for the production authorized application boundary. No generic academic bypass, raw personal tab storage, gratuitous schema changes or duplicate framework.

The grade implementation is now finished, so previous instructions to hold builds pending21/25 no longer apply. Build ownership for the next wave belongs to20;22 is source/test-code only until parent validation. FET review changes no production/test source.
