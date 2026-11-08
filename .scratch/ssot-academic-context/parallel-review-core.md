# Parallel Review Report: SSOT Academic Context Core Implementation

**Review Target**: Core Academic Context Implementation in `D:\Projects\dotnetschool`  
**Review Scope**: 
- Domain August 1 – July 31 boundaries and local time handling
- `AppSession` initializer, read/write stability, and cycle scope
- Settings (`SchoolIdentity`) compatibility year preservation
- `StartupCoordinator` seed rule mode (`CreateOrSync` vs `CreateOnly`)
- `ImportStageStore` and `ImportPipeline` token lifecycle, actor/cycle guards, context invalidation, source hash, and closed-year safeguards
- UI destination switch guidance (TopBar only)
- `PrintPreviewService` and Print Builders data-year context binding
- Test suite integrity per `clean-code-guard` / `test-guard`

**Reviewer Mode**: Read-Only Review Sub-Agent  
**Timestamp**: 2026-11-03T22:11:00Z  
**Implementation State**: Resumed parallel implementation (Primary active, owns all code changes and build/test gates).

---

## 1. Executive Summary

A thorough, read-only static analysis was performed on the core components implementing the Single Source of Truth (SSOT) academic context.

### Overall Verdict: **Qualified Acceptance with 2 Notable Gaps**
- **Domain Calendar & Evaluation**: **Clean & Compliant**. Date boundaries strictly adhere to August 1 – July 31; local time is enforced via `TimeProvider.GetLocalNow()`; custom calendar dates and closed/reopen states are respected.
- **Session & Identity Isolation**: **Clean & Compliant**. New sessions initialize strictly to the current academic calendar year by date. `SchoolIdentity` retains its stored year for backward compatibility without leaking into `AppSession`.
- **Stage Rules Provisioning**: **Clean & Compliant**. `StartupCoordinator` derives `CreateOrSync` strictly from the calendar year, protecting historical rules under `CreateOnly`.
- **Print Builders & Documents**: **Clean & Compliant**. `PrintPreviewService.BuildReportData` strips `schoolYear` from `ExtraFields` and strictly enforces `request.SchoolYear`. Reconstructed view-models bind reports to `_loadedSchoolYear` (DATA year).
- **Import UI TopBar Guidance**: **Clean & Compliant**. Inline switch buttons are disabled/hidden across single and batch views, displaying `HeaderGuidanceText` instructing users to use the top bar selector.
- **Import Stage Security & Invalidation**: **2 Notable Gaps Identified**:
  1. `ImportPipeline.CommitAsync` checks `ActorUserId` and `CycleCode`, but does **not** verify that `stage.Context.SchoolYear` matches the active session school year.
  2. `ImportStageStore` lacks an invalidation method for context switches (Year, Cycle, or User), allowing away-and-back replay of pending stages within the 30-minute window. Furthermore, `ImportCenterViewModel.Dispose()` does not discard pending tokens when navigation recreates the page.

*(Note: The primary implementer is currently active and has been tasked with closing import boundary holes; findings below include SHA256 hashes and line references).*

---

## 2. Concrete Reachable Findings

### Finding CORE-01 [High Priority / Data Integrity & Security]
- **Component**: `ImportPipeline.CommitAsync` & `ImportStageStore`
- **Source Files & Lines**:
  - `dotnet/src/Pencil2.Application/ImportCenter/ImportPipeline.cs`: lines 512–536
  - `dotnet/src/Pencil2.Application/ImportCenter/ImportStageStore.cs`: lines 85–118
- **File SHA256**:
  - `ImportPipeline.cs`: `47632F5BFC65AB7E23ECBAF80529BA3DC2718BEEA5C4687452FF231B77820873` (2026-11-03T20:32:58Z)
  - `ImportStageStore.cs`: `44F36DD1942F299696CE9797F52E5213DADFC79FD0B55B7854EEC62FE67ABB0E` (2026-11-02T20:37:17Z)
- **Trigger Chain**:
  1. User selects School Year `2025/2026` in the TopBar and previews an import file. A stage is registered in `ImportStageStore` with token `T` bound to `SchoolYear = "2025/2026"`, `CycleCode = "collegial"`, and `ActorUserId = 1`.
  2. The user switches the session School Year in the TopBar to `2026/2027`.
  3. `ShellViewModel.SwitchDestinationAsync` executes, recreating the page. However, token `T` remains in `ImportStageStore` with `Status = Pending` (valid for up to 30 minutes).
  4. If a commit request for token `T` is dispatched (e.g., via background task, cached reference, or replayed API/UI invocation):
     - `stage.Context.ActorUserId == currentActor.UserId` passes.
     - `stage.Context.CycleCode == currentCycle` passes.
     - `_guard.Evaluate(AcademicWriteIntent.ForYear(..., stage.Context.SchoolYear))` checks whether `2025/2026` is closed; if open/reopened, it passes.
