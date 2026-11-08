# Error and Message Handling Plan — Verification & Completion Report

Status: **COMPLETE AND VERIFIED GREEN** (2026-10-24)  
Follow-up to [hardening-plan.md](file:///D:/Projects/dotnetschool/docs/dotnet-migration/hardening-plan.md) and [error-handling-plan.md](file:///D:/Projects/dotnetschool/docs/dotnet-migration/error-handling-plan.md).

---

## 1. Overall Status & Requirements Matrix

| Requirement | Description | Status | Implementation Details |
|---|---|---|---|
| **E1** | One error policy decides kind, log entry, and user text for every UI failure. | ✅ Complete | Centralized in [`ErrorClassifier`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/Errors/ErrorClassifier.cs#L18), [`ErrorPresenter`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/Errors/ErrorPresenter.cs#L6), and [`CommandErrorSink`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/Mvvm/CommandErrorSink.cs#L7). Used by commands, local catches, dispatcher, and startup. |
| **E2** | Expected failures derive from `UserFacingException` (Warning toast, Info log without stack trace). | ✅ Complete | Base hierarchy in [`UserFacingException.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Domain/Common/UserFacingException.cs#L7-L26). Rebased `StudentValidationException`, `AuthorizationException`, `CycleAccessException`, `AbsenceValidationException`, and `ModuleNotAvailableException` (`D-EH1`). |
| **E3** | Known infrastructure failures show localized text + reference ID, logged at Error with stack trace and ID. | ✅ Complete | Pure DB classifier in [`DbFailureClassifier`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/DbFailureClassifier.cs#L20), chain walk in [`ErrorClassifier`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/Errors/ErrorClassifier.cs#L66), and triage in [`ExceptionTriage`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/ExceptionTriage.cs#L11) (`D-EH2`). |
| **E4** | Unexpected failures show `ErrorUnexpected` + reference ID (never exception text), logged at Error with stack trace. | ✅ Complete | Handled in [`ErrorPresenter.Present`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/Errors/ErrorPresenter.cs#L51-L59) and enforced by [`NoRawExceptionMessagesInTheUi`](file:///D:/Projects/dotnetschool/dotnet/tests/Pencil2.App.Tests/Architecture/MvvmArchitectureTests.cs#L123-L131) (`D-EH3`, `D-EH7`). |
| **E5** | Every failure shown to user is logged exactly once. | ✅ Complete | [`CommandErrorSink.Report`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/Mvvm/CommandErrorSink.cs#L38) delegates to `Describe` which presents and logs once before toasting. Dispatcher and startup catches log once through the policy (`D-EH3`, `D-EH4`). |
| **E6** | Startup logged from first line of `OnStartup` into daily process log file. | ✅ Complete | Bootstrap logger created via [`AppLogging.CreateBootstrapLogger`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/AppLogging.cs#L34) as first statement in [`App.OnStartup`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/App.xaml.cs#L32) (`D-EH4`). |
| **E7** | No Warning or Error message lost before shell exists. | ✅ Complete | Modal `DialogWindow` fallback implemented via [`WpfMessageService.EnableDialogFallback`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/Messaging.cs#L85) and safe owner selection in [`CreateDialog`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/Messaging.cs#L291) (`D-EH5`). |
| **E8** | Every command guarded, sync commands included; source scan architecture tests enforce no bypasses. | ✅ Complete | [`PageViewModel.GuardedSyncCommand`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/Mvvm/PageViewModel.cs#L83) applied to all 17 sync command sites. Enforced by [`NoDirectToolkitCommandConstruction`](file:///D:/Projects/dotnetschool/dotnet/tests/Pencil2.App.Tests/Architecture/MvvmArchitectureTests.cs#L112) and [`NoRawExceptionMessagesInTheUi`](file:///D:/Projects/dotnetschool/dotnet/tests/Pencil2.App.Tests/Architecture/MvvmArchitectureTests.cs#L123) (`D-EH6`, `D-EH7`). |
| **E9** | Resource string parity in Arabic (`Strings.resx`) and French (`Strings.fr.resx`). | ✅ Complete | All 15 new error keys and titles added with character parity in [Strings.resx](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Resources/Strings.resx#L176-L190) and [Strings.fr.resx](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Resources/Strings.fr.resx#L176-L190) (`D-EH3`). |

---

## 2. Summary of Implementation by Task

### Tasks 1–7 (Core Infrastructure & Architecture)
- **Task 1 (Baseline)**: Baseline recorded in [status.md](file:///D:/Projects/dotnetschool/docs/dotnet-migration/status.md#L148) (1,546 tests).
- **Task 2 (`UserFacingException`)**: Abstract base class and `BusinessRuleException` in Domain; 5 rebased domain/application types; throw sites reclassified (`D-EH1`).
- **Task 3 (Classifiers & Triage)**: `DbFailureClassifier` in Infrastructure, pure `ErrorClassifier` in App, and `ExceptionTriage.IsRecoverable` (`D-EH2`).
- **Task 4 (Presentation & Sinks)**: `UserError`, `ErrorPresenter`, `ICommandErrorSink.Describe`, `CommandErrorSink`, and 15 resource keys (`D-EH3`). Cleaned up duplicate `StubErrors` test double in [AbsenceViewModelTests.cs](file:///D:/Projects/dotnetschool/dotnet/tests/Pencil2.App.Tests/Absences/AbsenceViewModelTests.cs#L387-L395).
- **Task 5 (Global Handlers & Bootstrap Logging)**: `AppLogging`, bootstrap logger in `App.OnStartup`, unified fatal/startup messages, `Log.CloseAndFlush()` on terminating `AppDomain` exit (`D-EH4`).
- **Task 6 (Pre-Shell Dialog Fallback)**: `WpfMessageService.EnableDialogFallback`, modal dialog fallback for pre-shell Warning/Error toasts, and safe owner resolution (`D-EH5`).
- **Task 7 (Guard Every Sync Command)**: `PageViewModel.GuardedSyncCommand` (non-generic and generic), converted all 17 direct CommunityToolkit command instantiations across 6 ViewModels, and `NoDirectToolkitCommandConstruction` architecture test (`D-EH6`).

### Task 8: Sweep Local Catch Blocks (✅ Complete)
- **26 Raw Toast Catches** converted to `ReportError(ex)`:
  - [`StudentFilesViewModel.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentFilesViewModel.cs#L52) (lines 52, 65, 79)
  - [`StudentEditorViewModel.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentEditorViewModel.cs#L196) (lines 196, 238; line 140 `StudentValidationException` preserved for inline field validation)
  - [`StudentCardViewModel.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentCardViewModel.cs#L109) (line 109)
  - [`StudentsStatusViewModel.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentsStatusViewModel.cs#L139) (lines 139, 164, 186)
  - [`StudentsListViewModel.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs#L514) (lines 514, 550, 594)
  - [`StudentMovementsViewModel.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentMovementsViewModel.cs#L79) (lines 79, 94)
  - [`UsersAdminViewModel.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Settings/UsersAdminViewModel.cs#L64) (lines 64, 79, 97, 118, 131, 158)
  - [`SetupViewModel.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Settings/SetupViewModel.cs#L111) (lines 111, 124, 131, 149)
  - [`SchoolIdentityViewModel.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Settings/SchoolIdentityViewModel.cs#L128) (lines 128, 159)
- **13 Raw Inline Status Catches** converted to `DescribeError(ex)`:
  - [`ImportCenterViewModel.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.cs#L583) (lines 583 and 650; second catch also toasts policy message)
  - [`UnresolvedWorklistViewModel.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/UnresolvedWorklist/UnresolvedWorklistViewModel.cs#L118) (lines 118, 144, 165, 184)
  - [`StageRulesViewModel.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/StageRules/StageRulesViewModel.cs#L450) (lines 450, 481, 508, 868)
  - [`StaffViewModel.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Staff/StaffViewModel.cs#L94) (line 94)
  - [`PrintPreviewService.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/PrintPreviewService.cs#L33) (lines 33, 95, 117; constructor injects `ICommandErrorSink`, returns `_errors.Describe(ex).Message`)
- **Friendly Copy Catches** updated with `DescribeError(ex)` + `error.ReferenceSuffix` / Expected `error.Message`:
  - [`DashboardViewModel.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Dashboard/DashboardViewModel.cs#L153)
  - [`TeachersViewModel.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeachersViewModel.cs#L239)
  - [`StudentsListViewModel.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs#L395) (load at line 395 and card dialog at line 477)
  - [`LoginViewModel.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Startup/LoginViewModel.cs#L85)
- **Narrowed Bare/Empty Catches**:
  - [`Messaging.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/Messaging.cs#L190) (lines 190, 256): `catch (InvalidOperationException)`
  - [`ImportNormalizer.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/ImportCenter/ImportNormalizer.cs#L187) (lines 187, 210, 225, 241): `catch (ArgumentOutOfRangeException)`
  - [`ImportPipeline.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/ImportCenter/ImportPipeline.cs#L254) (line 254): `catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)`
  - [`MassarTemplateMatcher.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/ImportCenter/MassarTemplateMatcher.cs#L95) (line 95): `catch (Exception ex) when (ex is JsonException or IOException or NotSupportedException)`
- **Architecture Test**:
  - [`NoRawExceptionMessagesInTheUi`](file:///D:/Projects/dotnetschool/dotnet/tests/Pencil2.App.Tests/Architecture/MvvmArchitectureTests.cs#L123-L131) verifies with regex `\b(?:ex|exception)\.Message\b` that raw exception text is not accessed in `src/Pencil2.App` outside the unlock loop in [StartupCoordinator.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Startup/StartupCoordinator.cs#L107) (allowlisted count 1 under `D-EH7`).

### Task 9: Close-Out Documentation & Verification (✅ Complete)
- **[decisions.md](file:///D:/Projects/dotnetschool/docs/dotnet-migration/decisions.md#L232-L315)**: Added `D-EH7` documenting the local catch policy and architecture enforcement.
- **[risks.md](file:///D:/Projects/dotnetschool/docs/dotnet-migration/risks.md#L35-L39)**: Added error-handling support risk regarding hidden exception text and `<DataDir>\logs` reference IDs.
- **[hardening-plan.md](file:///D:/Projects/dotnetschool/docs/dotnet-migration/hardening-plan.md#L438-L440)**: Linked out-of-scope `Result<T>` and error registry line to `error-handling-plan.md`.
- **[status.md](file:///D:/Projects/dotnetschool/docs/dotnet-migration/status.md#L146-L195)**: Added Task 8, Task 9, manual demo results for Tasks 5 and 6, and final test totals.
- **[build.ps1](file:///D:/Projects/dotnetschool/dotnet/build.ps1#L14)**: Added automatic process cleanup of lingering background test host processes before building.

---

## 3. Test Suite Verification (`pwsh dotnet/build.ps1`)

| Test Assembly | Baseline (Task 1) | Final Passed | Skipped | Failed | Status |
|---|---:|---:|---:|---:|---|
| `Pencil2.Domain.Tests` | 14 | **32** | 0 | 0 | ✅ Passed |
| `Pencil2.Application.Tests` | 759 | **763** | 0 | 0 | ✅ Passed |
| `Pencil2.Infrastructure.Tests` | 352 | **364** | 0 | 0 | ✅ Passed |
| `Pencil2.App.Tests` | 421 | **482** | 0 | 0 | ✅ Passed |
| **Total** | **1,546** | **1,641** | **0** | **0** | ✅ **BUILD GREEN** |
