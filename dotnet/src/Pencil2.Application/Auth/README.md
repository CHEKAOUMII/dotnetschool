# Auth

## Overview

Authentication, capability-based access control, academic write-guard enforcement for historical/closed school years, multi-step correction execution sessions, lockout policies, and cycle-scoping rules (`Pencil2.Application.Auth`).

## Interface

- `[AcademicWriteGuard.cs:AcademicWriteGuard]` — `public class AcademicWriteGuard : IAcademicWriteGuard` validating year writability (`Evaluate`, `Require`).
- `[AcademicWriteGuard.cs:AcademicWriteIntent]` — `public sealed record AcademicWriteIntent(Capability Capability, string SchoolYear, string? Section = null, DateOnly? Date = null, long? StudentId = null, string? Operation = null)`.
- `[AcademicWriteGuard.cs:AcademicWriteDecision]` — `public sealed record AcademicWriteDecision(bool IsAllowed, string? Code = null, string? Reason = null)`.
- `[AcademicWriteGuard.cs:AcademicWriteGuardErrorCodes]` — Constants (`YearClosed`, `CorrectionLocked`, `NonCurrentYear`).
- `[AccessPolicy.cs:AccessPolicy]` — `public static class AccessPolicy` providing capability checks (`Require`, `RequireCycle`, `RequireAny`, `Allows`, `CanViewPage`).
- `[AccessPolicy.cs:AuthorizationException]` — `public class AuthorizationException : BusinessRuleException` (`AuthorizationErrorCodes`).
- `[ActorContext.cs:ActorContext]` — `public sealed record ActorContext` and `[ActorContext.cs:IActorProvider]`.
- `[Capability.cs:Capability]` — `public readonly record struct Capability` defining fixed write capabilities and dynamic `PageView(string)` factories.
- `[CorrectionEligibility.cs:CorrectionEligibility]` — `public static class CorrectionEligibility` evaluating historical correction permissions.
- `[CorrectionExecution.cs:CorrectionExecution]` — Multi-step correction lifecycle (`CorrectionSessionStamp`, `ICorrectionSession`, `ICorrectionSessionEvents`, `CorrectionTarget`, `CorrectionOperation`, `PendingCorrection`, `ConfirmedCorrection`).
- `[CycleAccess.cs:CycleAccess]` — Cycle validation, authorization, and exceptions (`CycleAccessException`).
- `[IPasswordHasher.cs:IPasswordHasher]` — `public interface IPasswordHasher` (`HashPassword`, `VerifyPassword`).
- `[LockoutPolicy.cs:LockoutPolicy]` — Account lockout policy engine (`AttemptRecord`, `AttemptEvaluation`).
- `[LoginService.cs:LoginService]` — Authentication coordinator (`LoginAsync`, `LogoutAsync`, `SessionUser`, `SessionContext`, `UserCredential`, `IUserCredentialStore`, `LoginResult`).
- `[PageAccess.cs:PageAccess]` — Navigation and page authorization helpers.
- `[ReadOnlyOperationAttribute.cs:ReadOnlyOperationAttribute]` — `public sealed class ReadOnlyOperationAttribute : Attribute`.
- `[RoleCapabilities.cs:RoleCapabilities]` & `[Roles.cs:Roles]` — Canonical role identities and capability mappings.

## Invariants

- `[AccessPolicy.cs:AccessPolicy.Require]` — Enforces actor holding required capability; throws `AuthorizationException` (`AuthorizationErrorCodes.Forbidden`) otherwise.
- `[AcademicWriteGuard.cs:AcademicWriteGuard.Require]` — Rejects academic write operations on non-current or closed school years unless verified under an active, matching `ConfirmedCorrection` session.
- `[LockoutPolicy.cs:LockoutPolicy]` — Enforces progressive lockout thresholds upon consecutive failed authentication attempts.

## Side Effects

- `[LoginService.cs:LoginService]` — Updates user login attempt counters, lockouts, and active session tokens in `IUserCredentialStore`.
- `[AcademicWriteGuard.cs:AcademicWriteGuard]` — None (pure rule evaluation and access enforcement).

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