- **Expected vs Actual**:
  - *Expected* (per `spec.md` §7 and Ticket 06): Switching session destination (year or cycle) must invalidate pending previews for that session context. Furthermore, `CommitAsync` must reject any stage whose `SchoolYear` does not match the active session school year.
  - *Actual*: `ImportPipeline.CommitAsync` never compares `stage.Context.SchoolYear` to the current session year. Data is written to `2025/2026` while the session is set to `2026/2027`. In addition, if a user switches cycles away and back (`collegial` -> `qualifiant` -> `collegial`), the un-invalidated pending token remains valid and committable.
- **Impact**: Cross-year or cross-cycle silent corruption where imported student records, marks, or timetable entries are committed into an unintended past or future school year while the user operates under a different session context.
- **Minimal Fix**:
  1. In `ImportStageStore`, add an invalidation method:
     ```csharp
     public void InvalidatePending(long actorUserId, string? schoolYear = null, string? cycleCode = null)
     {
         lock (_gate)
         {
             foreach (var (id, stage) in _stages)
             {
                 if (stage.Status == ImportStageStatus.Pending
                     && stage.Context.ActorUserId == actorUserId
                     && (schoolYear is null || string.Equals(stage.Context.SchoolYear, schoolYear, StringComparison.OrdinalIgnoreCase))
                     && (cycleCode is null || string.Equals(stage.Context.CycleCode, cycleCode, StringComparison.OrdinalIgnoreCase)))
                 {
                     _stages.TryRemove(id, out _);
                 }
             }
         }
     }
     ```
  2. In `ImportPipeline.CommitAsync`, verify `stage.Context.SchoolYear` matches the current session school year (or require matching session context).
- **Confidence**: 95%
- **Status**: Potentially stale if Primary implementer has already queued fixes for Ticket 06.

---

### Finding CORE-02 [Medium Priority / Lifecycle & Resource Leak]
- **Component**: `ImportCenterViewModel.Dispose`
- **Source File & Line**: `dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.Batch.cs`: line 923
- **File SHA256**: `1E09992ECEC6EAB4E08C91D65498CB6CDA2F867EC68335033DE3980115FE8AED` (2026-11-03T20:34:08Z)
- **Trigger Chain**:
  1. User previews a single file or a batch of files in the Import Center, storing tokens in `_stageToken` and `BatchFiles[i].Token`.
  2. The user switches school year or navigates away. `NavigationService.RefreshAsync` or `NavigateCoreAsync(forceRecreate: true)` invokes `IDisposable.Dispose()` on the replaced `ImportCenterViewModel`.
  3. `ImportCenterViewModel.Dispose()` cancels and disposes `_batchCts` and calls `base.Dispose()` (cancelling `_pageCts`).
- **Expected vs Actual**:
  - *Expected*: Disposing the page view-model should discard all uncommitted stage tokens held by the page via `_pipeline.DiscardStage(token)`.
  - *Actual*: `Dispose()` does not invoke `InvalidatePendingPreview()` or call `_pipeline.DiscardStage()`. The tokens linger in `ImportStageStore` until the 30-minute expiration.
- **Impact**: Orphaned pending stages accumulate in memory in `ImportStageStore`, and uncommitted previews remain eligible for claim during their lifetime.
- **Minimal Fix**:
  ```csharp
  public override void Dispose()
  {
      InvalidatePendingPreview();
      _batchCts?.Cancel();
      _batchCts?.Dispose();
      _batchCts = null;
      base.Dispose();
  }
  ```
- **Confidence**: 90%

---

### Finding CORE-03 [Low Priority / Documentation Drift]
- **Component**: `StartupCoordinator.EnsureYearRulesAsync`
- **Source File & Line**: `dotnet/src/Pencil2.App/Startup/StartupCoordinator.cs`: lines 259–265
- **File SHA256**: `98FB6AC2931E170320BDB025C31782A8E4D0D9091289EC1817D8525318B2B284` (2026-11-03T19:33:08Z)
- **Description**:
  The XML documentation comment above `EnsureYearRulesAsync` states:
  > *"Only the school's persisted year (school_identity) is synced to a newer seed; any other year (a session-only switch, e.g. browsing last year) is created when missing but never rewritten..."*
  
  In the implementation (lines 284–291), `ResolveProvisionModeAsync` was updated to compare against `SchoolYearCalendar.FromTimeProvider(_clock)` rather than `school_identity.SchoolYear`:
  ```csharp
  string currentYear = SchoolYearCalendar.FromTimeProvider(_clock);
  RuleProvisionMode mode = string.Equals(currentYear, year, StringComparison.OrdinalIgnoreCase)
      ? RuleProvisionMode.CreateOrSync
      : RuleProvisionMode.CreateOnly;
  ```
