# Tasks 15–16: navigation cancellation and DI lifetimes

Branch worktree: `rf-task15-16-shell-di` (base `84407f0`).

## Task 15 — navigation cancellation and UI-thread affinity (N12, N13)

- `ShellViewModel` now owns a `CancellationTokenSource` per navigation. `OnNavigated`
  cancels and disposes the previous source before starting the next activation, and
  passes the new token through a `PageActivationRequest`.
- `ActivatePageCommand` no longer uses `AllowConcurrentExecutions`; the next
  activation supersedes the previous one by cancelling its navigation token.
- `ActivatePageAsync` drops failures from a page whose navigation token was
  cancelled, so a superseded page cannot raise an error toast after the user has
  moved on. Failures of the current page still reach `ICommandErrorSink`.
- `PageViewModel` exposes a protected `PageToken`, cancelled (and released) by a
  virtual, idempotent `Dispose`. Disposing subclasses now override `Dispose` and
  call `base.Dispose`. `LoginWindow` implements `IDisposable` and disposes its
  `LoginViewModel` on `Closed` (fixes the CA1001 introduced by the base change).
- `WpfMessageService.Toast` marshals the `ToastRaised` callback (and the no-surface
  fallback path) through the existing `RunOnUi` helper.
- `PageRegistry` uses a `ConcurrentDictionary` for the override cache, and the
  async lazy-load path resumes on the captured context (`ConfigureAwait(true)`).
- `AppSession.GetActiveAsync` now resumes on the captured context before touching
  the school-year fields (`ConfigureAwait(true)`), and no longer calls
  `ConfigureAwait(false)` in that path.

## Task 16 — DI validation and lifetimes (N16)

- `AppHostFactory.Create` installs `UseDefaultServiceProvider` in every
  environment with `ValidateOnBuild = true` and `ValidateScopes = true`. The
  configuration lives in `AppHostFactory.ConfigureProviderValidation` so a test
  asserts both flags directly.
- `AppSession` takes `Func<ISchoolIdentityStore>` and `Func<IStudentRepository>`
  factories instead of capturing transient repositories from the root provider.
  The production registration supplies `sp.GetRequiredService<...>` lambdas.
- `RepositoryPageAccessStore` takes `Func<EfPageRoleAccessRepository>`; the
  `IPageAccessStore` registration supplies the resolving lambda.
- `ElectronDbImporter` implements an overload that creates a `SqliteImportTarget`
  through `ActivatorUtilities`, owns it with `await using`, and delegates to the
  existing target-based overload. The direct `SqliteImportTarget` transient
  registration is removed, so the root container no longer hands out a disposable
  writer.
- `TestHost` now uses `ValidateOnBuild = true`, matching production.

## Tests

Added/updated in `dotnet/tests/Pencil2.App.Tests`:

- `ShellViewModelTests.NavigatingAwayCancelsThePreviousActivationAndSuppressesItsLateFailure`
- `PageViewModelTests.DisposeCancelsThePageToken`
- `MessagingUiThreadTests.ToastFromThreadPoolAddsTheItemOnTheDispatcherThread`
- `CompositionTests.ProductionHostBuildsWithValidationAndResolvesEveryPage`
- `CompositionTests.HostProviderValidationIsMandatoryInEveryEnvironment`
- `CompositionTests.ElectronImportTargetIsNotHeldByTheRootProvider`
- `CompositionTests.SessionSingletonsTakeTransientStoresThroughFactories`
- `AppSessionTests` call sites updated for the factory parameters.

Verification:

- `dotnet build dotnet/Pencil2.sln -warnaserror` — 0 warnings, 0 errors.
- Focused red tests were confirmed failing before implementation, then passed.
- Full `Pencil2.App.Tests` — 523 passed, 0 failed.
- `Pencil2.Infrastructure.Tests` filtered to `Importer` — 81 passed, 0 failed.

## Notes / follow-ups

- `StartupCoordinator` still captures `ISchoolIdentityStore` and
  `FirstRunSetupService` still captures `IUserAdminStore` directly; both are
  singletons over transients but outside the Task 16 scope.
- `WpfMessageService.LoadingHandle` raises `ToastRaised` directly rather than via
  `Toast`; its call sites are UI commands, but routing it through `Toast` would
  make the affinity rule uniform.
- `PageRegistry.CanAccessAsync` retains `ConfigureAwait(false)`; it only returns
  a cache lookup after the await, and the cache is now a `ConcurrentDictionary`.
