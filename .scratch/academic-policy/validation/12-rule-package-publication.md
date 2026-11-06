# Ticket 12: rule-package publication backend

The registered backend previews validated current-year packages against fresh
catalogs and the active rule revision, then publishes a reviewed package as an
atomic successor. The transaction includes the package audit entry and profile
assignment rebindings. It clones all cycles, including tombstones, and replaces
only the selected cycle's active rule rows and policy. Empty coefficient, count,
or weight arrays replace that entire row category with no active rows; they are
not merged with old values. An earlier export is restored through the same
preview and successor-publication path, leaving the earlier revision unchanged.

## UI-callable API

`Pencil2.Application.StageRules.Packages.IRulePackageService` is registered by
`ReferenceDataComposition`:

- `PreviewAsync(schoolYear, cycleCode, json, ct)` returns a
  `RulePackageReview` with a one-shot `Token`, deterministic `Preview`,
  `Diagnostics`, and `LegacyPolicyUnavailable`. Invalid or unsupported input
  has no token. Preview is a current-year write preparation and requires the
  selected session year, authorized role, and actor cycle.
- `PublishAsync(token, reason, ct)` consumes the token and returns the new
  rule-set ID. The reason is mandatory. A failed publication consumes the
  token; preview again to retry.
- `Cancel(token)` discards a pending token.
- `ExportAsync(schoolYear, cycleCode, ruleSetId, ct)` reads the active revision
  when the ID is null, otherwise the selected active or closed revision in
  that year. It returns revision identity, `CanonicalJson`,
  `LegacyPolicyUnavailable`, and validation `Diagnostics`.

The opaque token is process-local, not a serialized caller-provided validation
result. It captures canonical content and hash, the expected source ID and
revision, actor, complete correction-session stamp, destination and catalog
fingerprint. Publication reparses the captured content against freshly loaded
catalogs and rechecks role, year, cycle, session, catalog, and active revision
inside its transaction. The session is checked again immediately before commit;
there is no lock preventing a session change after that final check.

Level/stream associations use the existing active-catalog longest level-code
prefix inference. An unknown concrete pair is rejected. `absenceRisk` is
rejected until its analytics consumer exists. Historical and future package
writes are denied, including within a rule-editor correction scope.

## Policy and legacy behavior

Migration `20261105101510_0022_RuleCyclePolicies` adds one filtered-unique
active policy per rule-set and cycle. It persists algorithm, applicability,
source metadata and grading parameters/bands, not the full package. Existing
coefficient, count and weight tables remain authoritative. Existing
editor/seed successor publications clone policy rows unchanged. Persisted
published policies cannot be changed, appended or deleted through the EF
save backstop. The historical rule-editor plan permits only exact policy
clones, not package policy changes.

A revision with no policy is explicitly legacy: export returns
`LegacyPolicyUnavailable = true` and no package rather than fabricating
applicability or source metadata. Preview still compares existing rule rows
and presents the incoming policy as additions. Export of a revision with
policy rebuilds the package from stored rows and validates it against the
fresh catalog. If the stored data cannot be represented under that catalog,
it returns diagnostics and no canonical JSON instead of silently changing it.
Export never provisions or mutates historical data.

`RulePolicyWriteGuard` is called separately from both `Pencil2DbContext`
save overrides and checks the current and original rule-set years, including
noncurrent writes when no calendar snapshot accessor is installed. It permits
noncurrent policy writes only when the existing confirmed
`RuleCorrectionPlan` recognizes an exact clone. The present shared
`ClosedYearBackstop` already validates all effects for an active rule
correction; **no additional hook in that shared file is required**. The parent
must preserve both `RulePolicyWriteGuard.ThrowIfBlocked(this, _snapshotAccessor,
_clock)` calls and the shared backstop's confirmed-effect validation when
integrating concurrent changes.

## Files changed in this implementation

