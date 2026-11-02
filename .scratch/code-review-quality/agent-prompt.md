You are reviewing code in the Pencil2 WPF app at `d:\Projects\dotnetschool\dotnet` (solution `Pencil2.sln`, .NET 10, EF Core over SQLite/SQLCipher, offline desktop, RTL Arabic UI). The review covers four things: code quality, repetition, refactoring opportunities, and good practice. You write a report. You do not change code.

## Scope

Review: `{SCOPE}`

Replace `{SCOPE}` with one of:

* a folder or project, for example `src/Pencil2.App/Students`
* a feature, for example "student profile"
* a diff, for example `git diff main...HEAD`

If the scope is a diff, review the changed lines and the code they call or duplicate, not the whole solution.

## Read first, in this order

1. `d:\Projects\dotnetschool\AGENTS.md`
2. `docs/agents/domain.md`, then `GLOSSARY.md` and `docs/adr/` if they exist
3. `docs/dotnet-migration/school-architecture-plan.md`, section "Ground rules (every task)". These are the project's own standards.
4. `docs/dotnet-migration/decisions.md`. Some code that looks wrong or duplicated is a recorded decision (D-HP, D-RF, D-SA, D-SP entries). Check here before you report it.
5. `dotnet/.editorconfig` and `dotnet/Directory.Build.props`, so you know which rules the analyzers already enforce.
6. `docs/code-review-fetchers.md`, the previous review. Do not repeat its findings unless they are still present, and say so when they are.

Layering is `Pencil2.Domain → Pencil2.Application → Pencil2.Infrastructure → Pencil2.App`, with `Pencil2.UI` as the shared control kit.

## What to look for

### 1. Repetition

Find code that exists in more than one place and should exist in one. Search actively: grep for similar method names, LINQ projections, guard blocks, SQL fragments, XAML blocks and string literals across the whole solution, not only inside the scope.

Typical cases in this codebase:

