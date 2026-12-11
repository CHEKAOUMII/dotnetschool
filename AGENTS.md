## Agent skills

### Issue tracker

Issues and specs use local Markdown. Before creating, fetching, or updating
them, read `docs/agents/issue-tracker.md`.

### Triage labels

Use the five default triage labels. Before triaging issues, read
`docs/agents/triage-labels.md`.

### Domain docs

Single-context layout. Before exploring the codebase, read
`docs/agents/domain.md`.

## Runtime & deployment target (PostgreSQL only)

- Production and daily desktop usage run **only** in PostgreSQL server mode (`ServerPilot.Enabled = true` in `dotnet/src/Pencil2.App/appsettings.json`) against `Pencil2.Server` (`https://nibras.flashhub.net/`). SQLite is strictly for automated tests — never switch `appsettings.json` back to `ServerPilot.Enabled = false` or test daily workflows against local SQLite.
- There is one canonical desktop build output: `dotnet/src/Pencil2.App/bin/Debug/net10.0-windows/Pencil2.App.exe` (launched by the Desktop shortcut `Pencil2 (PostgreSQL Server).lnk`). Do not create extra frozen copy folders under `dotnet/artifacts/` unless explicitly requested for release packaging.
- After editing any file in `Pencil2.App` or `Pencil2.UI`, rebuild `dotnet/src/Pencil2.App/Pencil2.App.csproj` so the Desktop shortcut immediately picks up the changes.
- After editing any server or shared project (`Pencil2.Server`, `Pencil2.Application`, `Pencil2.Domain`, `Pencil2.Infrastructure`, `Pencil2.Contracts`), explicitly notify the user (or deploy if requested) that `Pencil2.Server` on `https://nibras.flashhub.net/` must also be rebuilt and redeployed for backend changes to take effect.
