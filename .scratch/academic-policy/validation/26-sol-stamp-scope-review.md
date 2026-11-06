# Sol follow-up: remaining profile stamp and scope integrity

Date: 2026-11-06. Repair delivery read/cancelled;73 files preserved in checkpoints/26-repair-return-20261106. This is source review, not a runtime exploit reproduction. Actor/new business checks, corrupt-old refusal, staged creation and real five-tab templates/selector improved. Historical authorization/backstop/DI remain unmerged.

## P1 actual generated times and audit fingerprints

The plan fixes a modified row's postStateHash/AfterJson at initial writeTime. DbContext.StampTimestamps overwrites Modified.UpdatedAt with a later clock reading; AuditSaveChangesInterceptor.Capture stamps it again even though StudentProfileData is not IAudited. Completion permits the later time and saves it, without requiring the audit fingerprint to describe that actual row. New-row validation also insists CreatedAt == initial writeTime, whereas DbContext unconditionally stamps added CreatedAt/UpdatedAt later. A legitimately advancing clock can therefore produce wrong evidence or reject a valid new row.

MovingClockValidatesTimeWindow advances50ms BEFORE calling CorrectAsync, then keeps the clock constant during the operation. It does not exercise the failing boundary. Add a clock that advances on each GetUtcNow and between save phases; for BOTH update and creation assert successful actual persisted row and AfterJson stateHash == ProfileCorrection.Fingerprint(that row), including real identity/timestamps.

Capture only genuinely generated key/time metadata AFTER independently validating all business values, under explicit UTC-millisecond/time-range/shared-stamp constraints. Preserve old CreatedAt/identity and exact actor. Do not demand that real stamping equals plan-construction time, adopt unchecked business values, suppress validation or fabricate evidence. Narrow staged saves for updates as well as creation may be justified. If a real authoritative stamp-binding hook is needed, provide precise parent hunks rather than directly editing shared stamping code or building a generic framework.

MatchesAudit for a new row currently deserializes updatedAt from the very audit.AfterJson being validated, then uses it to reconstruct the expected payload (returned line636). That field self-authorizes its own expected value. Freeze the permitted actual stamp separately and compare the complete derived payload byte-for-byte. No audit field may supply its own expectation.

## P1 exact scope remains partial

OtherTabState stores only Id/TabKey/DataJson/UpdatedAt/UpdatedBy, omitting StudentId/CreatedAt/DeletedAt and other mapped keys. RiskState stores only RiskScore/RiskLevel/UpdatedAt, omitting its actual Id/StudentId/code/year/CreatedAt/UpdatedBy/DeletedAt. SQL can alter omitted scalars without detection. Baseline/completion queries hide deleted tabs while final queries include them, so pre-existing deleted rows can also cause false scope failures. Freeze and compare ALL mapped relevant before-state consistently, including preserved deleted rows and exact row identities, without dumping sensitive payloads into audit/logs.

Only the prior audit COUNT is captured. Replacing/mutating prior evidence while preserving count and adding the one new audit is not rejected. Preserve prior audit identities/metadata in the relevant scope and require precisely the one new derived audit; a time window or count alone is not exact verification. Keep this module/audit boundary bounded, not a generic whole-database diff engine.

## Remaining gates and parent mechanical fixes

Parent added braces to two FormatFieldValue branches (IDE0011), the missing EF ChangeTracking import, and parameterized the new hostile SQL tests. The extra-audit fixture copies valid existing audit metadata via parameterized INSERT SELECT and asserts one injected row. No assertions/guards were weakened.27 test names/imports/actual fixture APIs were repaired separately;29 owns its active tests.

Normal full builds still fail while those new suites are integrated. The latest normal Infrastructure positive-package command did not reach execution: active29 tests referenced nonexistent Roles.StudentEditor, an App-only DI extension, wrong current-user/repository constructors and raw SQL analyzers; parent sent live coordination and repaired27's audit import. No new26 or package test pass is claimed, no stale no-build artifact/source override/suppression used. The profile correction port must independently refuse current/future/malformed years per its genuine-historical contract, including direct store access.

A narrow NEW backend/test continuation addresses these remaining stamp/scope cases, preserving the delivered rendered UI. Full normal build plus guarded historical26, package and print/history regressions remain parent-owned after source acceptance.
