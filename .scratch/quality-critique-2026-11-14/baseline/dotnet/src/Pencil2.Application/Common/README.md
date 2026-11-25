# Common

## Overview

Cross-cutting application-level exception types for user-facing validation errors (`Pencil2.Application.Common`).

## Interface

- `[ApplicationValidationException.cs:ApplicationValidationException]` — `public sealed class ApplicationValidationException : UserFacingException` (`Code`).

## Invariants

- `[ApplicationValidationException.cs:ApplicationValidationException]` — Encapsulates application-service validation failures intended for user display, preserving an optional machine-readable error code without student-register coupling.

## Side Effects

- None

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
