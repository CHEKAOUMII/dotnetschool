# .NET Desktop School Management App: Architecture, Permissions, and School Concerns

Design notes on three topics for a school management desktop app: how to split it into components, how to design roles and permissions, and how to handle what is specific to schools (school years and cycles, term closing, sensitive student data, Arabic text, ministry imports, report cards, and running on one school PC). The component structure is framework-agnostic and applies to WPF, WinUI 3, WinForms, Avalonia, Uno Platform, and similar. Where an API belongs to one framework, the text says so (see the tables in section 1.4). Examples use school entities; Pencil2 (section 6) is the concrete app.

> **Revised edition (third pass).** This pass applies a review of the second pass. Options are now validated before migrations run, the main window lives for one session, `Can` has explicit scope rules, the auth handler sends tokens only to the API host, backups use SQLite's backup API, `OAuth2Manager` is marked experimental, last-admin protection is a permission invariant, and version-sensitive claims link to their [sources](#sources). It also adds section 3 on what is specific to a school app, and the examples throughout now use school entities. The change history belongs in version control.

Code samples assume a supported .NET release, the `Microsoft.Extensions.*` packages (Hosting, DI, Options, Http), and `CommunityToolkit.Mvvm`. .NET 10 is the current LTS release; .NET 8 and .NET 9 reach end of support on November 10, 2026.

## Contents

