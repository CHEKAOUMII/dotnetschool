# Resources

## Overview

Provides embedded XML localization resource dictionaries containing Arabic neutral user-interface strings, domain/import/unlock/error messages, and report catalog labels alongside full French satellite translations (`Pencil2.App.Resources`).

## Interface

- `[Strings.resx]` — Primary (neutral, Arabic-first) XML localization resource dictionary (`Pencil2.App.Resources.Strings`).
- `[Strings.fr.resx]` — French (`fr`) satellite XML localization resource dictionary.

## Invariants

- `[Strings.resx]` & `[Strings.fr.resx]` maintain an identical key set with non-whitespace values across both locales (`LocalizationParityTests.FrenchCoversEveryKeyAndHasNoEmptyValues`).
- Every key maintains identical `{0}`..`{n}` format placeholder indices across `Strings.resx` and `Strings.fr.resx` (`LocalizationParityTests.EveryKeyMaintainsPlaceholderParityAcrossLocales`).
- Every literal key passed to `ILocalizer.GetString` / `TryGetString` or `x:Static Strings.*` in `Pencil2.App` (including dotted and hyphenated keys), every `KnownFailureKeys` constant, every `ImportErrorCodes.MessageKey(code)` / `FetTimetableErrorCodes` entry, and every `ReportCatalog` definition resolves in both `Strings.resx` and `Strings.fr.resx` (`LocalizationParityTests`).

## Side Effects

- None

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj --filter LocalizationParityTests`
