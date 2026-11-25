# Auth

## Overview

Authentication, capability-based access control, academic write-guard enforcement for historical/closed school years, multi-step correction execution sessions, lockout policies, and cycle-scoping rules (`Pencil2.Application.Auth`).

## Interface

- `[AcademicWriteGuard.cs:AcademicWriteGuard]` — `public sealed class AcademicWriteGuard : IAcademicWriteGuard` validating year writability (`Evaluate`, `Require`, `EnsureWritableAsync`).
- `[AcademicWriteGuard.cs:AcademicWriteIntent]` — `public sealed record AcademicWriteIntent` (`ForGrade`, `ForAbsenceDate`, `ForAbsenceMonth`, `ForYear`).
- `[AcademicWriteGuard.cs:AcademicWriteDecision]` — `public sealed record AcademicWriteDecision` (`IsAllowed`, `Code`, `Reason`, `IsRefused`, `Allowed`, `Refused`).
- `[AcademicWriteGuard.cs:AcademicWriteGuardErrorCodes]` — Constants (`YearClosed`, `InvalidSchoolYear`, `NonCurrentYear`, `TermClosed`, `PeriodUnknown`, `NotAssigned`).
- `[AccessPolicy.cs:AccessPolicy]` — `public static class AccessPolicy` providing capability and cycle checks (`IsAllowed`, `Require`, `RequireCycle`).
- `[AccessPolicy.cs:AuthorizationException]` — `public sealed class AuthorizationException : UserFacingException` (`AuthorizationErrorCodes`: `AuthRequired`, `Forbidden`, `CycleRequired`).
- `[ActorContext.cs:ActorContext]` — `public sealed record ActorContext` and `[ActorContext.cs:IActorProvider]`.
- `[Capability.cs:Capability]` — `public readonly record struct Capability` defining fixed write capabilities and dynamic `PageView(string)` factories.
- `[CorrectionEligibility.cs:CorrectionEligibility]` — `public static class CorrectionEligibility` evaluating historical correction permissions (`IsHistoricalSchoolYear`, `CanCorrectHistoricalYear`).
- `[CorrectionExecution.cs:CorrectionExecution]` — Multi-step correction lifecycle (`CorrectionSessionStamp`, `ICorrectionSession`, `ICorrectionSessionEvents`, `CorrectionTarget`, `CorrectionOperation`, `PendingCorrection`, `ConfirmedCorrection`).
- `[CycleAccess.cs:CycleAccess]` — Cycle validation, authorization, and exceptions (`CycleAccessException`, `HasFullCycleAccess`, `RequireActorCycle`, `AssertKeepsLastUsableCycle`, `AssertModifiableUser`, `AssertCycleAuthorized`).
- `[IPasswordHasher.cs:IPasswordHasher]` — `public interface IPasswordHasher` (`Hash`, `Verify`, `NeedsRehash`).
- `[LockoutPolicy.cs:LockoutPolicy]` — Account lockout policy engine (`AttemptRecord`, `AttemptEvaluation`, `EvaluateLoginAttempt`, `BuildFailedAttemptUpdate`, `NextLockoutDurationMs`, `IsAttemptRecordExpired`).
- `[LoginService.cs:LoginService]` — Authentication coordinator (`LoginAsync`, `CompletePasswordChangeAsync`, `SessionUser`, `SessionContext`, `UserCredential`, `IUserCredentialStore`, `LoginResult`).
- `[PageAccess.cs:PageAccess]` — Navigation and page authorization helpers (`NormalizePageKey`, `GetEffectivePageRoles`, `CanAccessPage`, `GetAllowedPages`).
- `[ReadOnlyOperationAttribute.cs:ReadOnlyOperationAttribute]` — `public sealed class ReadOnlyOperationAttribute : Attribute`.
- `[RoleCapabilities.cs:RoleCapabilities]` & `[Roles.cs:Roles]` — Canonical role identities (`AllowedRoles`, `ResolveRole`, `IsAllowed`) and capability mappings (`AllFixed`, `PageIds`, `RolesForPage`, `CanViewPage`, `CapabilitiesFor`, `HasCapability`).

## Invariants

- `[AccessPolicy.cs:AccessPolicy.Require]` — Unknown or empty roles fail closed; mixed roles receive the union of capabilities; throws `AuthorizationException` (`AuthorizationErrorCodes.Forbidden`) when `IsAllowed` is false.
- `[AcademicWriteGuard.cs:AcademicWriteGuard.Require]` — Fails closed when `_snapshotAccessor()` is null or school year is invalid; refuses non-current/closed school years unless `year < currentYear` (ordinal) and an ambient `ConfirmedCorrection.Current` matches actor, cycle, school year, capability, and target/digest.
- `[CorrectionExecution.cs:ConfirmedCorrection.ExecuteAsync]` — Enforces single-use (`Interlocked.Exchange`) and non-nesting (`AsyncLocal<ConfirmedCorrection?>`), validates session stamps and capabilities via `RequireValid()`, and guarantees cleanup in `finally`.
- `[LockoutPolicy.cs:LockoutPolicy]` — Enforces progressive lockout tiers (`[5s, 15s, 30s, 60s, 120s]`) starting at 5 consecutive failed attempts (`AttemptTtlMs = 1800000`).
- `[RoleCapabilities.cs:RoleCapabilities]` & `[CycleAccess.cs:CycleAccess]` — `Admin` and `Developer` bypass page/capability checks; `Viewer` has no write capabilities; `UserAdmin`/`TeachersDelete` are `Admin`-only and `YearReopen` is `Principal`-only (plus bypass roles); full cycle access is restricted to `Developer`, `Admin`, and `Principal`.

## Side Effects

- `[LoginService.cs:LoginService]` — Updates login attempt counters, lockouts, password hashes/resets, and `TouchLastLoginAsync` in `IUserCredentialStore`, coordinates `IDatabaseKeyPasswordSlot` staging/promotion, and mutates `SessionContext` (`SignIn`/`SignOut`, firing `Changed`).
- `[CorrectionExecution.cs:ConfirmedCorrection]` — Mutates single-use consumption flags atomically (`Interlocked.Exchange`) and sets/clears `AsyncLocal<ConfirmedCorrection?> Ambient.Value`.
- `[AcademicWriteGuard.cs:AcademicWriteGuard]` — None (pure evaluation reading `IActorProvider`, calendar snapshot, `TimeProvider`, and ambient `ConfirmedCorrection.Current`).

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
