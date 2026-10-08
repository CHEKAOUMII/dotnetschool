# Pass-3 verification report (W10: pins, theme AA, quirk tests)

Date: 2026-10-08. Scope: CPM pins audit, dark-theme WCAG AA, quirk tests as code, absence-UI locations.
Builds/tests are run centrally by the parent; this worker used file tools only (no dotnet/git).

## 1. CPM pins set (`dotnet/Directory.Packages.props`)

Audit result: COMPLETE, no change required. All 8 distinct direct `PackageReference`s resolve
to central pins; no `Version=` attribute exists in any `.csproj`; no floating versions.

| Package | Pinned | Referenced by |
|---|---|---|
| Microsoft.Extensions.Hosting | 10.0.0 | Pencil2.App |
| Serilog.Extensions.Hosting | 10.0.0 | Pencil2.App |
| Serilog.Sinks.File | 7.0.0 | Pencil2.App |
| Serilog.Sinks.Debug | 3.0.0 | Pencil2.App |
| Serilog.Settings.Configuration | 10.0.1 | Pencil2.App |
| Microsoft.EntityFrameworkCore.Sqlite | 10.0.0 | Pencil2.Infrastructure |
| Microsoft.EntityFrameworkCore.Design | 10.0.0 | Pencil2.Infrastructure |
| SQLitePCLRaw.bundle_e_sqlcipher | 2.1.10 | Pencil2.Infrastructure |
| Konscious.Security.Cryptography.Argon2 | 1.3.1 | forward pin (auth-import-tools) |
| QuestPDF | 2025.7.0 | forward pin (reports) |
| ClosedXML | 0.105.0 | forward pin (import center) |
| SQLitePCLRaw.lib.e_sqlite3 | 2.1.13 | transitive CVE pin |
| System.Security.Cryptography.Xml | 10.0.12 | transitive CVE pin |
| Microsoft.NET.Test.Sdk / xunit / xunit.runner.visualstudio | 18.0.0 / 2.9.3 / 3.1.1 | all 4 test projects |

Notes: `CentralPackageTransitivePinningEnabled` is on; transitive CVE pins retained as-is
(Release binaries + green parity run prove restore/runtime binding works). No versions were
bumped blind: unverified bumps would risk the shared checkout's restore. Optional follow-up
for the data-security-core owner (not a pin): mark `Microsoft.EntityFrameworkCore.Design`
`PrivateAssets="all"` in `Pencil2.Infrastructure.csproj` to keep it out of deployment closure.

## 2. Dark-theme contrast to AA (`dotnet/src/Pencil2.App/Theming/ThemeManager.cs`)

Note: the task glob said `Themes/**`; the actual directory is `Theming/` (no `Themes/`
exists). The dark-override table in `Theming/ThemeManager.cs` is the only dark-theme
definition, so the fix went there. Light values in `Theming/Themes.xaml` are spec-ported
from `css/tailwind-input.css` and were left untouched (dark scope only).

