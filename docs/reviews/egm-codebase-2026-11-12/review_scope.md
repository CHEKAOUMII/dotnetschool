# EGM codebase review scope

Date: 2026-11-12.
Mode: interactive, selected by the owner.
Target: the current working tree at `D:\Projects\dotnetschool`.
Baseline commit: `04e52747c4abf74624650fcf258137bdd4b578c6`.

## Adaptation to the requested target

The owner requested a codebase review, rather than a design-document review, using a swarm of fresh-context reviewers through the Claude provider with model `gemini-3.8-flash-high`.

Apply the EGM review phases to the implemented system. Do not invent a feature specification or implementation plan and then review that invented document. For the document-only comprehension phase, assess the repository's existing architecture entry points separately from source inspection and label that limitation. A document semantic split does not apply: the codebase is the review target.

Stage 5 is an initial architecture review using the Skeptical Architect and Inventive Catalyst personas. Later stages require the owner's interactive checkpoint choice.

## Repository entry points

- [Root overview](../../../README.md)
- [Domain instructions](../../agents/domain.md)
- [Domain glossary](../../../GLOSSARY.md)
- [Import boundary decision](../../adr/0001-import-boundary-and-raw-row-provenance.md)
- [Import lifecycle proposal](../../adr/0002-import-attempt-lifecycle-and-raw-retention.md)
- [.NET solution overview](../../../dotnet/README.md)
- [Source architecture](../../../dotnet/src/README.md)
- [Domain layer](../../../dotnet/src/Pencil2.Domain/README.md)
- [Application layer](../../../dotnet/src/Pencil2.Application/README.md)
- [Infrastructure layer](../../../dotnet/src/Pencil2.Infrastructure/README.md)
- [Desktop application](../../../dotnet/src/Pencil2.App/README.md)
- [UI library](../../../dotnet/src/Pencil2.UI/README.md)

These are entry points, not evidence that the stated behavior is implemented. Inspect source and relevant tests to substantiate findings. Existing review reports are excluded from the initial reviewer reading list to avoid copying prior conclusions.

## Scope and working-tree state

The production target is `dotnet/src`, with relevant tests, project files, and configuration under `dotnet`. The `legacy` tree and migration documents may be consulted when necessary to understand a production dependency or compatibility boundary. Do not spend the review auditing bundled skills, archived artifacts, generated build files, third-party code, or old review reports.

At intake, the following tracked files had uncommitted changes:

- `dotnet/src/Pencil2.App/Dashboard/DashboardViewModel.cs`
- `dotnet/src/Pencil2.App/Dashboard/JourneyModels.cs`
- `dotnet/src/Pencil2.App/Dashboard/StudentDashboardQuery.cs`
- `dotnet/src/Pencil2.App/Dashboard/Views/DashboardView.xaml`
- `dotnet/src/Pencil2.UI/Themes/Tokens.xaml`
- `dotnet/tests/Pencil2.App.Tests/DashboardTests.cs`

An existing untracked report, `docs/reviews/code-review-2026-11-12.md`, belongs to other work. Preserve it. Review the current source, including the changes listed above; this review is not restricted to a diff.

## Review evidence and boundaries

Reviewers must read their supplied persona and standard, this scope, and every linked entry point above. They may search and read additional local source and relevant tests. Follow repository agent instructions. Read `docs/agents/issue-tracker.md` before accessing local issue/spec files. Do not create or triage issues.

Reviewers are strictly read-only: no edits, report writes, builds, tests, migrations, application launches, database access, external calls, or further delegation. Return complete findings to the parent; the parent writes artifacts.

Each finding must identify a concrete source location, trigger or affected workflow, consequence, evidence, and a bounded next action. Search for existing code before recommending a new abstraction. Distinguish confirmed defects from architectural advice and unverified hypotheses. Respect accepted ADRs, and distinguish proposed or in-progress decisions from current behavior. State what was read and what remains unexamined. Do not claim exhaustive coverage or a passing test run.

For Stage 5, focus on actual architectural risks and unnecessary complexity, rather than line-level style or speculative rewrites. Do not treat a layered monolith, offline operation, encryption, or audit requirements as inherently unnecessary. Proposed alternatives must explain their costs and the strongest reason to keep the current design.