1. [Component architecture](#1-component-architecture)
2. [Roles and permissions](#2-roles-and-permissions)
3. [School management concerns](#3-school-management-concerns)
4. [Design checklist](#4-design-checklist)
5. [Decisions that shape the design](#5-decisions-that-shape-the-design)
6. [Applying this to Pencil2](#6-applying-this-to-pencil2)

[How to use this document](#how-to-use-this-document) · [Sources](#sources)

## How to use this document

Not every section applies to every app. Pick the profile that matches yours:

| Profile | Read and adopt | Skip or defer |
| :--- | :--- | :--- |
| **Standalone** (local database, no server) | 1.1–1.6; 2.1 for why in-app roles are not a boundary; 2.2–2.5; 2.8; 3 | 2.6, and the token and permission-refresh parts of 2.7 |
| **Online-only** (API, no local data) | 1.1–1.6; 2.1–2.7; 3 except 3.9 | Local database backup and migrations (1.3), the outbox (1.4), 2.8 |
| **Offline-capable** (local data plus sync) | Everything | Nothing |

In every profile, get these right first, because they are expensive to change later: the layer boundaries (1.1), the startup pipeline and exception hooks (1.3, 1.4), the permission checks in code (2.4, 2.5), and the school-year and cycle context (3.1), which every table and query depends on. The attached-property helper (2.5), UI smoke tests (1.6), and the optional project splits (1.5) can wait until the app needs them.

---

## 1. Component architecture

### 1.1 Layers and dependency rules

```text
┌────────────────────────────────────────────────────────────────┐
│ PRESENTATION  (edge: talks to the user)                        │
│   Views (XAML or forms)  <-- data binding -->  ViewModels      │
│   UI services : dialogs, navigation, file pickers, and the     │
│                 interfaces ViewModels use to reach them        │
└───────────────────────────────┬────────────────────────────────┘
                                │ depends on (calls use cases)
                                ▼
┌────────────────────────────────────────────────────────────────┐
│ CORE  (your app logic; no UI and no infrastructure references) │
│   Application : use cases, ports (interfaces), session state   │
│   Domain      : entities, business rules, permission policies  │
│   Application uses Domain; Domain depends on nothing           │
└────────────────────────────────────────────────────────────────┘
                                ▲
                                │ depends on (implements the ports)
┌───────────────────────────────┴────────────────────────────────┐
│ INFRASTRUCTURE  (edge: talks to the outside world)             │
│   Data access        : EF Core (IDbContextFactory), Dapper     │
│   API clients & auth : HttpClient, token provider, handler     │
│   Background workers : IHostedService (sync, polling, timers)  │
│   OS, devices, prefs : files, tray, USB, user-settings.json    │
└────────────────────────────────────────────────────────────────┘

┌────────────────────────────────────────────────────────────────┐
│ COMPOSITION ROOT  (app entry point; the only code that sees    │
│ every layer): builds the Host, registers DI, runs startup      │
└────────────────────────────────────────────────────────────────┘

┌────────────────────────────────────────────────────────────────┐
│ CROSS-CUTTING  (used by every layer through abstractions)      │
│   DI and hosting | Options | Logging | Error boundary          │
└────────────────────────────────────────────────────────────────┘
```

Arrows show **compile-time dependencies**, and they always point toward Core. At runtime a ViewModel calls a use case, and the use case reaches infrastructure through an interface that Core declares and Infrastructure implements; the composition root connects the two. That keeps business logic and ViewModels testable without a database or a UI thread, and lets you swap SQLite for a server API later without touching core logic.

Ground rules:

- **Interfaces live with the layer that needs them.** Ports that use cases call (`IStudentRepository`, `ISyncApiClient`) belong to Application; for the current time, inject the built-in `TimeProvider` instead of writing an `IClock`. UI-service interfaces (`IDialogService`, `INavigationService`) belong to Presentation, because only ViewModels use them. A use case should never show a dialog.
- **Core references no UI framework and no infrastructure package** (no WPF types, no EF Core, no `HttpClient` handlers). When Core needs the UI thread (session-state notifications, for example), it asks for it through a port such as `IUiDispatcher`, which Presentation implements.
- **One class library per layer, once the app grows.** A small app can start with folders in one project (section 1.5), with architecture tests (section 1.6) guarding the boundaries. After the split, the compiler enforces them too, and the tests catch what it cannot.
- **"Core" means Domain plus Application.** The Application layer's project is named `MyApp.UseCases` (section 1.5).

### 1.2 Responsibilities

| Component | Responsibility | Typical .NET choices |
| :--- | :--- | :--- |
| **Views** | Display data and capture input; no business logic | XAML (WPF, WinUI, Avalonia, Uno) or WinForms |
| **ViewModels** | Hold one screen's state and commands; never touch controls, keeping them unit-testable; own a `CancellationTokenSource` per screen | `CommunityToolkit.Mvvm`, `INotifyPropertyChanged` |
| **UI Services** | Dialogs, file pickers, notifications, and screen navigation without exposing controls to ViewModels; their interfaces live in Presentation next to the ViewModels that use them | Custom `IDialogService` and `INavigationService`, implemented in the UI project |
| **Session State** | Shared observable state across screens (active school year and cycle, online/offline status, unsaved-work guards); raises change notifications on the UI thread through an injected `IUiDispatcher` and is reset on sign-out | Singleton state store (`IAppSession`) in Application; the dispatcher port is implemented in Presentation |
| **Application** | Use cases such as "import the Massar student list" or "save a grade sheet"; coordinates domain objects, calls infrastructure through ports, and runs the authorization check (section 2.5) | Plain service classes or command/query handlers |
| **Domain** | Entities, value objects, business rules, and resource policies; no UI or I/O references | Plain C# classes and records |
| **Data access** | Persistence, migrations, and mapping using short-lived units of work; a *shared* server database is reached through an API, never directly (section 2.1) | EF Core (`IDbContextFactory<T>`) or Dapper with SQLite for local data |
| **API clients & Auth** | Talking to servers, attaching Bearer tokens, refreshing expired tokens transparently, timeouts and retries | `HttpClient` via `IHttpClientFactory`, a thin `DelegatingHandler`, a singleton `ITokenProvider`, `Microsoft.Extensions.Http.Resilience` |
| **Background workers** | Offline sync queues, device polling, and periodic permission refreshes; each loop catches, logs, and retries on its own | `BackgroundService` (`IHostedService`) |
| **User Settings** | Writable per-user preferences (theme, window size/position, recent files, grid filters), written atomically (temp file, then replace) | JSON file in `Environment.SpecialFolder.LocalApplicationData` |
| **OS and devices** | Files, system tray, notifications, USB or serial devices | `System.IO`, OS APIs, `System.IO.Ports` |
| **Cross-cutting** | Dependency injection, validated read-only startup configuration, logging, and the global error boundary (one UI-thread hook plus two process-wide hooks) | `Microsoft.Extensions.Hosting`, Options, `ILogger`, Serilog |

### 1.3 Wiring: composition root, factories, and startup pipeline

Everything is wired once at startup, in the entry-point project (the composition root). Because desktop apps do not have an HTTP request scope, avoid registering EF Core `DbContext` or repositories as singletons: a singleton `DbContext` is not thread-safe and leaks memory by tracking entities forever. Register `IDbContextFactory<T>` instead. For child ViewModels that need runtime parameters (such as a `StudentId`), register a factory delegate that passes the value in through the constructor:

```csharp
var host = Host.CreateDefaultBuilder(args)
    // Shortcuts and file associations can start the app from any working directory,
    // so anchor appsettings.json to the install folder.
    .UseContentRoot(AppContext.BaseDirectory)
    // The default builder validates scopes only in the Development environment, and desktop
    // installs rarely set DOTNET_ENVIRONMENT. Without this, a scoped service captured by a
    // singleton silently becomes a singleton in every real run.
    .UseDefaultServiceProvider(o =>
    {
        o.ValidateScopes = true;
        o.ValidateOnBuild = true;
    })
    .ConfigureServices((context, s) =>
    {
        // Options: bind and validate (ApiOptions is a plain class with a string BaseUrl property).
        // ValidateOnStart alone runs only inside host.StartAsync(), after migrations and sign-in,
        // so the bootstrapper also runs the validators right after Build() (step 3 below).
        // The trailing slash matters: "https://host/api/v1" + "students" resolves to "https://host/api/students".
        s.AddOptions<ApiOptions>()
            .Bind(context.Configuration.GetSection("Api"))
            .Validate(o => Uri.TryCreate(o.BaseUrl, UriKind.Absolute, out var u)
                           && u.Scheme == Uri.UriSchemeHttps
                           && u.AbsolutePath.EndsWith('/'),
                      "Api:BaseUrl must be an absolute https URL that ends with '/'")
            .ValidateOnStart();

        // One failing worker must not stop the whole host (the UI would keep running without sync)
        s.Configure<HostOptions>(o =>
            o.BackgroundServiceExceptionBehavior = BackgroundServiceExceptionBehavior.Ignore);

        // Data access: short-lived DbContext per operation, never a singleton DbContext
        s.AddDbContextFactory<AppDbContext>(opt =>
            opt.UseSqlite(context.Configuration.GetConnectionString("LocalDb")));
        s.AddTransient<IStudentRepository, SqliteStudentRepository>();

        // HTTP and auth: a thin handler plus a singleton provider that owns the tokens and the refresh lock.
        // Handlers run in registration order, outermost first. The auth handler goes after the
        // resilience handler so every retry attempt carries a current token, not the first one.
        s.AddSingleton(TimeProvider.System);                 // token expiry checks; tests substitute FakeTimeProvider
        s.AddSingleton<ITokenProvider, TokenProvider>();
        s.AddTransient<AuthenticationDelegatingHandler>();
        // Only if the app syncs with a server (section 2.6); a standalone app skips this block.
        var sync = s.AddHttpClient<ISyncApiClient, SyncApiClient>((sp, c) =>
            c.BaseAddress = new Uri(sp.GetRequiredService<IOptions<ApiOptions>>().Value.BaseUrl));
        // Separate statements: AddStandardResilienceHandler returns a pipeline builder, not the client builder.
        sync.AddStandardResilienceHandler(o => o.Retry.DisableForUnsafeHttpMethods());
        sync.AddHttpMessageHandler<AuthenticationDelegatingHandler>();
        // The token endpoint gets its own client WITHOUT the auth handler: a refresh sent through
        // that handler would wait for the refresh lock it already holds.
        s.AddHttpClient("identity");

        // Application: session state and use cases. ICurrentUser is declared in Domain and
        // implemented in Infrastructure from the sign-in result (section 2.5).
        s.AddSingleton<IAppSession, AppSession>();
        s.AddSingleton<ICurrentUser, CurrentUserService>();
        s.AddTransient<GradeService>();

        // Background workers (they run only after host.StartAsync()). They are singletons, so they
        // resolve typed HTTP clients per loop iteration instead of injecting them (pitfalls below).
        s.AddHostedService<OfflineSyncWorker>();
        s.AddHostedService<PermissionRefreshWorker>();

        // Presentation: UI services, messaging, ViewModels, windows
        s.AddSingleton<IUiDispatcher, WpfUiDispatcher>();   // the port Core and ViewModels use to reach the UI thread
        s.AddSingleton<IMessenger>(WeakReferenceMessenger.Default);   // inject IMessenger; tests pass their own
        s.AddSingleton<IDialogService, DialogService>();
        s.AddSingleton<INavigationService, NavigationService>();
        s.AddTransient<MainViewModel>();

        // Child ViewModel with a runtime parameter: the value arrives through the constructor,
        // everything else comes from DI. The container does not track the instance, so the
        // navigation service disposes it when the screen closes.
        s.AddSingleton<Func<long, StudentCardViewModel>>(sp =>
            studentId => ActivatorUtilities.CreateInstance<StudentCardViewModel>(sp, studentId));

        // Windows are per session, never singletons (see "Session shell" below)
        s.AddTransient<MainWindow>();
        s.AddTransient<LoginWindow>();
    })
    .Build();
```

**Why the ViewModel factory looks like this.** Runtime values arrive through the constructor, so there is no `Initialize(studentId)` method and no half-built ViewModel. `ActivatorUtilities.CreateInstance` also keeps the instance out of the container's tracking: a transient `IDisposable` resolved from the root provider is held, and therefore leaked, until the provider is disposed. The navigation service owns the ViewModel and disposes it when the screen closes.

This only removes the ViewModel itself from tracking. Its dependencies are still resolved from the root provider, so a transient `IDisposable` dependency is still held until exit. Either keep a ViewModel's dependencies singleton or non-disposable (a repository that only holds `IDbContextFactory<T>` qualifies), or create the screen inside its own DI scope (`CreateAsyncScope()`) and dispose the scope with the screen.

**Session shell.** Create the main window and its root ViewModel after each sign-in, and close and dispose both at sign-out. A singleton window breaks the sign-out rule in section 1.4 in three ways: a closed WPF window cannot be shown again (`Show()` throws), a window kept open holds the previous user's `DataContext`, and a transient `MainViewModel` injected into a singleton window becomes a singleton too. A DI scope per session (`CreateAsyncScope()`, disposed at sign-out) gives everything the shell creates one disposal point. In WPF, closing the main window ends the app under `ShutdownMode.OnMainWindowClose`, so set `OnExplicitShutdown` before closing the shell for a sign-out, and call `Shutdown()` yourself when the user actually exits.

**Units of work.** One short-lived context per repository call keeps repositories simple, but it also means two repository calls cannot share a transaction. When a use case must change several aggregates atomically, give that use case its own unit of work, for example a DI scope per use case (`IServiceScopeFactory.CreateAsyncScope()`) with a scoped context, instead of relying on several independent contexts.

**Startup bootstrapper.** Before showing the first window, run an asynchronous startup pipeline from the framework's entry point (WPF `OnStartup`, WinUI and Uno `OnLaunched`, Avalonia `OnFrameworkInitializationCompleted`, WinForms `Main`):

1. Create a bootstrap logger and attach the global exception handlers (section 1.4), before anything else can fail.
2. Enforce a single instance (a named mutex) if the app owns a local database or a sync queue. Coming after step 1, a failure here is logged. Keep the mutex in a field for the app's lifetime (a local variable gets garbage-collected, which releases it), and match its name to the data it protects: include the user's SID when the data is per user. A machine-wide name blocks a second Windows user on the same PC, and opening a mutex that another user created can throw `UnauthorizedAccessException`; treat that as "already running", not as a crash. Forward the command line (a file to open, for example) to the running instance over a named pipe.
3. Build the host and run the options validators at once (snippet below), so a bad `appsettings.json` stops startup with a clear message before anything reads it.
4. Show a lightweight splash or loading state.
5. Back up the local database through SQLite, not by copying the file (see "SQLite backup and restore" below). Refuse a database whose applied migrations include one this build does not know (an older version was installed over a newer one) instead of running against a newer schema. Then run migrations (`await db.Database.MigrateAsync()`). If migration fails, restore the backup and show a recovery dialog instead of crashing on every launch.
6. Load user preferences (`user-settings.json`), attempt silent sign-in from the token cache, and load permissions (fresh from the API, or the unexpired offline cache).
7. Call `await host.StartAsync()` so the background workers begin. Workers must idle while the user is signed out.
8. Show `LoginWindow` if authentication is required; after sign-in, create the session shell (above).

```csharp
// Step 3, right after Build(). ValidateOnStart checks otherwise run inside host.StartAsync()
// (step 7), after migrations and sign-in have already read the options.
host.Services.GetService<IStartupValidator>()?.Validate();   // .NET 8–10; throws OptionsValidationException
```

On .NET 11, `IStartupValidator` is obsolete (SYSLIB0066); resolve `IAsyncStartupValidator` and await its `ValidateAsync` instead. Without this step, validation still happens, but late: the first code that reads `IOptions<ApiOptions>.Value` throws, which here is the silent sign-in in step 6, and a sign-in `catch` can then report a configuration error as "offline".

**SQLite backup and restore.** EF Core creates SQLite databases in WAL mode, so committed changes can sit in the `-wal` file, and a plain file copy taken then (or after a crash) can be inconsistent. Back up through SQLite instead: `SqliteConnection.BackupDatabase` or `VACUUM INTO 'path'` both write a consistent single file (the backup API blocks writers while it runs, which is fine at startup). To restore, dispose every context, call `SqliteConnection.ClearAllPools()` (Microsoft.Data.Sqlite pools connections, and a pooled handle keeps the file open on Windows), delete the leftover `-wal` and `-shm` files, and only then swap the file in; a stale WAL file applied to the restored database corrupts it. Keep the database on a local disk. WAL needs memory shared on one host and does not work over a network file system, and in other journal modes SQLite's file locking is unreliable on some network file systems and has led to corrupted databases. A database on a share recreates section 2.1's shared-database problem and adds corruption risk. If several PCs need the same data, they need a server.

**Shutdown.** Call `await host.StopAsync()` with a bounded timeout, then `host.Dispose()`, and flush the logger (`Log.CloseAndFlush()` with Serilog).

Common pitfalls:

- **Building the host does not run hosted services.** Without `StartAsync()` the sync worker never starts.
- **Scope validation is off in production by default.** `Host.CreateDefaultBuilder` enables `ValidateScopes` and `ValidateOnBuild` only in the Development environment. Set both explicitly (as in the sample) and use the same options in test hosts, so a broken graph fails at startup and in CI instead of on first navigation. It matters for EF Core in particular: `AddDbContextFactory` also registers the context type itself as scoped, so without validation, a class that injects `AppDbContext` and is resolved from the root provider silently gets one context for the life of the app.
- **A crashed worker takes more than itself down.** An unhandled exception in `BackgroundService.ExecuteAsync` kills that worker, and by default (since .NET 6) it also stops the host. In a desktop app that silently halts all background work while the UI keeps running. Catch, log, back off, and retry inside each worker's loop, and keep `BackgroundServiceExceptionBehavior.Ignore` as a safety net.
- **WPF can exit when the splash closes.** If the splash or login window is the only window left, closing it ends the app. Set `ShutdownMode` to `OnExplicitShutdown` during startup and switch to `OnMainWindowClose` once the main window is up. Switch back before closing the shell for a sign-out ("Session shell" above).
- **Singletons pin typed HTTP clients.** A typed client is meant to be short-lived. Injected into a singleton (every hosted service is one), it keeps one handler chain forever, so the factory's handler rotation never happens and DNS changes are missed. In a worker, create a scope per loop iteration and resolve the client from it, or inject `IHttpClientFactory`.
- **The standard resilience timeouts are short for file transfers.** `AddStandardResilienceHandler` defaults to 10 seconds per attempt and 30 seconds in total, which cuts off large imports, exports, and uploads. Give those clients their own timeout settings.
- **Before .NET 10, workers could start on the UI thread.** The synchronous part of `BackgroundService.ExecuteAsync`, up to its first `await`, ran on the thread that called `StartAsync`, which in step 7 is the UI thread. .NET 10 runs all of `ExecuteAsync` as a background task. A plain `IHostedService.StartAsync` still runs on the caller's thread, so keep it short.

### 1.4 Decisions to make early

- **Threading.** Only the UI thread may touch controls, and depending on the framework also bound properties, bound collections, and `CanExecute` notifications. Run slow I/O with `async`/`await` (or `Task.Run` for CPU-bound work) and pass `CancellationToken` and `IProgress<T>` down through services; give each screen a `CancellationTokenSource` and cancel it when the screen closes. Never block on async code (`.Result`, `.Wait()`), which deadlocks on the UI thread, and use `async void` only for event handlers. Keep Application and Infrastructure code independent of the UI context (`ConfigureAwait(false)` in those layers) and let ViewModels resume on the UI thread. When code must hop to the UI thread explicitly (a timer callback, a message from a worker, a session-state change), go through an injected `IUiDispatcher` (`bool CheckAccess()`, `Task InvokeAsync(Action)`) rather than `Application.Current.Dispatcher`; tests then substitute a synchronous fake, and the code stays framework-neutral. Blocking the UI thread is the most common desktop bug.
- **Global exception boundary.** Unlike a web app, where one middleware catches every error, a desktop app has three separate entry points for unhandled exceptions. Wire all three to the logger and to one user-friendly error dialog. The tables after this list show what each hook can and cannot do.
- **Component communication.** Use direct calls through interfaces for commands/requests, and a weak messenger (`WeakReferenceMessenger` from `CommunityToolkit.Mvvm`) for loose broadcasts across screens (for example `GradesSavedMessage`, `ActiveYearChangedMessage`, or `PermissionsUpdatedMessage`). Messages are delivered synchronously on the publisher's thread, so a subscriber that touches UI must marshal to the UI thread first. ViewModels can derive from `ObservableRecipient` and set `IsActive` while their screen is shown, which registers and unregisters message handlers automatically. Standard C# `event` subscriptions between long-lived services and short-lived ViewModels are a classic memory leak. Inject `IMessenger` rather than calling `WeakReferenceMessenger.Default` from code: `ObservableRecipient` has a constructor that takes it, and tests can pass their own messenger and assert what was sent. Decide who may publish: the messenger lives in `CommunityToolkit.Mvvm`, which is UI-framework neutral but still an MVVM package. If Application and Infrastructure should not reference it, give them a small port (`IAppEvents.PermissionsChanged()`) and let a Presentation adapter forward to the messenger.
- **Data ownership.** Decide where the truth lives (local database, server, files) and how schema changes migrate on app update (back up first, and plan for a failed migration). For offline edits, settle the mechanics early: a local outbox table of pending changes, an idempotency key on every request so a retry cannot duplicate work, a conflict policy (last write wins, server wins, or merge and prompt), and how sync status is shown to the user.
- **Sign-out and session lifecycle.** Define what "signed out" does in code: cancel in-flight work, stop or idle background workers, clear tokens from secure storage, clear the in-memory permission snapshot and session state, close the session shell and dispose its ViewModels (section 1.3), and (on shared machines) remove user-scoped local data. Switching users must never leave the previous user's data or permissions in memory.
- **UI framework and shipping.** WPF is the mature Windows-only choice, WinUI 3 is the newer Windows option, WinForms is quickest for simple internal tools, and Avalonia or Uno cover cross-platform. Target a supported .NET release (.NET 10 for new work). For distribution and auto-updates, evaluate Velopack, MSIX, or ClickOnce; whichever you choose, code-sign the binaries and update packages and serve updates over HTTPS. Packaged (MSIX) apps may have writes to per-user app-data folders virtualized and removed on uninstall, while unpackaged apps do not, so decide early where the local database and settings live.

#### The three global exception hooks

| Hook | Catches | Can the app continue? | What to do |
| :--- | :--- | :--- | :--- |
| **UI-thread hook** (framework-specific, next table) | Exceptions on the UI thread: event handlers, bindings, `async void` | Sometimes: only if you mark it handled and app state is still consistent | Log, show one friendly dialog, mark recoverable errors handled; otherwise shut down gracefully |
| `TaskScheduler.UnobservedTaskException` | Faulted tasks that nobody awaited (fire-and-forget) | Yes: it does not terminate the process by default, and it fires only when the task is garbage-collected, so timing is unpredictable | Log at error level, call `e.SetObserved()`, and fix the missing `await` |
| `AppDomain.CurrentDomain.UnhandledException` | Exceptions on any other thread | No: the runtime terminates the process after the handler returns | Log and flush the logger (a dialog from here is unreliable); write a crash marker so the next launch can offer recovery or a report |

#### The UI-thread hook by framework

| Framework | UI-thread hook | Entry point and notes |
| :--- | :--- | :--- |
| WPF | `Application.DispatcherUnhandledException` (set `e.Handled = true` to continue) | `OnStartup`; see the `ShutdownMode` pitfall in section 1.3 |
| WinForms | `Application.ThreadException`, after calling `Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException)` before the first window is created | `Main` |
| WinUI 3 | `Microsoft.UI.Xaml.Application.UnhandledException` | `OnLaunched` |
| Avalonia | `Dispatcher.UIThread.UnhandledException` (and `UnhandledExceptionFilter`); also wrap `Main` in try/catch | `OnFrameworkInitializationCompleted` |
| Uno Platform | `Application.UnhandledException` (behavior varies by target platform) | `OnLaunched` |

Marking an exception as handled does not prove the app can safely continue. Recover locally where you can, and treat the global hooks as logging, reporting, and last-resort mitigation. Show one dialog, not one per exception in a cascade.

### 1.5 Keep it proportional

Don't over-split a small app. A single project with `Views`, `ViewModels`, `Services`, and `Data` folders is fine as long as ViewModels and services never reference UI controls. Split into separate class libraries once it grows:

```text
MyApp.sln
├── MyApp.Domain           entities, rules, permission policies; references nothing
├── MyApp.UseCases         use cases, ports, session state; references Domain
├── MyApp.Infrastructure   EF Core, HTTP, token provider, workers, OS; references UseCases and Domain
├── MyApp.UI               Views, ViewModels, UI services, composition root; references the others
└── MyApp.Tests            unit, integration, and architecture tests
```

Two optional refinements as the app keeps growing:

- **Split the entry point.** Move the composition root into a thin `MyApp.App` project that references everything, and let `MyApp.UI` reference only `MyApp.UseCases` and `MyApp.Domain`. A ViewModel can then no longer use an Infrastructure type by accident.
- **Split the ViewModels** into a framework-neutral project that targets plain `netX.0` instead of `netX.0-windows`. They then run on any CI agent and can be shared between, say, a WPF head and an Avalonia head.

> **Naming tip:** Name the application-layer project `MyApp.UseCases` instead of `MyApp.Application`. A namespace called `MyApp.Application` collides with `System.Windows.Application` (WPF), `Microsoft.UI.Xaml.Application` (WinUI), and `Avalonia.Application`, so `Application.Current` stops compiling inside your own namespaces. An existing `MyApp.Application` project is not worth renaming for this alone; fully qualify `System.Windows.Application.Current` (or keep those calls behind `IUiDispatcher` and the UI services, which also limits how many places need it).

### 1.6 Testing and enforcement

- **Domain and policies:** plain unit tests that run in milliseconds. The role-by-permission matrix (section 2.3) becomes a data-driven test.
- **Use cases:** test against fakes of the ports, including the "permission denied" paths.
- **ViewModels:** test with fake `IDialogService` and `INavigationService`, a synchronous fake `IUiDispatcher`, and a test `IMessenger`; assert that `CanExecute` flips when a `PermissionsUpdatedMessage` arrives.
- **Infrastructure:** integration tests against SQLite, and a fake `HttpMessageHandler` for the auth handler. Cases worth having: N parallel `401` responses cause exactly one token refresh, a replayed `POST` keeps its body, a streamed body is not replayed, and a request to another host never carries the token. For SQLite, a restore after a failed migration leaves no `-wal` file behind and opens cleanly.
- **Sessions:** sign in as one user, sign out, sign in as another, and assert through a `WeakReference` (after a forced garbage collection) that no ViewModel from the first session is still alive.
- **Architecture tests** (for example with NetArchTest.Rules or ArchUnitNET): Domain references nothing; UseCases references neither UI nor Infrastructure; ViewModels do not reference UI-framework control namespaces; every use case is gated by a permission check (section 2.5). Test for the check itself, not a proxy for it: a test that only proves a service *injects* the current-user dependency still passes when a new method forgets to call it.
- **Composition:** build the production service collection with `ValidateScopes` and `ValidateOnBuild` on, so a missing registration fails the test run.
- **UI smoke tests:** a few end-to-end checks of startup, sign-in, and navigation with a UI-automation tool such as FlaUI.

---

## 2. Roles and permissions

### 2.1 The trust boundary

A desktop app runs on hardware you don't control: anyone can decompile or patch the binary, inspect memory, or skip the client and call your backend directly. Checks in the UI and the application layer give fast UX feedback, but can always be bypassed. Real security enforcement must happen on a server you control.

```text
┌────────────────────────────────────────────────────────────────┐
│ DESKTOP APP  (untrusted public client)                         │
│                                                                │
│   Views and ViewModels      UX only: hide or disable + tooltip │
│          │                                                     │
│          ▼                                                     │
│   Application layer         Fail fast, friendly errors         │
└───────────────────────────────┬────────────────────────────────┘
                                │ short-lived access token
- - - - - - - - - - - trust boundary - - - - - - - - - - - - - - -
                                ▼
┌────────────────────────────────────────────────────────────────┐
│ SERVER YOU CONTROL  (the real gate)                            │
│                                                                │
│   API                       Authoritative: policy per request  │
│          │                                                     │
│          ▼                                                     │
│   Database                  Backstop: row-level security       │
└────────────────────────────────────────────────────────────────┘
```

Everything that crosses the boundary is untrusted input. The server derives permissions from its own data on every request; it never trusts a role claim, an `isAdmin` flag, or a permission list sent by the client. A school, cycle, or scope ID in a request is a claim to verify, not a fact: check that the caller may act in that school and cycle before using it.

If the desktop app talks to a shared database directly using an embedded connection string, in-app roles are decorative—anyone can extract the credentials from the binary or memory and connect with a database client. Put an API in between, or use per-user database authentication backed by row-level security.

### 2.2 Data model

Keep three core concepts—users, roles, and permissions—with many-to-many links from users to roles and from roles to permissions:

```text
Users            (Id, Name, ...)
Roles            (Id, Name)
Permissions      (Id, Key)                              e.g. "grades.close"
UserRoles        (UserId, RoleId, ScopeType, ScopeId)   scope is part of the key; global = ('Global', '')
RolePermissions  (RoleId, PermissionId)
```

- **The permission catalog is owned by code.** Keys are constants in the Domain project and are seeded or synced into `Permissions` on deploy. Roles and role assignments are data that admins edit. A key the code does not know is ignored, which means deny.
- **Admin-editable roles are a default, not a rule.** With a small, fixed set of roles (say, four), a role-to-permission map in code is simpler: no role-editing UI, no migration of role data, and fewer ways to lock everyone out. Keep the `Roles` and `RolePermissions` tables for when admins genuinely need to define roles. Either way, code checks permissions, and the matrix in section 2.3 is the test.
- **Plan how new keys reach existing roles.** A release that adds `absences.justify` must also say who gets it. With roles in code, the role map grants it, and the matrix test puts the change in front of the reviewer. "Admin holds every permission" is acceptable when it lives in that one map, because tests and audits still read it there. With admin-editable roles, mark the built-in roles as system roles (not deletable or renamable), have the release's migration grant new keys to them explicitly, and leave custom roles for an admin to update.
- **Don't use NULL for "global".** Nullable scope columns inside a unique key behave differently across databases (some allow duplicate NULL rows), so the same global assignment can be stored twice. Store an explicit `Global` scope instead.
- **Decide whether scopes nest.** Sections belong to a level and levels to a cycle: does a supervisor assigned to the collégial cycle automatically manage every collégial section? If yes, model the hierarchy (parent pointer or closure table) and evaluate "does this scope cover the resource" in exactly one place. If no, require exact matches. Either way, a user's effective permissions are the union over all assignments whose scope covers the resource.

### 2.3 Role-by-permission matrix (example)

Write this matrix before any code. It doubles as the specification for unit tests of your policy layer. The roles and keys below are an illustration; Pencil2's real matrix is `RoleCapabilities` (section 6).

| Permission | Viewer | Teacher | Supervisor | Principal | Admin |
| :--- | :---: | :---: | :---: | :---: | :---: |
| `students.view` | ✓ | ✓ | ✓ | ✓ | ✓ |
| `students.edit` | | | ✓ | ✓ | ✓ |
| `absences.edit` | | ✓ | ✓ | ✓ | ✓ |
| `grades.edit` (own classes, section 3.3) | | ✓ | | ✓ | ✓ |
| `grades.edit.all` | | | | ✓ | ✓ |
| `grades.close` / `grades.reopen` (section 3.2) | | | | ✓ | ✓ |
| `support.view` (social and health notes, section 3.3) | | | | ✓ | ✓ |
| `reports.export` | | | ✓ | ✓ | ✓ |
| `imports.run` | | | | ✓ | ✓ |
| `users.manage` | | | | | ✓ |

### 2.4 Design rules

- **Check permissions, not roles.** `IsInRole("Principal")` breaks the day someone adds a `"Deputy principal"` role, while `CanAnywhere("grades.close")` doesn't. Roles are just admin-editable bundles of permissions.
- **Default to deny.** No permission means no access. Avoid explicit deny rules unless you truly need them, since they make effective permissions hard to reason about.
- **Scope when needed.** Let a role assignment carry a `ScopeType` and `ScopeId` (in a school, usually the cycle; sometimes a level or section), so a collégial supervisor isn't automatically a qualifiant supervisor.
- **Use policies for data-dependent rules.** Rules like *"a teacher enters grades only for their own classes"*, *"grades are read-only once the term is closed"*, or *"only staff who follow a student see their health notes"* depend on the resource state. Write them as small, testable policy classes (`IResourcePolicy<GradeEntry>`) rather than inventing roles like `Teacher3ACMath`.
- **No hidden bypass.** There is no `if (user.IsAdmin) return true` shortcut in use cases or policies. Admin is a role that holds its permissions explicitly, in role data or in the code role map (section 2.2), so tests, audits, and code all see the same rules.
- **Permissions are constants, not scattered strings.** Define `Permissions.GradesClose` once in the Domain project, named `resource.action`.
- **Checks are cheap and consistent.** `Can()` is called from `CanExecute` and bindings constantly, so it must be an in-memory lookup with no I/O. Keep the permission set in an immutable snapshot that is swapped atomically on refresh, so a reader never sees a half-updated set.
- **Explain denials.** Policies return a reason that the UI can show in a tooltip and that support can find in logs.

### 2.5 Where checks live in the layers

| Layer | Role in permissions |
| :--- | :--- |
| **Domain / Core** | Permission constants (`Permissions.GradesClose`), `ICurrentUser`, `Scope`, and `IResourcePolicy<T>` rules (pure C#, fast to unit test) |
| **Application** | The in-app gate: each use case declares the permission it needs (`[RequiresPermission(...)]`), a pipeline step or decorator enforces it before the use case runs (with `CanAnywhere`, because an attribute carries no scope), and any `IResourcePolicy<T>` is evaluated for the specific resource |
| **Infrastructure** | Implements `ICurrentUser` from the sign-in result, loads and caches the permission set (with an expiry, when offline), and raises a permissions-changed notification (through the `IAppEvents` port or the messenger, section 1.4) when the effective set actually changes. Client-side logs are diagnostic; the audit trail of record is written by the server |
| **Presentation** | Binds `CanExecute` and visibility to `Can(...)`, `CanAnywhere(...)`, or an attached-property helper. Disable a control (with a tooltip from `PolicyResult.Reason`) when users know the feature exists; hide it when they shouldn't |
| **Server (API, DB)** | The authoritative gate: verifies permissions and resource policies on every request, with row-level security as a backstop |

```csharp
// ---- Domain --------------------------------------------------------------
// A class, not a record struct: default(Scope) would be a scope with null parts that is not Global.
public sealed record Scope
{
    public static readonly Scope Global = new("Global", "");

    public Scope(string type, string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        ArgumentNullException.ThrowIfNull(id);
        (Type, Id) = (type, id);
    }

    public string Type { get; }
    public string Id { get; }
}

public interface ICurrentUser
{
    Guid UserId { get; }              // Guid.Empty when signed out
    bool IsAuthenticated { get; }

    // Both checks are O(1) and non-blocking: they read an immutable snapshot that is swapped
    // atomically on refresh. CanExecute and bindings call them constantly, so they never do I/O.

    // True if an assignment that grants the permission has a scope covering `scope`.
    bool Can(string permission, Scope scope);

    // True if the user holds the permission under any assignment, in any scope.
    // A coarse check for the structural gate and for showing a feature at all.
    bool CanAnywhere(string permission);
}

public readonly record struct PolicyResult(bool Allowed, string? Reason = null)
{
    public static PolicyResult Allow() => new(true);
    public static PolicyResult Deny(string reason) => new(false, reason);   // the reason feeds the tooltip
}

public interface IResourcePolicy<in TResource>
{
    PolicyResult Evaluate(ICurrentUser user, TResource resource);
}

// ---- Application ---------------------------------------------------------
public sealed class PermissionDeniedException(string permission, string? reason = null)
    : Exception(reason ?? $"Missing permission: {permission}")
{
    public string Permission { get; } = permission;
}

public static class AuthorizationExtensions
{
    public static void Require(this ICurrentUser user, string permission, Scope scope)
    {
        if (!user.Can(permission, scope)) throw new PermissionDeniedException(permission);
    }

    // Carries the policy's reason, so the error the user sees matches the tooltip.
    public static void Require(this PolicyResult result, string permission)
    {
        if (!result.Allowed) throw new PermissionDeniedException(permission, result.Reason);
    }
}

// Published by the permission service only when the effective set actually changed.
// It is delivered on the publisher's thread, so UI subscribers must marshal to the UI thread.
public sealed record PermissionsUpdatedMessage;
```

Scope rules. Each one is a unit test:

- `Can(p, s)` is true when some assignment grants `p` with a scope that covers `s`. `Scope.Global` covers every scope; whether other scopes cover each other is the nesting decision in section 2.2.
- An assignment scoped to the collégial cycle does not cover the qualifiant cycle, and it does not satisfy `Can(p, Scope.Global)`.
- `CanAnywhere(p)` is true for any assignment that grants `p`, scoped or global. It answers "may this user use the feature at all", never "may they act on this record".
- There is no optional scope parameter. With one, a caller that left it out could not tell whether it got "global only" or "any scope".

A data-dependent rule, written as a small policy:

```csharp
// The use case loads this from the database: the grade cell plus the facts the rules need.
public sealed record GradeEntry(
    string CycleCode, string Section, string SubjectCode, int Term,
    Guid? AssignedTeacherUserId,     // from the year's teaching assignments
    bool TermClosed);                // from the term state (section 3.2)

public sealed class EditGradePolicy : IResourcePolicy<GradeEntry>
{
    public PolicyResult Evaluate(ICurrentUser user, GradeEntry entry)
    {
        var cycle = new Scope("Cycle", entry.CycleCode);

        if (!user.Can(Permissions.GradesEdit, cycle))
            return PolicyResult.Deny("You can't enter grades for this cycle.");

        if (entry.TermClosed)
            return PolicyResult.Deny("This term is closed. Ask the principal to reopen it.");

        // Own classes only, unless the user may edit every class (a permission, not a role check).
        if (!user.Can(Permissions.GradesEditAll, cycle) && entry.AssignedTeacherUserId != user.UserId)
            return PolicyResult.Deny("You can only enter grades for classes you teach.");

        return PolicyResult.Allow();
    }
}
```

**Make the in-app gate structural, not a habit.** Writing `Require(...)` at the top of every use case fails open the day someone forgets it. Instead, let each use case declare what it needs and have a pipeline step or decorator check it before the handler runs:

```csharp
// No school year or cycle parameter: the handler reads both from the session (section 3.1).
[RequiresPermission(Permissions.GradesClose)]
public sealed record CloseTermCommand(int Term) : ICommand;
```

Add an architecture test that fails the build when a use case carries none of three markers: `[RequiresPermission]`, `[AllowAnyAuthenticatedUser]`, or `[AllowUnauthenticated]`. The last one is for the few use cases that must run before anyone is signed in: sign-in itself, first-run setup, and password recovery. Have the test print that list, so a new entry shows up in code review.

Plain service classes with several methods are harder, because one attribute per class cannot say that `Delete` needs more than `Update`. Two workable options:

- **Attribute per method, enforced by a decorator.** Put `[RequiresPermission]` on each public interface method, and wrap the service in a generated or `DispatchProxy` decorator that checks it. The test then only has to prove that every public method carries an attribute.
- **Explicit call per method, enforced by a source or IL scan.** Keep `policy.Require(...)` in each method body, and have the test confirm that every public write method calls it before any repository call. Checking that the class *injects* the current user is not enough: a new method that forgets the call still passes.

An attribute holds only constants, so the gate can only call `CanAnywhere`. Scope- and resource-dependent checks still go through `IResourcePolicy<T>` inside the use case, once it has loaded the resource: `editGradePolicy.Evaluate(user, entry).Require(Permissions.GradesEdit)`.

**Avoiding ViewModel boilerplate.** When a view has many permission-gated buttons, a reusable helper keeps purely visual checks out of ViewModels: an XAML attached property (for example `auth:Permission.Required="grades.close"`) in WPF, WinUI, Avalonia, and Uno, or an `IExtenderProvider` component in WinForms, which has no attached properties. The helper subscribes to `PermissionsUpdatedMessage` and applies the change on the UI thread. Two cautions:

- Don't let the helper and a local binding both write `IsEnabled`. Use `CanExecute` for commands, and the helper for visibility and static gating.
- In WPF, set `ToolTipService.ShowOnDisabled="True"`, or the "why" tooltip never appears on a disabled control.

For commands, derive a base ViewModel from `ObservableRecipient`, handle `PermissionsUpdatedMessage` there, and call `NotifyCanExecuteChanged()` on the active `RelayCommand` instances, on the UI thread.

### 2.6 Signing in and token management

A desktop app is a public client and cannot keep secrets, so never embed a client secret or shared database password in the app. Realistic options:

- **Windows integrated sign-in** on an Active Directory domain: `WindowsIdentity` / Kerberos, with AD groups mapped to roles on the server. It works on domain-joined (or VPN-connected) machines only, and it uses a different HTTP pipeline: configure the primary handler with `UseDefaultCredentials = true` instead of attaching Bearer tokens.
- **OpenID Connect (OIDC) with Authorization Code Flow + PKCE**, in the system browser (RFC 8252) or through an OS broker. Avoid embedded login forms for third-party identity providers.
  - *Microsoft identity:* MSAL.NET (`Microsoft.Identity.Client`) covers Microsoft Entra ID, using the system browser with a loopback redirect or the Windows broker (WAM). For customer-facing sign-in use Microsoft Entra External ID; Azure AD B2C has not been available to new customers since May 1, 2025.
  - *WinUI 3:* `WebAuthenticationBroker` is a UWP-era API that is awkward in desktop apps. Use MSAL.NET with the Windows broker (WAM) for Microsoft accounts and Entra ID, and an OIDC client library (next item) for other providers. The Windows App SDK's `OAuth2Manager` is still experimental: as of August 2026 it ships only in the Experimental channel (package versions with an `-experimental` suffix), not in stable releases, and Microsoft's own page points Microsoft and Entra sign-in to MSAL.NET with WAM. Treat it as an option to re-evaluate, not a production dependency.
  - *Other identity providers* (Keycloak, Auth0, Okta, Duende IdentityServer): a native-app OIDC client library such as `Duende.IdentityModel.OidcClient`, which implements RFC 8252.
- **Your own auth endpoint**, as a last resort. Avoid a "send username and password, get a token" endpoint (the password grant): the app then handles raw passwords and cannot support MFA, and the Windows App SDK's `OAuth2Manager` leaves that grant out for security reasons. If you have no identity provider, run a standards-based identity server and use the same Authorization Code + PKCE flow, with short-lived access tokens and rotating refresh tokens with reuse detection.

Whichever you choose, keep the access token small (user ID and basic claims) and load the user's effective permission set from an API endpoint (`/api/me/permissions`) right after sign-in. Put an ETag or version number on that endpoint so later refreshes are cheap.

**Transparent token refresh.** Centralize token attachment and `401` handling in a thin `AuthenticationDelegatingHandler` registered on `IHttpClientFactory`, and keep the token state and the refresh lock in a singleton `ITokenProvider`. (With MSAL, `AcquireTokenSilent` already caches and refreshes, so the provider can be a thin wrapper around it.)

```csharp
public interface ITokenProvider
{
    // Returns a valid access token; refreshes first if it expires within a skew window (about 1 minute).
    ValueTask<string?> GetAccessTokenAsync(CancellationToken ct);

    // Called after a 401, or by GetAccessTokenAsync near expiry. rejectedToken lets a caller that
    // waited for the lock see that someone else already refreshed.
    ValueTask<string?> RefreshAsync(string? rejectedToken, CancellationToken ct);
}

public sealed record TokenSet(string AccessToken, string? RefreshToken, DateTimeOffset ExpiresAt);

// Registered as a SINGLETON: the lock must be shared by every handler instance.
public sealed class TokenProvider(TimeProvider time) : ITokenProvider
{
    private static readonly TimeSpan Skew = TimeSpan.FromMinutes(1);
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private volatile TokenSet? _current;              // immutable, replaced as a whole; loaded from secure storage at startup

    public ValueTask<string?> GetAccessTokenAsync(CancellationToken ct)
    {
        // Fast path without the lock: almost every request ends here, so requests never queue
        // behind each other while the token is valid.
        var t = _current;
        return t is not null && IsFresh(t)
            ? ValueTask.FromResult<string?>(t.AccessToken)
            : RefreshAsync(t?.AccessToken, ct);
    }

    public async ValueTask<string?> RefreshAsync(string? rejectedToken, CancellationToken ct)
    {
        await _refreshGate.WaitAsync(ct);
        try
        {
            // Another caller may have refreshed while this one waited for the lock.
            if (_current is { } t && t.AccessToken != rejectedToken && IsFresh(t))
                return t.AccessToken;

            // Returns null only when there is no session or the refresh token is rejected (invalid_grant);
            // network errors throw, so the current session survives an outage (step 4 below).
            _current = await ExchangeRefreshTokenAsync(_current?.RefreshToken, ct);   // MSAL: AcquireTokenSilent
            return _current?.AccessToken;
        }
        finally { _refreshGate.Release(); }
    }

    private bool IsFresh(TokenSet t) => t.ExpiresAt - Skew > time.GetUtcNow();
}

public sealed class AuthenticationDelegatingHandler(ITokenProvider tokens, IOptions<ApiOptions> api) : DelegatingHandler
{
    private readonly Uri _apiBase = new(api.Value.BaseUrl);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        // Only our own API, over HTTPS, gets the token. A typed client can still be handed an
        // absolute URL for another host, such as a download link taken from a response.
        if (!IsApiRequest(request.RequestUri))
            return await base.SendAsync(request, ct);

        var token = await tokens.GetAccessTokenAsync(ct);
        request.Headers.Authorization = token is null ? null : new AuthenticationHeaderValue("Bearer", token);
        var response = await base.SendAsync(request, ct);

        if (response.StatusCode != HttpStatusCode.Unauthorized || token is null || !CanResend(request))
            return response;

        var fresh = await tokens.RefreshAsync(token, ct);
        if (fresh is null) return response;                            // refresh rejected; the provider has updated the session

        response.Dispose();
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", fresh);
        return await base.SendAsync(request, ct);                      // same message, retried exactly once
    }

    // Buffered content can be serialized again; a forward-only stream cannot.
    // StringContent and FormUrlEncodedContent derive from ByteArrayContent.
    private static bool CanResend(HttpRequestMessage request) =>
        request.Content is null or ByteArrayContent or JsonContent;

    // By the time a request reaches a handler, HttpClient has resolved it against BaseAddress.
    private bool IsApiRequest(Uri? uri) =>
        uri is { IsAbsoluteUri: true }
        && uri.Scheme == Uri.UriSchemeHttps
        && Uri.Compare(uri, _apiBase, UriComponents.SchemeAndServer,
                       UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0;
}
```

How the pieces fit together:

1. **Proactive refresh.** Before each request, `GetAccessTokenAsync` returns the cached token without taking a lock, and refreshes first only when the token is close to expiry. Most `401`s never happen.
2. **Reactive fallback.** On a `401`, call `RefreshAsync(rejectedToken)` and resend the same request once. The "a request can be sent only once" rule is enforced by `HttpClient.SendAsync`, not inside the handler pipeline, so a handler may call `base.SendAsync` again with the same message, as retry handlers do. What limits a resend is the content: buffered content (strings, bytes, JSON, forms) serializes again, while a forward-only stream does not. For streamed uploads, return the `401` and rely on proactive refresh, or clone the request with buffered content if you must retry. A `401` normally means the server rejected the request before processing it, so the resend is safe.
3. **Single flight.** One `SemaphoreSlim(1, 1)`, owned by the singleton provider and not by the handler. `IHttpClientFactory` builds a handler chain per client and recycles it (every 2 minutes by default), so a lock inside a handler would not be shared. The lock is taken only to refresh. After taking it, compare the rejected token with the current one and skip the refresh if it already changed.
4. **Failure handling.** If the identity provider says the refresh token is invalid, expired, or revoked (`invalid_grant`), move the session to signed-out and prompt for login. If the failure is only a network error or timeout, keep the session (offline mode) and retry later; a dropped Wi-Fi connection must not sign anyone out.
5. **Permissions are separate from tokens.** A new token does not mean new permissions. Refresh permissions on sign-in, on a timer, and on `403`, and raise the permissions-changed notification only when the set actually differs from the cached one.
6. **Only your API sees the token.** The handler compares scheme, host, and port with `ApiOptions.BaseUrl` before attaching it; any other request goes out without an `Authorization` header.
7. **Handler order and the token endpoint.** Register the auth handler after the resilience handler (section 1.3), so each retry attempt runs it again and carries a current token; assigning the header replaces it, so running it twice is harmless. Call the token endpoint through a client that does not include the auth handler, or a refresh would wait on the lock it already holds.

### 2.7 Practical details

- **Refresh permissions** on sign-in, periodically in a background worker, and whenever the server returns `403` (or `401` after a failed token refresh). For offline mode, cache the permission manifest in per-user storage with a strict expiry, and treat offline approvals as provisional until the server accepts them. The cached manifest only drives UX; it is never a security boundary. That is also why a server signature on it adds little: the code that verifies the signature runs on the user's machine and can be patched. A checksum to detect corruption is enough; spend the effort on server-side enforcement instead.
- **Store tokens in OS-native secure storage**—never in plain JSON settings files. Use DPAPI (current-user scope) or Credential Manager on Windows, Keychain on macOS, and `libsecret` on Linux (libraries like `Microsoft.Identity.Client.Extensions.Msal` abstract all three platforms automatically). Credential Manager entries are small (roughly 2.5 KB), so larger blobs usually go in a DPAPI-protected file. DPAPI protects against other users and offline disk access, not against code running as the same user.
- **Audit sensitive actions** (who, what, resource ID, timestamp, outcome) on the server. Client-side logs help diagnose problems but are not evidence, because the user controls the machine.
- **Never leave nobody able to manage users.** State it as an invariant on the permission, not the role: after any change to users, role assignments, or role permissions, at least one active account holds `users.manage` in the `Global` scope. A check for "the last Admin" misses the admin who edits the Admin role itself and removes `users.manage`. Check the invariant in the same transaction as the change, and serialize these changes, or two admins demoting each other at the same moment both pass.
- **Transport and logging hygiene.** Never disable TLS certificate validation in release builds. Keep tokens, secrets, and personal data out of logs by redacting in the logging pipeline, and keep stack traces out of user-facing dialogs.
- **Sign-out** clears tokens, the permission snapshot, session state, and user-scoped caches (section 1.4).
- **Ship signed.** Code-sign the binaries and update packages, and serve updates over HTTPS.
- **Unit test the policy layer** directly against the role-by-permission matrix and edge-case resource states; because it lives in Core, tests run in milliseconds without spinning up UI or database infrastructure.

### 2.8 Standalone apps

With no server, nothing outside the user's control enforces anything. In-app roles then act as a workflow safeguard: they keep a secretary from deleting a school year by mistake, and they attribute each change to a named account. They are not a security boundary against whoever controls the Windows account.

- **Know what unlocks the data.** Database encryption (SQLCipher, or SQLite3 Multiple Ciphers) protects a stolen file or disk. Who else can open the database depends on where the key comes from:
  - *A key derived from the app password:* only someone who knows the password can open the database, but a forgotten password needs a recovery path (for example, a recovery key the owner stores offline).
  - *A key wrapped with DPAPI (current user):* anyone running as that Windows user can unlock it without a prompt, inside or outside the app. If several people share one Windows account, each of them can read the database with any SQLite tool, whatever their in-app role.
  - Many apps wrap the key both ways, DPAPI for convenience and a password or recovery key for portability. The threat model should say which secret defends against which threat.
- **Pick the encryption build deliberately.** Starting with SQLitePCLRaw 3.0, its free `bundle_e_sqlcipher` and `bundle_e_sqlite3mc` packages are deprecated. The maintained options are Zetetic's commercial SQLCipher packages, SQLite3 Multiple Ciphers (open source, and able to open SQLCipher databases), or building either from source.
- **Shared Windows accounts are the common case** in small offices and schools. If a viewer must truly be unable to read or change the data, give people separate Windows accounts with per-user file ACLs, or require the app password to unlock the key and not only to sign in. Moving sensitive operations into a privileged local service is the heavier alternative.
- **Local audit logs provide attribution, not evidence.** Anyone who can open the database can edit the audit table. Writing audit rows in the same transaction as the change still matters, because it keeps the log consistent for honest users.
- **Local accounts need hashing, lockout, and recovery.**
  - Hash passwords with Argon2id (OWASP's minimum is 19 MiB of memory, 2 iterations, 1 degree of parallelism) or scrypt (N=2^17, r=8, p=1). Use PBKDF2-HMAC-SHA256 with at least 600,000 iterations if FIPS compliance requires it; .NET has it built in (`Rfc2898DeriveBytes.Pbkdf2`). Store the algorithm and parameters with each hash, and rehash on the next successful sign-in when they change.
  - Lock an account out after repeated failures, with a growing delay, and persist the counter so a restart does not reset it. Lockout protects only the running app: an offline copy of the database or key file can be attacked without it, so the hashing parameters carry the real weight.
  - Plan recovery before the first release. Another admin can reset a forgotten password. The last admin needs a recovery key generated at setup and stored offline; if the database key depends on that password, losing both means losing the data.
- **Keep the database on a local disk.** A database on a network share used by several PCs is the shared-database setup from section 2.1 without the server, plus the corruption risk described in section 1.3. If several machines need the same data, that is the point to add a server.
- **Keep the policy layer the same as in a server-backed design.** Permission constants, `ICurrentUser`, and policy classes cost little. If the app later gains a server (sync, several sites), the same policies move to the API and become the real gate.

---

## 3. School management concerns

Sections 1 and 2 apply to any desktop app. This section covers what a school management app adds: a school calendar that drives the data, rules that depend on that calendar, sensitive data about minors, Arabic and French text, files from the ministry and other systems, and a single PC that is often the only copy of the data. Section 5 lists the decisions these raise, and section 6 maps them to Pencil2.

### 3.1 School year and cycle context

- **Every row carries its school year, and most carry a cycle.** Students, enrolments, grades, absences, timetables, and teaching assignments are all per year. Natural keys include the year (student code plus year, teacher PPR plus year). Index the filters every screen uses, with school year, cycle, and section first.
- **The session owns the active year and cycle.** Use cases read them from the session through a port (an actor provider that returns the user, roles, and active cycle), never from method parameters, so a screen cannot write into a year or cycle the user did not select or may not use. Imports bind the same context and fail closed when either is missing.
- **The cycle is the permission scope.** Per-user cycle access rows map to `Scope("Cycle", code)` (section 2.5). Switching cycle re-checks access, and a user with one cycle never sees the switcher.
- **Switching year is an event, not a property change.** Run the year's activation hooks (seeding its rule sets, for example) and await them before screens refresh, then publish `ActiveYearChangedMessage`. Open screens reload or close, after the unsaved-work guard. Decide who may change the year for everyone (persisted) and who only for their own session.
- **Give the year a lifecycle.** Store each year's start and end dates as data (in Morocco, 1 September to 31 July by default) instead of deriving them from the month, so a calendar change needs no release. Decide its states (preparing, active, closed) and what each allows. A closed year is read-only through the same policy mechanism as a closed term (3.2), not through scattered checks. Rollover creates the next year from the current one: structure and rules (sections, subject coefficients, teaching assignments, rule sets) carry over, results and absences never do, and students move by promotion decisions. Deleting a year is an admin-only soft-delete cascade inside one unit of work, after a backup.

### 3.2 Terms, class councils, and locks

- **Results have a calendar.** Grades belong to a term or semester, and the class council validates them; letters to families about absences are based on a closed period. After that point the data must stop changing silently.
- **Let the school define its terms.** The number of terms, their names, and their dates can change every year, so don't hard-code them. An authorized user enters each year's term calendar on a settings screen, and rollover offers the previous year's structure as a starting point.
- **Model the lock as data plus a policy.** Store the state of each term (and month, if absences need it) in a table: open, closed, or reopened, with who and when. Every grade and absence write policy reads it (`GradeEntry.TermClosed` in section 2.5), so the UI disables the cell with the same reason the use case returns. Closing and reopening are separate permissions (`grades.close`, `grades.reopen`), each audited with a reason.
- **Imports respect locks during validation.** A grade file for a closed term is rejected in the preview with its own code, not half-committed.
- **Printed documents come from locked data.** A report card printed twice must show the same numbers. Generate it only from a closed term, or mark it as provisional.

### 3.3 Who may see and change which student data

- **Teachers work on their own classes.** Load the year's teaching assignments (teacher, section, subject) together with the permission snapshot so the check stays in memory, and express the rule as a policy over `grades.edit` and `grades.edit.all` (section 2.5). The same pattern covers "a supervisor records absences only for their cycle".
- **Sensitive categories get their own permissions.** Health and disability notes, social and economic situation, guardian contacts, risk indicators, and support sessions concern minors and are more sensitive than names and grades. Give each category a permission (`support.view`, `support.edit`) and apply it to tabs and fields, not only to the page. Lists, search results, and dashboards never show these fields.
- **Exports and prints follow the same rules.** An Excel export or a printed list includes a sensitive field only when the user holds its permission and the document is about it. Export code calls the same policy rather than its own copy of the rule.
- **Collect and keep less.** Don't add fields that no screen or document uses. Decide how long to keep former students' records, sensitive notes, and the audit log, and settle the legal basis and retention periods with the school's legal adviser (in Morocco, processing personal data falls under law 09-08, supervised by the CNDP). Retention then runs as an audited background job, like any allowlisted bulk delete.
- **Parents and guardians are data subjects, not users,** in a standalone app. Anything sent to them (letters, convocations) is a document generated from the database and logged with what was sent and when.

### 3.4 Arabic and French text

- **One canonical normalizer, in Domain.** Fold diacritics and tatweel, alef variants, taa marbuta, alef maqsura, and Arabic-Indic digits, and collapse whitespace. Use it for list search and for import matching. Store the normalized value in its own column with a normalizer version, and recompute rows whose version differs after the normalizer changes. If imports need a stricter key (no spaces, extra hamza folds), make it a separately named function and document the difference, so nobody swaps one for the other.
- **Arabic sort order needs .NET.** SQLite compares text by code point, which does not give Arabic alphabetical order. Sort in .NET with `StringComparer.Create(CultureInfo.GetCultureInfo("ar"), ignoreCase: true)`, which is fine for one section or class. For paged lists over thousands of rows, store a sort key, or accept code-point order and say so.
- **Display in the user's language, store invariant.** Arabic is the default UI language and French the second, both in resource files. Persist dates as UTC ISO-8601 text and numbers with the invariant culture. Grade input accepts `12,5`, `12.5`, and Arabic-Indic digits: normalize first, and never parse with the current culture alone.
- **Right to left, with left-to-right islands.** Set `FlowDirection="RightToLeft"` on window roots, and switch codes, phone numbers, school years (`2025/2026`), and Massar codes back to left to right. In generated text and PDFs, wrap left-to-right runs in Unicode isolates (U+2066 to U+2069) so mixed strings such as `3APIC-2` do not reorder.

### 3.5 Calculation rules and parity

- **Rules are pure Domain functions over versioned data.** Averages, coefficients, thresholds and mentions, promotion decisions, absence aggregation, and risk indicators take inputs plus rule data and return results, with no I/O. Rule data (coefficients per year, cycle, level, stream, and subject; official and school-specific sets) lives in tables per school year, and resolution fails closed: a missing rule is an error the user sees, never a default coefficient of 1.
- **Write the numeric policy down once.** Pick the number type and rounding mode (half-up to two decimals, banker's rounding, or an exact replica of a legacy implementation), put it in one function, and test the `.5` cases.
- **Prove parity with pinned fixtures.** When replacing an existing system, generate input and output fixtures from it, pin each file by SHA-256, and add a test that also asserts the number of engines and cases, so a fixture cannot be edited or dropped silently. Record deliberate differences in a separate file.
- **One computation path.** The value on screen, on the report card, and in an export comes from the same use case. Reports never recompute.

### 3.6 Imports from the ministry and other systems

Schools receive files they do not control: ministry student lists and grade sheets (Massar), staff lists, timetable-generator output (FET), spreadsheets, and the previous application's database. Treat each one as untrusted input and run it through one pipeline:

1. **Read** with a reader that owns one template and recognizes its version. An unknown template is rejected with its own code, never parsed with another template's columns.
2. **Validate** row by row. Rejects carry a stable code and a row number, and are never fixed automatically.
3. **Preview** the dry run with its diff: new, changed, unchanged, and rejected rows. Changing existing marks requires explicit confirmation.
4. **Commit** the confirmed preview in one unit of work, with one audit row per run. Re-check the file's hash between preview and commit, and expire staged previews.
5. **Undo** by batch ID where the data allows it (grade imports, for example).

Bind the destination year and cycle from the session, and fail closed if either is missing. Re-running the same file must change nothing (match on natural keys). Match people with the normalizer plus an alias table, and send unresolved names to a worklist instead of guessing. Read large files off the UI thread, with progress and cancellation.

### 3.7 Report cards and printed documents

- **One reporting component behind a port** (`IReportRenderer` or `IPrintService`), with a catalog that lists each report's ID, page size and orientation, letterhead use, and required fields. Rendering fails closed when a required field is missing.
- **Letterhead from the school's identity.** Ministry, regional academy, provincial directorate, and school name come from the school-identity settings captured at setup, not from templates.
- **Test Arabic before choosing a library.** The PDF library must shape Arabic (joined letter forms), lay out right-to-left paragraphs, keep numbers in order inside Arabic text, and embed fonts. Try it with real names and mixed codes before committing to it.
- **Render off the UI thread.** Only the print dialog and the preview window run on it. Large batches (a report card for every student) report progress and can be cancelled.
- **Test the data, and a few documents.** Unit-test each report's data model. For documents with legal weight (report cards, certificates), keep a few snapshot tests that extract the PDF's text and compare it with a reference. Many PDF writers store Arabic glyph runs in visual order, so extracted text can come out reversed: compare against a reference extracted the same way, or compare rendered page images.

### 3.8 Data volume and data entry

- **Size it.** A secondary school has from a few hundred to a few thousand students per year. Absences are recorded per student per session, so they reach hundreds of thousands of rows per year, and several years stay in the database.
- **Filter and page in the database,** with year, cycle, and section first, and use `AsNoTracking()` for reads. Paging after loading every row only hides the cost.
- **Keep grid virtualization on.** WPF's `DataGrid` virtualizes rows by default. Grouping (unless `VirtualizingPanel.IsVirtualizingWhenGrouping="True"`), `ScrollViewer.CanContentScroll="False"`, or placing the grid inside a `StackPanel` or an outer `ScrollViewer` turns it off.
- **Bulk entry is one unit of work.** Saving a section's absences or a grade sheet batches the upsert in one transaction. Measure it at realistic sizes and record the result.
- **Data entry is keyboard-first.** Grade and absence sheets move with Enter and Tab, validate inline, and never open a dialog per cell.

### 3.9 Running on a school PC

- **The PC is often the only copy.** Automatic backups on the same disk (on exit, before migrations, before key changes) protect against a bad update, not against a dead disk or a stolen PC. Add a "back up to a USB drive or another disk" command that verifies the copy it writes, remind the principal when the last off-machine copy is older than a set number of days, and test restores on a schedule: validate the external copy, or restore it into a temporary location.
- **Encrypted backups need their key.** Print the recovery key at setup and store it apart from the USB backups (section 2.8).
- **Update outside the busy weeks.** Avoid forced updates during exams and class councils; every update backs up before migrating (section 1.3).
- **Several offices, several PCs.** With a standalone design, each PC has its own database. Don't share one database file over the network (section 1.3). Combining data from several PCs needs the sync design from section 1.4 and a server.
- **Make support possible.** The error dialog shows an error ID that also appears in the log, logs live under the user's LocalAppData with a retention limit, and a "copy diagnostics" command collects the version, logs, and settings, without student data.

---

## 4. Design checklist

The body explains each item; this list is for design and code review.

- [ ] Layer dependencies point inward and are guarded by architecture tests; Core reaches the UI thread only through `IUiDispatcher`
- [ ] One composition root; content root set to the install folder; `ValidateScopes` and `ValidateOnBuild` on in production and in test hosts
- [ ] Short-lived contexts (`IDbContextFactory<T>`); use cases that change several aggregates share one unit of work
- [ ] Child ViewModels are created by factories with constructor parameters and disposed by their owner; their dependencies are not transient disposables, or they live in a per-screen scope
- [ ] The main window and its root ViewModel are created per session and disposed at sign-out; no window is a singleton
- [ ] Startup order: logger and exception hooks, single-instance guard, host build plus options validation, SQLite backup (not a file copy) with a schema-downgrade check and migrations, settings and sign-in and permissions, `host.StartAsync()`, first window. Shutdown stops the host and flushes the log
- [ ] Workers resolve typed HTTP clients per iteration; file-transfer clients have their own resilience timeouts
- [ ] Workers catch, log, and retry inside their loops, and idle while signed out
- [ ] All three exception hooks wired to the logger; one dialog per failure cascade
- [ ] Sign-out clears tokens, permissions, session state, and user-scoped caches
- [ ] Code checks permissions, not roles; default deny; no admin bypass; resource policies return reasons
- [ ] `Can(permission, scope)` and `CanAnywhere(permission)` follow the scope rules in section 2.5, each covered by a test
- [ ] Every use case carries `[RequiresPermission]`, `[AllowAnyAuthenticatedUser]`, or `[AllowUnauthenticated]`, and a test proves that each gated method invokes the check (not merely that a dependency is injected)
- [ ] At least one active account always holds `users.manage`, checked in the same transaction as each user or role change; new permission keys reach existing roles explicitly
- [ ] Server-backed: enforcement on the API and database; no shared secrets in the client; single-flight token refresh with a lock-free fast path; tokens in OS-native storage, sent only to the API host over HTTPS; the token endpoint is called without the auth handler
- [ ] Standalone: the threat model says which secret unlocks the data and what in-app roles do and do not protect; password hashing, lockout, and recovery decided; the database stays on a local disk
- [ ] School year and cycle on every relevant table; use cases take both from the session, never from parameters; a year switch runs its activation hooks and reloads open screens
- [ ] Year lifecycle and rollover rules decided; closed years and closed terms are enforced by policies, and reopening is a separate, audited permission
- [ ] Teachers edit only their assigned classes (if they sign in); sensitive student categories have their own permissions, applied to fields, exports, and prints
- [ ] Retention for former students, sensitive notes, and the audit log decided with legal advice
- [ ] One versioned Arabic normalizer for search and matching; Arabic sort order handled; invariant culture for storage; right to left with left-to-right islands
- [ ] Calculation rules are pure, versioned per school year, fail closed on a missing rule, share one rounding function, and are pinned by parity fixtures
- [ ] Imports run read, validate, preview, confirmed commit, and undo, with one audit row per run
- [ ] Documents come from one renderer with a catalog and tested Arabic shaping, render off the UI thread, and use data from closed terms
- [ ] Lists filter and page in the database; grid virtualization stays on; bulk entry is one unit of work
- [ ] Off-machine backups with a reminder, and a scheduled restore test
- [ ] Role-by-permission matrix covered by data-driven tests; N parallel `401` responses cause exactly one refresh
- [ ] TLS validation intact; logs free of tokens and personal data; binaries and updates code-signed

---

## 5. Decisions that shape the design

Each answer changes the design in specific ways.

1. **Identity provider.** Will users sign in with corporate accounts (Active Directory / Entra ID), or does the app need its own identity store and login flow?
   - *Corporate accounts:* Windows integrated sign-in on domain-joined machines, or OIDC with Authorization Code + PKCE through MSAL.NET. The server maps groups, roles, or claims from the token to permissions.
   - *Own identity store:* run a standards-based identity server and use the same OIDC flow, with MFA, lockout, and refresh-token rotation. Avoid a custom password-for-token endpoint (section 2.6).
   - *Standalone:* local accounts with a strong password hash, lockout, and a recovery path; see section 2.8 for the parameters and for what they can and cannot protect.
2. **Target platforms.** Is the app strictly Windows-only (WPF / WinUI 3), or does it need to run on macOS and Linux (Avalonia / Uno)?
   - *Windows only:* DPAPI, Credential Manager, the Windows broker, and Windows-only UI APIs are all available.
   - *Cross-platform:* put secure storage, system-browser sign-in, the UI dispatcher, and the UI-thread hook behind small per-platform abstractions, and keep ViewModels in a framework-neutral project (section 1.5).
3. **Connectivity model.** Is the app strictly online-only against an API, offline-capable with background sync, or purely standalone on a local machine?
   - *Online-only:* no local database to migrate and no sync worker; handle outages with clear errors and retries.
   - *Offline-capable:* add the outbox, idempotency keys, a conflict policy, and a permission cache with an expiry (sections 1.4 and 2.7).
   - *Standalone:* there is no server to enforce anything, so roles are a workflow safeguard rather than a security boundary (section 2.8).
4. **Scoping rules.** Are permissions global across the whole school, or can a user hold different roles per cycle, level, or section?
   - *Global:* every assignment uses the explicit `Global` scope, and policies stay simple.
   - *Scoped:* keep `ScopeType` and `ScopeId` on assignments and decide whether scopes nest (section 2.2).
5. **Deployment and user model.** Is it one user per machine, or shared PCs, kiosks, and remote or virtual desktops with several users?
   - *Shared machines:* keep everything sensitive in per-user storage, clear state strictly on sign-out, add an idle lock, and leave no cached data for the next user (section 1.4). If people also share one Windows account, see section 2.8.
6. **Data sensitivity and compliance.** Does the app handle regulated or confidential data?
   - *Yes:* add encryption of local data at rest, audit retention rules, idle timeouts, limits on what may be cached offline, and a fast way to revoke access (for example pushed permission updates instead of timer polling).
7. **School-year lifecycle.** Is a year ever closed, and what may still change afterwards? What carries over to the next year?
   - *Closed years:* add the year state, enforce read-only access in the policies, and allow corrections only through an audited reopen (section 3.1).
   - *No closing:* say so explicitly. Old years then stay editable, and documents reprinted from them can change.
8. **Term closing.** Who closes a term after the class council, and can it be reopened?
   - *Locks:* a term-state table, `grades.close` and `grades.reopen` permissions, and policies that read the state (section 3.2).
   - *No locks:* mark printed report cards as provisional, and audit every change to a grade.
9. **Teacher accounts.** Do teachers sign in and enter their own grades, or does the administration enter them?
   - *Teachers sign in:* load teaching assignments and enforce the own-classes policy (section 3.3).
   - *Administration only:* teachers have no accounts, and grade entry is an administrative permission scoped by cycle.
10. **Sensitive data and retention.** Which sensitive categories does the school record, who sees each one, and how long is each kept?
    - Per-category permissions applied to fields, exports, and prints; retention jobs; and legal sign-off before release (section 3.3).
11. **One PC or several.** Will more than one office need the same data?
    - *One PC:* stay standalone, with off-machine backups and restore tests (section 3.9).
    - *Several PCs:* design sync and a server before the second PC is installed; a shared database file on the network is not an option (section 1.3).

---

## 6. Applying this to Pencil2

Pencil2 (`dotnet/Pencil2.sln`) is a standalone WPF app on an encrypted SQLite database (SQLCipher), so section 2.8 is the relevant security model. Sections 2.6 and most of 2.7 apply only if the sync work in `docs/dotnet-migration/future-sync.md` is built.

### 6.1 Owner decisions (October 28, 2026)

These answer the open gaps in section 6.2. Each one names the work it creates. The tasks, order, and acceptance tests are in `docs/dotnet-migration/school-architecture-plan.md`.

1. **School-year calendar and closing.** A school year runs from 1 September to 31 July of the next calendar year: 2026/2027 runs from 1 September 2026 to 31 July 2027.
   - The year is editable from its start date through its end date. From 1 August it is closed: read-only for everyone, with an audited reopen by `principal` or `admin` for corrections, limited in time (7 days by default, at most 30). Once closed, its dates can't be edited, and turning the system clock back doesn't reopen it.
   - Once a year closes, sessions default to the following year if the calendar has one, so August work (rollover, Massar imports) happens in the preparing year. The closed year stays available for reading and printing.
   - Store the start and end dates per year as data, defaulting to 1 September and 31 July, so a change to the ministry calendar needs no release.
   - Terms and their locks inside a year follow decision 6.
2. **Teachers write only for their own classes.** A `teacher` account may write grades and absences only for a section (and, for grades, a subject) that has a `confirmed`, active row in `teacher_teaching_assignments` for the active year and cycle.
   - The other roles that write grades today (`principal`, `supervisor`, `external-guardian`, `educational-specialist`) keep cycle-wide writes through a new `Capability.GradesWriteAll`; `teacher` does not get it. Admin and developer keep every capability through `RoleCapabilities`.
   - Work: link `UserAccount` to `Teacher` (no link exists today), load the user's assignments with the session so the check stays in memory, and apply the policy on every grade and absence write path, screens and imports alike, with the grade sheet disabling cells the teacher cannot edit.
   - Reading other classes stays as page access allows today.
3. **Sensitive profile data gets per-category capabilities.** Replace the single `ProfileWrite` with read and write capabilities per category: health, social and economic, guardian contacts (the `followup` tab), and guidance. Apply them to profile tabs and fields, to the CSV export, and to prints; lists and search results never show these fields.
   - Proposed starting map, to confirm when the matrix test is reviewed: health, social, and economic go to `principal` and `social-specialist`; guidance to `principal` and `educational-specialist`; guardian contacts to the roles that already hold `CorrespondenceWrite`. Admin and developer keep every capability.
4. **Audit retention.** Keep the 730-day live window (`systemLogsRetentionDays`, D-RF9 and D-RF30). When a year closes on 1 August, keep that year's audit rows in an encrypted archive stored with the backups: a year-end backup set, taken again each time a reopened year closes, with earlier sets kept. This meets the yearly export in `questions.md` Q17 without keeping every row in the live database forever; update Q17 to match. How long archives and former students' records are kept still needs legal advice (section 3.3).
5. **PDF rendering ships in v1.** Implement `IReportRenderer` and a real `IPrintService` (preview, PDF export, print) for the 10 documents in `ReportCatalog`, with the letterhead from school identity, and remove `NotConfiguredPrintService`. Rendering runs off the UI thread. The existing `FlowDocument` list printing can stay until each list has a PDF template. The code comments plan for QuestPDF; before adopting it:
   - Run the Arabic test from section 3.7 (joined letters, right-to-left paragraphs, mixed numbers and codes, embedded fonts) and record the result in `decisions.md`.
   - Confirm license eligibility for the owner (decision 8). QuestPDF's Community License (version 3.0, effective 6 July 2026) covers individuals and organizations under USD 1 million in annual gross revenue, and academic institutions using it for their own educational administration; it excludes other public-sector entities. If the owner does not qualify, budget a paid license or pick another library that passes the same Arabic test.
6. **Term calendar entered by the school, every year.** Terms are not fixed: their number, names, and dates change from year to year, so the app hard-codes none of them. Users with `SchoolSettingsWrite` (principal and admin today) enter them on a term-calendar screen.
   - Each period is a row: school year, cycle, code (the value stored in `GradeRecord.Semester`), Arabic and French names, start and end dates, optional class-council date, and a state (open, closed, or reopened) with who and when. The year's start and end dates from decision 1 are edited on the same screen.
   - Validation: periods lie inside the year's dates, do not overlap, and are ordered. A closed period cannot be edited or deleted until it is reopened, a period's code cannot change once grades use it, and a period that already has grades cannot be deleted. Once a year and cycle has a calendar, grades with an unknown period code are refused.
   - At rollover, the new year starts with a copy of the previous year's structure (names and order, without dates or states), which the user then edits.
   - The user closes a period from this screen after its class council (`grades.close`) and may reopen it with a reason (`grades.reopen`). Both actions are audited. Grade writes for a closed period are refused, and so are absence writes dated inside one. Imports reject such rows during validation, and the grade sheet disables them with the same reason.
7. **Off-machine backups to a USB drive or another disk.** Add a "Back up to external drive" command for `principal` and `admin`.
   - The user picks the target folder once per PC. The app warns when the target is on the same drive as `%LOCALAPPDATA%\Pencil2`. It cannot reliably tell a USB hard disk from an internal one, so it doesn't try.
   - The command creates a fresh backup, then copies the whole set (`.db`, manifest, and `.keys.json` sidecar) under a temporary name. It checks the copy's SHA-256 against the manifest, renames it, runs `ValidateBackupAsync` on the copy, and only then rotates the target down to the newest five validated sets.
   - The date of the last successful external copy is stored in settings. After 7 days without one, `principal` and `admin` see a reminder at sign-in.
   - A "Verify external backup" command validates a copy on the drive without restoring it, and a restore screen calls `RestoreBackupAsync` with a chosen file (no restore UI exists today). When the configured drive is present at exit, the exit backup is copied there as well, as a best effort within the 30-second exit budget, and checked at the next startup.
   - The drive then holds everything needed to open the data with the recovery key (threat model T6). Keep the printed recovery key apart from the drive.
8. **Ownership.** Pencil2 is owned by **CHEKAOUMI**. Under QuestPDF's License Selection Guide, the entity that owns or primarily benefits from the application determines the license, so CHEKAOUMI's status decides. CHEKAOUMI can use the Community License as an individual or as a business under USD 1 million in annual gross revenue, and needs a paid license once that threshold is passed (there is a 90-day transition). Schools that only run the compiled app are end users and need no license of their own. If Pencil2 were instead built for a single school that receives its main benefit, that school's status would count; a publicly funded school falls under the academic-institution category. This is a planning summary, not legal advice; record it in `legal.md` with the other release checks.

Still waiting on others: legal advice on retention (decision 4), confirming the category map (decision 3), and the Arabic PDF test (decision 5).

### 6.2 Where Pencil2 stands

Checked against `docs/dotnet-migration/decisions.md`, `docs/dotnet-migration/threat-model.md`, `dotnet/Directory.Packages.props`, and `dotnet/src` and `dotnet/tests` in October 2026:

| Topic | Pencil2 today | Gap or action |
| :--- | :--- | :--- |
| Scope validation (1.3) | `AppHostFactory` sets `ValidateScopes` and `ValidateOnBuild` in every environment (N16); `TestHost` matches, and `CompositionTests` asserts it | None |
| Startup order (1.3) | The bootstrap logger is the first statement of `App.OnStartup` (D-EH4) | None |
| Single instance (1.3) | `SingleInstanceService` holds a `Global\Pencil2_SingleInstance_v1` mutex in a field; data is per user under `%LOCALAPPDATA%\Pencil2` | A second Windows user on the same PC is blocked while the first has Pencil2 open. Under default mutex security, opening the first user's mutex can also throw `UnauthorizedAccessException`, which `App.OnStartup` would report as a startup failure. Add the user's SID to the name, or treat that exception as "already running" |
| Backup and migrations (1.3) | `EncryptedBackupService` checkpoints the WAL, copies with `VACUUM INTO`, clears connection pools, and validates the copy read-only; `StartupCoordinator` refuses to migrate without a fresh backup (H7) | None |
| Schema downgrade (1.3) | Restore refuses a backup with a newer migration than the build (D-HP2) | `StartupCoordinator.MigrateAsync` has no matching check for the live database. Refuse to open it when its newest applied migration is newer than the build's |
| Session shell (1.3, 1.4) | `ShellWindow` is created with `new` once per run, after login; `LoginService.SignOut` has no caller in `dotnet/src`, so closing the shell exits the app | None today. A sign-out or switch-user command needs the per-session shell from section 1.3 |
| Units of work (1.3) | `IUnitOfWork` with an `AsyncLocal` ambient context (D-HP7) rather than a DI scope per use case | A valid alternative; work inside one unit must stay sequential, as D-HP7 notes |
| Permission model (2.2, 2.3) | One `AccessPolicy` with specific `Capability` values (`StudentsWrite`, `TeachersDelete`, `UserAdmin`, `RuleEdit`, `PageView(id)`, and others) mapped from fixed roles in code; `AccessPolicyTests` covers the role matrix | Matches section 2.2's fixed-role guidance. `RoleCapabilities.CapabilitiesFor` gives Admin and Developer every capability inside that one map, which is how new capabilities reach them; keep it there rather than in individual services |
| Last-admin guard (2.7) | `UserAdmin` counts active users whose role is Admin, under a process-wide `LastAdminGate` | Equivalent to the permission invariant while roles are fixed in code, because the Admin role cannot lose `UserAdmin`. Count holders of `Capability.UserAdmin` instead if roles ever become editable |
| Gate enforcement test (1.6, 2.5) | `ApplicationAuthorizationArchitectureTests` requires write services to inject `IActorProvider` and their source file to name some `Capability`; it counts at least 30 `AccessPolicy` calls overall | The checks are per class. A new write method in a class that already calls `AccessPolicy` elsewhere still passes. Tighten the scan to each public write method |
| UI-thread access (1.4) | `ShellViewModel`, `WpfMessageService`, `WpfRecoveryKeyPrompt`, and others call `System.Windows.Application.Current.Dispatcher` directly | Introduce `IUiDispatcher` when those paths need unit tests; not urgent |
| `Pencil2.Application` name (1.5) | `System.Windows.Application.Current` is fully qualified in about 11 places across `Pencil2.App` and `Pencil2.UI` | Keep the name |
| Messenger (1.4) | `CommunityToolkit.Mvvm` is referenced from `Pencil2.App` only (D-HP11) | Keep it there; use a port if Application ever needs to publish |
| Standalone threat model (2.8) | `threat-model.md` trusts the Windows account and puts same-user processes out of scope; `keys.json` holds a DPAPI `CurrentUser` slot | Add one explicit sentence: anyone on the same Windows account can open the database outside the app, whatever their in-app role, so separate Windows accounts are the control for that |
| SQLCipher build (2.8) | `Directory.Packages.props` pins `SQLitePCLRaw.bundle_e_sqlcipher` 2.1.11 and holds `lib.e_sqlite3` at 2.1.x | The bundle is deprecated from SQLitePCLRaw 3.0 and gets no free updates. Choose Zetetic's packages or SQLite3 Multiple Ciphers (which opens SQLCipher databases) before a SQLite security fix forces the move |
| Year and cycle context (3.1) | `AppSession` implements `ICycleProvider` and `ISchoolYearProvider`; services take the cycle from `IActorProvider` (hardening-plan R1); cycle access lives in `user_cycle_access`; a year switch awaits the activation handlers, is persisted only for admins, then raises `ActiveYearChanged` | None |
| Year lifecycle (3.1) | Deleting a year is a soft-delete cascade (`SoftDeleteCascadeAsync`). No closed or archived year state, and no rollover that copies structure into a new year, were found | Owner decision 1: store start and end dates per year, add the closed state, enforce read-only from 1 August in the write policies, add an audited reopen, and build the rollover |
| Term locks (3.2) | No term, class-council, or month lock was found in Domain, Application, or Infrastructure; grades carry a free-text `Semester` | Owner decision 6: a per-year, per-cycle term calendar entered on a settings screen, with close and reopen actions read by the grade and absence policies and by imports |
| Teacher scope (3.3) | `GradesWrite` goes to every non-viewer role on the grades pages, Teacher included, for the whole session cycle; no teaching-assignment check. Assignments exist in `teacher_teaching_assignments` (teacher, year, cycle, level, section, subject, confidence, active), but `UserAccount` has no link to `Teacher` | Owner decision 2: link users to teachers, add `GradesWriteAll`, and enforce the assignment check on every grade and absence write |
| Sensitive data (3.3) | Profile tabs `economic`, `social`, `health`, `followup` (guardian contacts), and `guidance`, plus risk inputs and support sessions. `ProfileWrite` goes to every non-viewer staff role; no field-level restriction; the CSV export writes rows as they are; audit redaction covers only `users.password_hash` | Owner decision 3: per-category read and write capabilities, applied to tabs, fields, the CSV export, and prints |
| Retention (3.3) | `AuditRetentionService` purges audit rows older than `systemLogsRetentionDays` (default 730 days); `questions.md` Q17 says "indefinite + yearly export"; no retention rule for former students | Owner decision 4: keep 730 days live, export each closed year's audit rows to an encrypted archive, and update Q17. Former-student retention waits for legal advice |
| Arabic text (3.4) | `LookupNormalizer` (version 1) feeds list search through `NormalizedFullName` and lookup matching; `ImportNormalizer.NormalizeKey` is the stricter import key; sorting uses an `ar` `StringComparer` in .NET; `ResxLocalizer` defaults to `ar` and ships a French resource file | None |
| Rules and parity (3.5) | Golden fixtures for 10 engines and 1,128 cases, pinned by SHA-256 (`GoldenManifestTests`); `GradeValues.Round2` replicates JavaScript's `Math.round` | None |
| Imports (3.6) | `ImportPipeline`: kind-specific readers, validators, a staged preview (`ImportStageStore`) with a hash re-check before commit, one audit row per committed run, grade undo by `BatchId`, and an unresolved-name worklist | None |
| Documents (3.7) | `ReportCatalog` lists 10 documents with page size, letterhead, and required fields, but `IPrintService` is `NotConfiguredPrintService`, `IReportRenderer` is unavailable, and no PDF library is referenced. Lists print through WPF `FlowDocument` services on the UI thread | Owner decision 5: required for v1. Arabic test and license check first, then the renderer and print service for the 10 catalog documents, off the UI thread |
| Data volume (3.8) | The database pages students, grades, and the audit reader; `TeacherService`, `StaffAttendanceService`, and `EfCompensationRepository` page in memory after loading; a 5,000-row absence bulk save measured 2.44 s | Move in-memory paging into the database when those lists grow |
| Off-machine backup (3.9) | Encrypted backups go to `backups` under `%LOCALAPPDATA%\Pencil2`, 10 kept, created on exit, before migrations, and on key changes; `IBackupService` has create, validate, restore, and list, but no screen calls restore | Owner decision 7: an external-drive backup command with a verified copy, a 7-day reminder, an external verify command, and a restore screen |

---

## Sources

Version-sensitive claims, checked on October 28, 2026. Re-check them before relying on them in a later release.

- .NET 8 and .NET 9 end of support (November 10, 2026), and .NET 10 LTS support through November 2028: [.NET Blog](https://devblogs.microsoft.com/dotnet/dotnet-8-9-end-of-support/)
- `ValidateOnStart` runs during host startup: [API reference](https://learn.microsoft.com/en-us/dotnet/api/microsoft.extensions.dependencyinjection.optionsbuilderextensions.validateonstart). `IStartupValidator` is obsolete in .NET 11: [SYSLIB0066](https://learn.microsoft.com/en-us/dotnet/fundamentals/syslib-diagnostics/syslib0066)
- `BackgroundService` runs all of `ExecuteAsync` as a task from .NET 10: [breaking change notice](https://learn.microsoft.com/en-us/dotnet/core/compatibility/extensions/10.0/backgroundservice-executeasync-task)
- Standard resilience handler defaults and `DisableForUnsafeHttpMethods`: [Build resilient HTTP apps](https://learn.microsoft.com/en-us/dotnet/core/resilience/http-resilience)
- Handler order and same-message retries under `AddStandardResilienceHandler` (a measured write-up, not official documentation): [startdebugging.net](https://startdebugging.net/2026/09/fix-delegatinghandler-not-running-on-each-retry-with-addstandardresiliencehandler/)
- `OAuth2Manager` available only in the Windows App SDK Experimental channel (page updated August 30, 2026): [Microsoft Learn](https://learn.microsoft.com/en-us/windows/apps/develop/security/oauth2)
- Azure AD B2C closed to new customers since May 1, 2025: [Microsoft Learn](https://learn.microsoft.com/en-us/azure/active-directory-b2c/billing)
- `Duende.IdentityModel.OidcClient` and RFC 8252: [Duende documentation](https://docs.duendesoftware.com/identitymodel-oidcclient/)
- Avalonia `Dispatcher.UIThread.UnhandledException` and `UnhandledExceptionFilter`: [Avalonia documentation](https://docs.avaloniaui.net/docs/app-development/setting-unhandled-exceptions)
- SQLite online backup from .NET: [Microsoft.Data.Sqlite](https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/backup). WAL limits, including network file systems: [sqlite.org/wal](https://www.sqlite.org/wal.html). SQLite on network shares: [sqlite.org/useovernet](https://www.sqlite.org/useovernet.html)
- EF Core creates SQLite databases in WAL mode: the Microsoft.EntityFrameworkCore.Sqlite 10.0.12 assembly contains the `PRAGMA journal_mode = 'wal'` statement it uses when creating a database; see also [efcore#36513](https://github.com/dotnet/efcore/issues/36513)
- SQLitePCLRaw 3.0 deprecates its free encrypted bundles: [SQLitePCLRaw wiki](https://github.com/ericsink/SQLitePCL.raw/wiki/SQLite-encryption-options-for-use-with-SQLitePCLRaw)
- Password hashing parameters: [OWASP Password Storage Cheat Sheet](https://cheatsheetseries.owasp.org/cheatsheets/Password_Storage_Cheat_Sheet.html)
- QuestPDF Community License version 3.0 (effective 6 July 2026) and its eligibility categories: [Community License](https://questpdf.com/license/community.html) and [License Selection Guide](https://www.questpdf.com/license/guide.html). This is a summary for planning, not legal advice
- QuestPDF right-to-left layout (`ContentFromRightToLeft`): [API reference](https://www.questpdf.com/api-reference/content-direction.html). Arabic shaping quality still needs the test in section 3.7