- **Impact**: Purely cosmetic / documentation drift. The code implementation correctly aligns with Ticket 01 and SSOT spec; the comment is outdated.
- **Minimal Fix**: Update the XML doc comment to state that the current calendar year determined by date/clock (rather than `school_identity`) drives `CreateOrSync`.
- **Confidence**: 95%

---

## 3. Detailed Verification of SSOT Requirements

| Requirement Area | Status | Verification Details |
| :--- | :---: | :--- |
| **August 1 – July 31 Boundary** | **PASS** | `SchoolYearCalendar.FromDate` evaluates `date.Month >= 8 ? date.Year : date.Year - 1`. `01/08/2026` and `31/07/2027` map to `2026/2027`. |
| **Local Time Evaluation** | **PASS** | `SchoolYearCalendar.FromTimeProvider` calls `clock.GetLocalNow()`, ensuring system local time governs year boundaries and prevents UTC date offset errors. |
| **Calendar Defaults vs Stored** | **PASS** | `SchoolYearCalendar.CreateDefault` generates August 1 to July 31. `SchoolYearStateEvaluator.EvaluateState` preserves custom stored dates when present, enforces `ClosedAt` clock rollback protection, and honors `ReopenUntil` windows. |
| **New Session Ownership** | **PASS** | `AppSession.InitializeAfterLoginAsync` strictly sets `_activeSchoolYear` from `ComputeCurrentAcademicYear(_clock)`. It never loads or forces the stored year from `school_identity`. |
| **Settings Compatibility** | **PASS** | `SchoolIdentityViewModel.SaveAsync` preserves `current.SchoolYear` if present, never overwriting it with `AppSession.ActiveSchoolYear`. `SchoolIdentityView.xaml` binds `SchoolYear` read-only (`OneWay`). |
| **StartupCoordinator Seed Safety** | **PASS** | `StartupCoordinator.ResolveProvisionModeAsync` assigns `CreateOrSync` only when `year == currentYear` (calendar date). Historical years strictly receive `CreateOnly`, preventing overwrite of past rules. |
| **UI Destination Guidance** | **PASS** | `ImportCenterViewModel.IsSwitchButtonVisible` and `BatchGroupItem.IsSwitchButtonVisible` return `false`. Commands return `canExecute => false`. `HeaderGuidanceText` directs users to the TopBar selector. |
| **Print Preview Data-Year Binding** | **PASS** | `PrintPreviewService.BuildReportData` strips `schoolYear` from `request.ExtraFields` and enforces `request.SchoolYear`. Page builders (`StudentsListViewModel`, `TeachersViewModel`, `CompensationViewModel`, `StudentProfileViewModel`) pass `_loadedSchoolYear ?? SchoolYear`. |
| **Test Suite Quality** | **PASS** | Tests in `SchoolIdentityViewModelTests`, `AppSessionTests`, `PrintPreviewServiceTests`, `NavigationContextRefreshTests`, and `SchoolYearStateEvaluatorTests` assert genuine behavioral invariants. No tautological mock tests or suppressed assertions found. |

---

## 4. Inspected File Inventory & Hashes

All files were inspected statically. Hashes and UTC timestamps as of inspection:

