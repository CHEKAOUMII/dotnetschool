# Properties.PublishProfiles

## Overview

MSBuild publish profile configuring deployment targeting 64-bit Windows environments (`Pencil2.App.Properties.PublishProfiles`).

## Interface

- `[win-x64.pubxml]` — MSBuild publish profile for `win-x64` self-contained ReadyToRun desktop deployment.

## Invariants

- `[win-x64.pubxml:TargetFramework]` — Configured for `net10.0-windows` with `RuntimeIdentifier` set to `win-x64`.
- `[win-x64.pubxml:SelfContained]` — Enforces `SelfContained=true`, `PublishReadyToRun=true`, `PublishSingleFile=false`, and `PublishTrimmed=false`.

## Side Effects

- None

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
