# Performance diagnostics (opt-in)

Local, bounded instrumentation for the Phase 0 measurements in
`docs/page-data-loading-plan.md`. **Off by default**: when the master switch
is unset, startup/nav/DB paths change no behavior — marker calls return
immediately, the heartbeat thread is never started, and the EF interceptors
pass results through untouched. Nothing here writes to the database, changes
the production gate, or alters navigation/activation control flow.

## Enable (set before launch; read once per process, no runtime toggle)

| Variable | Default | Meaning |
|---|---|---|
| `PENCIL2_PERF` | off | Master switch. Enabled only for `1` or `true` (case-insensitive). |
| `PENCIL2_PERF_HEARTBEAT_MS` | `100` | UI-lag threshold for heartbeat events (clamped 10–60000). |
| `PENCIL2_PERF_HEARTBEAT_INTERVAL_MS` | `20` | Heartbeat post interval (clamped 5–1000). |
| `PENCIL2_PERF_SLOW_SQL_MS` | `50` | Command duration at/above which a slow-command event is emitted (clamped 1–60000). Meter histograms record every executed command regardless. |
| `PENCIL2_PERF_MAX_EVENTS` | `500` | Cap on repetitive events per process: heartbeat-lag events have their own cap; DB context/connection/slow-command events share one cap. Excess events are dropped and counted (`pencil2.perf.events_dropped`); meter histograms keep aggregating. |

## Where to read the markers

- **EventSource providers** (for `dotnet-trace collect`):
  `Pencil2-Performance` (app/startup/nav/heartbeat) and
  `Pencil2-Performance-Db` (context/connection/command). Example:
  `dotnet-trace collect --providers Pencil2-Performance,Pencil2-Performance-Db`
- **Meter** `Pencil2.Performance` (for `dotnet-counters`): instruments below.
- **Serilog mirror**: app-side markers also appear in the normal log file
  (`<data dir>/logs/pencil2-*.log`) prefixed `Pencil2Perf`, e.g.
  `Pencil2Perf StartupPhase Phase=shell_ready ...`. DB markers are
  EventSource/Meter-only (Infrastructure has no Serilog dependency).

## Events and counters

App (`PerformanceEventSource`, `PerformanceMarkers`):

| Event | Fields | Semantics / limits |
|---|---|---|
| `StartupPhase` | `phase`, `sinceOriginMs`, `sequence`, `processUptimeMs` | Phases: `onstartup_entry`, `host_created`, `session_ready`, `shell_shown`, `switchers_loaded`, `shell_ready`, `startup_failed`, `app_exit`. Origin is set when `App.OnStartup` begins diagnostics (after the bootstrap logger), so pre-origin runtime is visible only via `processUptimeMs`. `session_ready` includes human dialog time (unlock/login). `shell_ready` = window shown + switchers loaded + home navigation requested/content assigned — the home page's own activation ends later (`PageActivationCompleted`). |
| `NavigationRequested` | `pageId`, `source` (`navigate`/`home`), `sinceOriginMs`, `sequence` | Emitted at `ShellViewModel.NavigateAsync` entry — closest available proxy for the navigation click. Destination-change refreshes do not pass here. |
| `ViewTurnCompleted` | `pageId`, `sinceRequestMs`, `sinceOriginMs` | Posted at Background dispatcher priority after content assignment: execution proves the new view passed a render turn. Not a first-useful-action measure (page data may still be loading). Consumed once per request. |
| `PageActivationCompleted` | `pageId`, `pageType`, `outcome` (`completed`/`cancelled`/`failed`), `durationMs`, `innerDurationMs`, `sinceOriginMs`, `sequence` | End of the shell's shared `ActivateAsync` call; `innerDurationMs` excludes the initial dispatcher yield but **includes the shared database-gate wait** (gate wait vs page work are not separated). Not first-useful-action and not layout/render. |
| `HeartbeatLag` | `lagMs`, `thresholdMs`, `stage`, `sampleSequence` | UI-thread lag above threshold; `stage` is the current route id or `none`. One probe is outstanding at a time, so one stall yields one event (no backlog cascade). Bounded by `PENCIL2_PERF_MAX_EVENTS`. |
| `HeartbeatSummary` | `samples`, `overThreshold`, `maxLagMs`, `droppedEvents`, `durationMs` | Once at shutdown. `maxLagMs` is over all samples. |

Meter histograms/counters: `pencil2.perf.startup_phase_ms` (tag `phase`),
`pencil2.perf.page_activation_ms` (tags `page_id`, `page_type`, `outcome`),
`pencil2.perf.navigation_view_turn_ms` (tag `page_id`),
`pencil2.perf.heartbeat_lag_ms` (over-threshold lags only; tag `stage`),
`pencil2.perf.heartbeat.samples`, `pencil2.perf.heartbeat.over_threshold`,
`pencil2.perf.events_dropped` (tag `category`).

Database (`Pencil2DbPerfEventSource`, `DbPerfDiagnostics`, factory-created
contexts only):

| Event | Fields | Semantics / limits |
|---|---|---|
| `SlowCommand` | `kind` (`reader`/`scalar`/`nonquery`), `durationMs`, `thresholdMs`, `mode` (`sync`/`async`), `contextType` | Executed commands at/above the slow threshold. Failed commands are not timed. EF's reported duration covers command execution as EF measures it (reader execution start…executed), not row consumption/render. |
| `ConnectionOpened` | `durationMs` (-1 when unknown), `mode`, `sameConnectionObjectAgain`, `logicalOpenSequenceWithinContext`, `contextType` | One **EF-level (logical) open** per marker: opening→opened span including key/pragma application. This is **not proof of a physical native open** — Microsoft.Data.Sqlite pool reuse is not observable from EF interceptors. `sameConnectionObjectAgain` only detects the same `DbConnection` object reopened within the same context. |
| `ContextCreated` | `durationMs` | `Pencil2DbContextFactory.CreateDbContext` span (options build + construction; first call may include cipher verification). Model building/compilation on first query is not included. |

Meter: `pencil2.perf.db.command_ms` (every executed command; tags `kind`,
`mode`, `context_type`), `pencil2.perf.db.slow_commands`,
`pencil2.perf.db.connection_open_ms` (known durations only),
`pencil2.perf.db.context_created_ms`, `pencil2.perf.events_dropped`.

## Privacy boundary

Only allowlisted technical tokens (phase names, route ids, type names,
outcome/kind/mode enums) and durations/counts are emitted. The DB record
methods structurally cannot receive SQL text, parameter values, row data, or
credentials — the EF command object is never inspected. Route ids come from
the page registry, never from user-entered data. Overhead itself is part of
the measurement: compare against the same path with diagnostics off.

## Files

- `PerformanceDiagnostics.cs` — options, App EventSource/Meter, marker facade.
- `UiHeartbeatMonitor.cs` — bounded heartbeat thread + pure aggregator.
- Infrastructure: `DbPerfDiagnostics`, `Pencil2DbPerfEventSource`,
  `DbPerfConnectionInterceptor`, `DbPerfCommandInterceptor` in
  `Pencil2DbContextFactory.cs` (registered after the pragma interceptor on
  every factory-created context).