| Inspected File Path | SHA256 Hash | Last Modified (UTC) |
| :--- | :--- | :--- |
| `dotnet/src/Pencil2.Domain/Calendar/SchoolYearCalendar.cs` | `3909ADC562679267549853D68CC9AA74FBA988469403DB000BA51C6C70BC1F3D` | 2026-11-03T19:32:06Z |
| `dotnet/src/Pencil2.Domain/Calendar/SchoolYearStateEvaluator.cs` | `671B212ACE0C5B56756B4DE3234DE428B3FCE4910D3754993E7B6C652AD6812C` | 2026-11-02T20:37:17Z |
| `dotnet/src/Pencil2.App/Services/Session.cs` | `EA997694823283E3C5CC99F2B6C1D49FF74F5599A1BB4D7A3A24877EAE4AF65F` | 2026-11-03T22:06:48Z |
| `dotnet/src/Pencil2.App/Startup/StartupCoordinator.cs` | `98FB6AC2931E170320BDB025C31782A8E4D0D9091289EC1817D8525318B2B284` | 2026-11-03T19:33:08Z |
| `dotnet/src/Pencil2.App/Settings/SchoolIdentityViewModel.cs` | `8149AD5AAA1A0EC85E73E7BC432F3692FFA424FD9E25BEC5EDA8538DADB7C614` | 2026-11-03T19:36:00Z |
| `dotnet/src/Pencil2.App/Settings/Views/SchoolIdentityView.xaml` | `72C0A33CECDEB69CB579494F197D3221D30FB0D84071B8D897AFC290C8A05D6D` | 2026-11-03T19:36:19Z |
| `dotnet/src/Pencil2.Application/ImportCenter/ImportPipeline.cs` | `47632F5BFC65AB7E23ECBAF80529BA3DC2718BEEA5C4687452FF231B77820873` | 2026-11-03T20:32:58Z |
| `dotnet/src/Pencil2.Application/ImportCenter/ImportStageStore.cs` | `44F36DD1942F299696CE9797F52E5213DADFC79FD0B55B7854EEC62FE67ABB0E` | 2026-11-02T20:37:17Z |
| `dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.cs` | `BB16A9EAE69C5D310DA9F356A3364FAF30E09463562BA63C30BF92681B019EFF` | 2026-11-03T20:36:11Z |
| `dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.Batch.cs` | `1E09992ECEC6EAB4E08C91D65498CB6CDA2F867EC68335033DE3980115FE8AED` | 2026-11-03T20:34:08Z |
| `dotnet/src/Pencil2.App/ImportCenter/BatchGroupItem.cs` | `9B2A8323DD39185FEF309E732951C93DCBA0C71A441AEE42D41AE33348E2EB43` | 2026-11-03T20:36:20Z |
| `dotnet/src/Pencil2.App/ImportCenter/Views/ImportCenterView.xaml` | `7DA74B3BCB70B68EFF878CDA6DDA4E9DB8D6C2207841F8F6B6D2C89B645C06FB` | 2026-11-03T20:33:20Z |
| `dotnet/src/Pencil2.App/Common/PrintPreviewService.cs` | `54D723480F31F8E27A5B5556B065F8112F5BA2C932F9A2AC30358C39B3CE9A16` | 2026-11-03T20:18:14Z |
| `dotnet/src/Pencil2.Infrastructure/Data/StageRules/RuleProvisioner.cs` | `37C8D731255B5C77FF4CF95165AA644A8C7DACD9E07C9429AEAEB8F10BB9DBD3` | 2026-11-02T20:37:17Z |
| `dotnet/tests/Pencil2.Domain.Tests/Calendar/SchoolYearStateEvaluatorTests.cs` | `2070E6B2C987AE0A00222F284C91F9DC6BFE94F17EAB56A911BD88AD65E63857` | 2026-11-03T19:37:46Z |
| `dotnet/tests/Pencil2.Application.Tests/ImportCenter/ImportStageTokenTests.cs` | `54B2499E6E390ABC425DC33A6F9953911D896608243E2E10C0CEF60A26243614` | 2026-11-03T20:39:28Z |
| `dotnet/tests/Pencil2.App.Tests/AppSessionTests.cs` | `E635065D9C7C7EC977015B3558322E854494D67E4325F9BD1C9F8E44DB34561E` | 2026-11-03T19:43:47Z |
| `dotnet/tests/Pencil2.App.Tests/Settings/SchoolIdentityViewModelTests.cs` | `7EB79E6A4F4EC18DE7BDCE708569B224B5838C1DC6E4AAB4956FFA4BC86BB2D5` | 2026-11-03T19:43:28Z |
| `dotnet/tests/Pencil2.App.Tests/Common/PrintPreviewServiceTests.cs` | `836B7CD0FB12836DFDD62B3A80B230DB8BC554AD7498932BD226E31CE84083C6` | 2026-11-03T20:23:12Z |
| `dotnet/tests/Pencil2.App.Tests/Navigation/NavigationContextRefreshTests.cs` | `37E46420906D3D8F824B94AA5F4D6D8AD94F8542A1B208D3230DCD23CCE02BE4` | 2026-11-03T19:51:45Z |

---

## 5. Conclusion & Next Steps for Parent/Coordinator

1. The core foundation for SSOT academic context (Domain dates, `AppSession`, `StartupCoordinator`, `SchoolIdentity`, and `PrintPreviewService`) is solid and meets the domain specifications and ADRs.
2. The primary implementer should address Finding CORE-01 (wiring active session year verification into `ImportPipeline.CommitAsync` and pending-stage invalidation into `ImportStageStore`) and Finding CORE-02 (`ImportCenterViewModel.Dispose`).
3. Final gates (`dotnet build` and `dotnet test`) remain strictly owned by the primary implementer/coordinator as requested.