Method: WCAG 2.x relative-luminance ratios computed for every foreground-capable token on
all three dark surfaces. Worst case is `Pencil.Surface` (#1E293B); table shows min ratios.

| Key | Before (min) | After (min) | Dark value now |
|---|---|---|---|
| Pencil.TextLight | 3.07 FAIL | 5.50 AA | #8FA0B8 (was #64748B) |
| Pencil.PrimaryDark | 4.48 FAIL | 5.09 AA | #8799BB (was #7C8FB3) |
| Pencil.Success | 3.90 FAIL | 6.50 AA | #5FBF8F override added (was light #3F936C) |
| Pencil.Danger | 3.49 FAIL | 5.31 AA | #DA857C override added (was light #C45C53) |
| Pencil.Info | 4.01 FAIL | 6.21 AA | #6FB3C4 override added (was light #4F8F9E) |
| Pencil.Neutral | 3.12 FAIL | 5.75 AA | #9AA3B2 override added (was light #6C757D) |
| Pencil.GradePoor | 3.97 FAIL | 4.90 AA | #E57373 override added (was light #F44336) |
| Pencil.Export | 2.51 FAIL | 6.02 AA | #55B981 override added (was light #217346) |
| Pencil.Secondary | n/a (near-white surface kept) | bg; texts 5.10+ AA | #232E45 override added (was light #FAF9F6) |
| Pencil.TextMain | 11.87 AA | unchanged | #E2E8F0 kept |
| Pencil.TextMuted | 5.71 AA | unchanged | #94A3B8 kept |
| Pencil.Primary / PrimaryLight | 6.25 / 8.72 AA | unchanged | kept |
| Pencil.Warning | 4.84 AA | unchanged | light #C18A33 kept (passes) |
| Pencil.GradeExcellent / Good / Average | 5.26+ AA | unchanged | light values kept (pass) |

Only `ShellWindow.xaml` consumes tokens today (Surface, Sidebar, TextMain, TextMuted,
Primary); the fix covers all tokens so future views inherit AA. The old comment claiming
"all pairs AA" was replaced with the verified ratio table. Out of scope (not changed):
several light-theme pairs (grades, TextLight) sit below 4.5 on light surfaces; same for
`Pencil.PrimaryMist` visibility in dark mode.

## 3. Quirk tests (`dotnet/tests/Pencil2.Application.Tests/Golden/QuirkVerificationTests.cs`)

New: 14 facts encoding the preserved quirks + absence-UI data contracts (file-scoped
namespace, explicit types, braces, PascalCase, no `Count()`-as-`Any`, synthetic fixtures).
Sources re-read in the read-only original: `js/pages/analytics.js:45` (ladder),
`js/pages/analytics.js:370` (label), `js/pages/absence-analytics.js:1075-1084` (bins),
`:487` (attendance guard), `:627-628` (zero-absence guard).

Quirk result encoded (implementation in `dotnet/src/Pencil2.Domain/Absences/AbsenceAnalytics.cs`
already matches; central run pending):

- Ladder maxes for rungs 16/14/12/10/0: 20, 15.99, 13.99, 11.99, 9.99.
- Display labels: top "20", else max-0.01 ("15.98", "9.98").
- Gap proof: 15.995 and 9.995 fall in NO band (4 of 6 values counted); 16.0/15.9/14.0/0.0 counted.
- Buckets half-open: 5.0 lands in 5-10%, 50.0/100.0/250.0 in 50%+ (Infinity cap); labels/bounds exact.
- Guards: attendance(5h, 0h expected) = 0, attendance(0, 40) = 100; zero-absence(100, 120) = 0.
- UI pipeline: service stats/summaries (fake repo) -> per-student shares -> buckets
  (60/30/10h of 100h -> 50%+/25-50%/10-15% x1 each); empty state -> six zero buckets;
  stats shape (TotalHours, BySection, ByMonth, TopAbsentees incl. StudentCode/FullName/
  Section/TotalHours) flows through to the bound grids.

## 4. Absence-UI location

- View: `dotnet/src/Pencil2.App/Absences/Views/AbsenceAnalyticsView.xaml` (ratio-bucket grid
  binds Label/Min/Max/Count/Ratio; top-absentee grid binds StudentCode/FullName/Section/TotalHours).
- ViewModel: `dotnet/src/Pencil2.App/Absences/AbsenceAnalyticsViewModel.cs` (`Refresh()`:
  `GetStats` + `GetSummaryByStudent` -> `BucketRatios` shares).
- Service/DTOs: `dotnet/src/Pencil2.Application/Absences/AbsenceService.cs`,
  `AbsenceDtos.cs`, `IAbsenceRepository.cs`.
- Engine: `dotnet/src/Pencil2.Domain/Absences/AbsenceAnalytics.cs`.
- Parity log: `dotnet/docs/dotnet-migration/parity/absences.md` (analytics-buckets section).
