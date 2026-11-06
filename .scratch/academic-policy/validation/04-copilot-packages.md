# Package lane: partial delivery

## Outcome

The interrupted pure codec and preview were reviewed and hardened, but tickets 04
and 10 are **not complete**. There is still no production package import, export,
restore, revision-policy persistence, or runtime consumption. No migration was
created, and no existing correction or publication guard was changed. Do not treat
the codec as authorization to publish a package.

## Changes in this continuation

The package directories were absent from the captured baseline and already
existed as untracked files from the interrupted lane. This continuation changed:

- `dotnet\src\Pencil2.Application\StageRules\Packages\RulePackageValidationContext.cs`
- `dotnet\src\Pencil2.Application\StageRules\Packages\RulePackageDiagnostic.cs`
- `dotnet\src\Pencil2.Application\StageRules\Packages\RulePackageReader.cs`
- `dotnet\src\Pencil2.Application\StageRules\Packages\RulePackageWriter.cs`
- `dotnet\src\Pencil2.Application\StageRules\Packages\RulePackageResult.cs`
- `dotnet\src\Pencil2.Application\StageRules\Packages\RulePackagePreview.cs`
- `dotnet\src\Pencil2.Application\StageRules\Packages\RulePackageModel.cs`
- `dotnet\src\Pencil2.Application\StageRules\Packages\RulePackageCodec.cs`
- `dotnet\tests\Pencil2.Application.Tests\StageRules\Packages\PackageTestData.cs`
- `dotnet\tests\Pencil2.Application.Tests\StageRules\Packages\RulePackageCodecTests.cs`
- `dotnet\tests\Pencil2.Application.Tests\StageRules\Packages\RulePackagePreviewTests.cs`
- `dotnet\tests\Pencil2.Application.Tests\StageRules\Packages\RulePackageValidationTests.cs`
- This report and tickets 04 and 10.

Concrete level/stream pairs now require an association supplied with the
destination catalog; wildcard keys remain supported. Empty band lists now fail
with a diagnostic instead of reaching serialization with null grading; the
20-band limit is enforced and diagnostics retain original input indexes after
sorting. Invalid year zero and non-20 grading scales are rejected. The schema
version diagnostic points to `$.schemaVersion`. Composite keys escape delimiters
in previews and use length-prefixed duplicate detection. Successful parses capture
canonical JSON and its SHA-256 separately from the returned model, whose
collections are read-only wrappers. Manually constructed models can still contain
mutable collections and are not validated merely by serialization.

The current database has no level-to-stream association table. Existing rule-gap
logic in `EfReferenceDataService.BuildRuleContextsAsync` associates a stream with
the longest active level-code prefix; the editor's Qualifiant check also uses
prefixes. A future production caller must obtain and validate its association
collection from the fresh destination catalog and must fail closed when it
cannot establish a concrete pair. Do not treat independently valid level and
stream codes as evidence of an association.

## Current codec API

- Construct `RulePackageValidationContext(schoolYear, cycleCode, levelCodes,
  streamCodes, subjectCodes, levelStreams)`, where `levelStreams` contains
  `RulePackageLevelStreamAssociation(levelCode, streamCode)` entries for
  concrete pairs.
- `RulePackageCodec.Parse(json, context)` returns `RulePackageResult`: `Ok`,
  `Package`, `ContentHash`, `CanonicalJson`, and `Diagnostics`. Invalid caller
  contexts throw; package errors return diagnostics and no package/hash/content.
- `RulePackageCodec.Serialize(package, indented = false)` and
  `RulePackageCodec.ContentHash(package)` serialize/hash a model. These methods
  do not validate manually constructed models.
- `RulePackagePreviewBuilder.Build(oldPackage, newPackage)` produces a
  deterministic value diff and the incoming model hash. It is not a commit token.

The following is a synthetic custom example, **not an official policy**; its
round-trip is covered by `DocumentedCustomExampleParsesAndRoundTrips`. The
destination catalog must contain its codes and the 2BAC/2BACSP association.

```json
{
  "schemaVersion": 1,
  "algorithm": "pencil2.stage-rules/current-v1",
  "schoolYear": "2026/2027",
  "cycleCode": "secondary_qualifiant",
  "applicability": {"effectiveFrom": "2026-08-01", "effectiveTo": "2027-07-31"},
  "source": {"kind": "custom", "memoRef": "example-only"},
  "grading": {
    "passMark": 10, "scaleMax": 20,
    "mentionBands": [{"key": "all", "label": "Example", "min": 0, "max": 20}],
    "commentBands": [{"key": "all", "label": "Example", "min": 0, "max": 20}]
  },
  "coefficients": [{"levelCode": "2BAC", "streamCode": "2BACSP", "subjectCode": "MATH", "coefficient": 1, "source": "custom"}],
  "examCounts": [{"levelCode": "2BAC", "subjectCode": "MATH", "examCount": 1, "source": "custom"}],
  "weights": [{"subjectCode": "MATH", "examWeightBps": 10000, "activityWeightBps": 0, "source": "custom"}]
}
```

## Actual validation

```powershell
dotnet test .\dotnet\tests\Pencil2.Application.Tests\Pencil2.Application.Tests.csproj -c Release --no-restore -m:1 --filter 'FullyQualifiedName~StageRules.Packages' -v:q
```

Final run: **127 passed, 0 failed, 0 skipped**. This command builds the
Application test project normally; it does not exercise SQLite, UI, publication,
or runtime policy. An earlier run failed on this lane's CA1711 type name and a
concurrent `FetSectionMappingService.cs` CA1859 analyzer error. The type was
renamed; the concurrent file was not edited, and the final normal run passed.
No analyzer suppression, test skipping, source replacement, or live database was
used.

## Acceptance gaps and integration constraints

- No UI file selection, diff confirmation, package publication, export, or
  restore-as-new-revision exists. A caller must bind the captured canonical
  content, hash, actor/session, year, cycle, and expected revision; at commit it
  must reparse against a freshly loaded catalog and recheck authorization,
  destination, and revision before a single atomic successor publication.
- No migration 0022, persisted applicability/source/algorithm/policy metadata,
  cloned policy, or migrated SQLite tests were added. Existing published
  revisions and the six-operation `RuleCorrectionPlan` were not broadened.
- The runtime still uses existing fixed thresholds; default-codec parity is not
  evidence of changed-policy grading. Official-export gating and durable
  issuance remain unchanged and unproven for imported policies.
- The codec can represent optional local `absenceRisk` parameters, but no
  production package operation applies them. Any future publication path must
  reject that section until it is safely wired to actual local analytics; it
  must never describe it as a ministry sanction policy.
- Historical package writes have no exact correction adapter and must remain
  denied. The six rule-editor correction operations do not authorize a package.
  No shared guard integration snippet is supplied because no exact package
  effects have been implemented or verified.
- No migrated SQLite/UI atomicity, stale-context, export/restore, runtime
  changed-policy, or full-solution validation was run by this lane. Parent's
  earlier focused results do not prove these missing scenarios.