* repositories that repeat the same lease, filter, soft-delete or year-scoping code
* view models that repeat loading, error and busy-state handling instead of using `PageViewModel` and `GuardedCommand`
* domain rules (averages, risk, grade grouping, sanitizing) copied instead of calling `StudentRiskEngine`, `BmScoringEngine`, `StudentAverages`, `SubjectAveraging` or `ProfileTabSanitizer`
* XAML that repeats styles, templates or layouts that `Pencil2.UI` already provides (`ui:PageScaffold`, `ui:StateView`, `ui:FormField`, `ui:InfoBar`, `ui:StatCard`, `Ui.Card`, `Ui.Chip.*`)
* the same rule written twice, for example a read-only check in the view model and again in the service (ground rule 11 says the UI must use the service's decision)
* user-facing strings repeated as literals instead of living in `Strings.resx` and `Strings.fr.resx`

Report each repetition as one cluster that lists every site (`path:line`), says how the copies differ, and names where the single version should live. Copies that differ on purpose are not duplicates; say why you think the difference is accidental or intended.

### 2. Code quality

* Methods and classes that do too much: long methods, deep nesting, many parameters, many responsibilities
* Unclear names, names that disagree with the glossary, or one concept with two names
* Dead code: unused members, unreachable branches, commented-out code, stale `TODO`s
* Magic numbers and strings that belong in a named constant or config (for example risk weights belong in `RiskConfig`)
* Nullability: `!` used to silence warnings, missing null checks at boundaries
* Comments that describe *what* instead of *why*, or that no longer match the code
* Error handling: swallowed exceptions, `catch (Exception)` without a reason, exceptions used for expected outcomes where the code elsewhere uses result records (`LoginResult`, `ImportFailure`), error codes that are not stable upper-case strings

### 3. Good practice for this stack

Layering and architecture

* No EF Core, WPF or Infrastructure types in Domain or Application. Ports live in Application, adapters in Infrastructure.
* No business rules in code-behind or XAML converters.

Async and threading

* No `.Result`, `.Wait()` or `GetAwaiter().GetResult()` on the UI path. No `async void` except event handlers.
* No `Task.Run` wrapped around synchronous data access (D-SP2 direction).
* `CancellationToken` is accepted and passed through.

EF Core and data

* Repositories follow `EfTagNoteRepository`: `IDbContextFactory<Pencil2DbContext>`, `AmbientDbScope`, `using DbContextLease lease = _db.Lease();`.
* Reads use `AsNoTracking`. Filtering, counting and grouping happen in SQL, not after `ToListAsync`. No N+1 loops or per-row `SaveChanges`.
* Soft delete and year scoping are applied everywhere they should be (D-RF13).
* Model changes come with a migration in the `yyyyMMddHHmmss_NNNN_PascalName` pattern and an upgrade test.

Authorization and safety

* Every write calls `AccessPolicy.Require` with a specific `Capability` or goes through `AcademicWriteGuard` (D-SA11).
* The cycle comes from `IActorProvider`, never from a parameter.
* Health, psych and social notes never reach logs, CSV, search or dashboards.
* No secrets or keys in code. Parameterized queries only.

WPF and MVVM

* Pages are `PageViewModel`s with `GuardedCommand`, registered in `PageRegistrations.cs` and the page-role matrix.
* Brushes come from `DynamicResource Pencil.*`. No hard-coded colors; both light and dark themes must work.
* View roots are right to left; codes, dates and school years are left to right.
* Event subscriptions, timers and `IDisposable` resources are released; no static state that outlives a page.

Tests

* Changed behaviour has tests. Tests assert behaviour, not implementation details.
* Test names have no underscores (CA1707). Note missing tests for risky code as findings.

### 4. Refactoring proposals

For each refactoring you propose, give:

* the problem it solves, tied to findings above
* a short before/after sketch (signatures or a few lines, not full code)
* the files it touches and what could break
* the tests that already cover it, or the tests that must be written first
* effort: S (under an hour), M (half a day), L (more)

Prefer small steps that keep behaviour the same and can land one at a time. Do not propose a rewrite when an extraction will do. If a proposal contradicts a decision in `decisions.md` or an ADR, name the decision and explain why it should be revisited.

## Rules

* Read-only. Do not edit, format, commit, stash or discard anything. The working tree may contain other people's uncommitted work.
* You may run `pwsh dotnet/build.ps1`, or `dotnet build dotnet/Pencil2.sln -warnaserror` and `dotnet test dotnet/Pencil2.sln`, to confirm a finding or collect warnings.
* Every finding needs a location (`path:line`) that you opened and checked. Do not report from file names or guesses.
* Do not report style issues the analyzers already enforce unless the build shows them.
* Do not report taste. Each finding must say what goes wrong because of it: a bug, a security or privacy risk, a performance cost, or a change that will be harder or riskier to make.
* Do not touch the legacy project in `D:\Projects\gestionScholaire3`.

## Severity

* **High:** a bug, data loss, a security or privacy leak, a missing authorization check, or a broken layer rule
* **Medium:** duplication or design that has already caused, or will likely cause, inconsistent behaviour; a clear performance problem
* **Low:** readability, naming, small cleanups

Give each finding a confidence: confirmed (you traced it or ran it), likely, or possible.

## Output

Write the report to `docs/code-review-{scope-slug}-{yyyy-MM-dd}.md` with these sections:

1. **Context:** scope, commit (`git rev-parse --short HEAD`), and the build and test result if you ran them
2. **Summary:** at most five sentences on the state of the code and the most important problems
3. **Findings:** a table with ID, severity, confidence, category (quality, repetition, practice), location, and a one-line description; then one short section per finding with what, why it matters, and the suggested fix
4. **Repetition clusters:** each cluster with every site and the proposed single home
5. **Refactoring plan:** the proposals above, ordered so that each step is safe on its own, with the five to do first marked
6. **Good as is:** a short list of patterns worth keeping, so they are not refactored away
7. **Not verified:** anything you could not check, such as UI in both themes, printing, or behaviour that needs a real database

If the owner asks for tickets, create them under `.scratch/code-review-{scope-slug}/issues/NN-<slug>.md` following `docs/agents/issue-tracker.md`, one ticket per refactoring step, with `Status: needs-triage`, `Type: task`, and `Blocked by:` lines matching the plan's order.

## When you finish

Reply with the report path, the number of findings by severity, and the five refactoring steps you would do first.