- `dotnet\src\Pencil2.Application\StageRules\Packages\IRulePackageService.cs`
- `dotnet\src\Pencil2.Infrastructure\Data\StageRules\EfRulePackageService.cs`
- `dotnet\src\Pencil2.Infrastructure\Data\StageRules\EfRulePackageService.Storage.cs`
- `dotnet\src\Pencil2.Infrastructure\Data\StageRules\RuleCyclePolicy.cs`
- `dotnet\src\Pencil2.Infrastructure\Data\StageRules\RulePolicyWriteGuard.cs`
- `dotnet\src\Pencil2.Infrastructure\Data\StageRules\RuleRevisionPublisher.cs`
- `dotnet\src\Pencil2.Infrastructure\Data\StageRules\PublishedRuleRowGuard.cs`
- `dotnet\src\Pencil2.Infrastructure\Data\StageRules\RuleCorrectionPlan.cs`
- `dotnet\src\Pencil2.Infrastructure\Data\StageRules\EfReferenceDataService.cs`
- `dotnet\src\Pencil2.Infrastructure\Data\Pencil2DbContext.cs`
- `dotnet\src\Pencil2.Infrastructure\Migrations\20261105101510_0022_RuleCyclePolicies.cs`
- `dotnet\src\Pencil2.Infrastructure\Migrations\20261105101510_0022_RuleCyclePolicies.Designer.cs`
- `dotnet\src\Pencil2.Infrastructure\Migrations\Pencil2DbContextModelSnapshot.cs`
- `dotnet\src\Pencil2.App\Services\ReferenceDataComposition.cs`
- `dotnet\tests\Pencil2.Infrastructure.Tests\StageRules\RulePackagePublicationTests.cs`
- `dotnet\tests\Pencil2.App.Tests\StageRules\HistoricalRuleCorrectionUiTests.cs`
- `.scratch\academic-policy\issues\12-rule-package-publication.md`

The shared worktree includes previous and concurrent changes; this list does
not claim ownership of complete diffs in shared files. The model snapshot also
reflects model work already present before this migration; migration 0022
itself adds only the policy table and its index.

## Validation

Normal Release commands, without test skips, source substitutions, analyzer
suppression, or live database writes:

```text
dotnet test .\dotnet\tests\Pencil2.Application.Tests\Pencil2.Application.Tests.csproj -c Release --no-restore -m:1 --filter 'FullyQualifiedName~Packages' --logger 'console;verbosity=minimal'
127 passed, 0 failed, 0 skipped

dotnet test .\dotnet\tests\Pencil2.Infrastructure.Tests\Pencil2.Infrastructure.Tests.csproj -c Release --no-restore -m:1 --filter 'FullyQualifiedName~RulePackagePublicationTests|FullyQualifiedName~HistoricalRuleCorrectionTests|FullyQualifiedName~EfStageRuleSetStoreTests|FullyQualifiedName~HistoricalCorrectionTests|FullyQualifiedName~TeacherCorrectionTests' --logger 'console;verbosity=minimal'
108 passed, 0 failed, 0 skipped

dotnet test .\dotnet\tests\Pencil2.Infrastructure.Tests\Pencil2.Infrastructure.Tests.csproj -c Release --no-build --no-restore -m:1 --filter 'FullyQualifiedName~RuleProvisionerTests|FullyQualifiedName~ReferenceDataEndToEndTests' --logger 'console;verbosity=normal'
17 passed, 0 failed, 0 skipped

dotnet test .\dotnet\tests\Pencil2.Infrastructure.Tests\Pencil2.Infrastructure.Tests.csproj -c Release --no-build --no-restore -m:1 --filter 'FullyQualifiedName~ReferenceDataServiceTests' --logger 'console;verbosity=normal'
29 passed, 0 failed, 0 skipped

dotnet test .\dotnet\tests\Pencil2.App.Tests\Pencil2.App.Tests.csproj -c Release --no-restore -m:1 --filter 'FullyQualifiedName~HistoricalRuleCorrectionUiTests' --logger 'console;verbosity=minimal'
7 passed, 0 failed, 0 skipped
```

The migrated temporary SQLite tests compare rule rows and assignments before
and after 0021-to-0022 upgrade; cover empty replacement, cross-cycle stability,
policy clone and immutability, stale revision/catalog/session/role refusal,
invalid input, noncurrent direct-write refusal, audit rollback and retry,
session invalidation during publication, cancellation/replay, and
export/restore to a new revision. The App selection exercises production DI.

Earlier broader stage-rule selections were cancelled after continuing for
several minutes without a final result. One orphaned test host held the shared
output files, causing an `MSB3027`/`MSB3021` build failure; orphaned hosts from
the cancelled runs were stopped by PID. The focused commands above
subsequently completed successfully. A test-only culture analyzer error during
the final additions was corrected before the successful run.

Ticket 04 still requires package UI and runtime grading/analytics integration.
Historical package publication needs its own exact confirmed correction
adapter. Durable document issuance remains ticket 03; neither 04 nor 03 is
declared complete here.
