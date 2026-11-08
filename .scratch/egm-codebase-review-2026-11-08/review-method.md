# Review method and coverage

This is a consolidated review of the current working tree at D:/Projects/dotnetschool, starting HEAD 2b657fa6e3f010cf0944fec1f1bbf7d9e06a2863. It includes uncommitted and untracked source. It is not limited to changes since that commit and is not an exhaustive audit of every path.

The user explicitly selected six Gemini Flash reviewers at high thinking, split across antipadar35 and chakaoumi, and chose consolidated mode. The delegated task results record model gemini-3.8-flash and thinking_level=high. All six tasks reached completed status. Their prompts included only a task, an explicit reading list, and the shared brief; parent conversation history was not passed. Filesystem/project instruction isolation was not asserted.

| ID | Provider | Scope | Raw result | Persona/standard status |
| --- | --- | --- | --- | --- |
| R1 | antipadar35 | Architecture, composition, startup/shutdown, lifecycle | [raw](R1-architecture-raw.md) | Reported denied reads; incomplete EGM rubric coverage |
| R2 | antipadar35 | Authorization, corrections, identity/key boundaries | [raw](R2-authorization-raw.md) | Reported successful shell reads |
| R3 | antipadar35 | Imports, mapping, attempt lifecycle | [raw](R3-imports-raw.md) | Reported reads; initial activity confirms read attempts and persona shell output |
| R4 | chakaoumi | Persistence, transactions, migrations, audit/recovery | [raw](R4-persistence-raw.md) | Reported denied reads; incomplete EGM rubric coverage |
| R5 | chakaoumi | Academic and staff behavior | [raw](R5-academic-raw.md) | Reported successful reads |
| R6 | chakaoumi | Timetable, WPF behavior, printing | [raw](R6-timetable-raw.md) | Reported successful shell reads |

## EGM adaptation and limits

The requested target was implemented code, not a design document. Each reviewer used the five EGM concerns within its own source review; the parent synthesized the five adapted stage artifacts after results arrived. These are not claims of separate sequential fresh reviewers at each original document stage, a document-only self-containment test, or a formal implementation-plan audit.

R1 and R4 could not read their installed persona and standard outside the workspace. Their code reports were still returned and their claims checked, but those EGM rubric checks remain incomplete. No replacement or additional delegate was started.

The [EGM review skill](C:/Users/cheka/.codex/plugins/cache/egm/egm/0.1.1/skills/egm-review/SKILL.md) requires reading its [Codex integration](C:/Users/cheka/.codex/plugins/cache/egm/egm/0.1.1/docs/codex.md), which states: "A missing read or inaccessible file is an incomplete review, not a clean result." That is why the two denied rubric reads are disclosed rather than counted as full EGM compliance.

Raw results include inaccurate file descriptions, paths, signatures, certainty claims, and proposed unsafe remedies. They are retained for traceability and must not be used as an implementation queue without the parent's dispositions. Two reviewers reporting the same claim is not independent proof of its behavior.

The baseline reading list was AGENTS.md, domain guidance, GLOSSARY.md, the two import ADRs, root/source READMEs, and scoped module sources/tests. The parent also read local import delivery status and relevant migration decisions to check whether supposed omissions were explicit design choices. ADR-0002 remains proposed; raw evidence retention is not authorized by that ADR.

No source implementation was changed by this review. Delegates were instructed not to write, build, run tests, inspect live databases, or delegate further. The parent wrote these artifacts, ran the solution tests, and used offscreen framework/application probes. This is not an end-to-end GUI, installed-package, privacy-policy, performance, or penetration audit. Tests were run against local test fixtures, not user school data.

See dispatch.json for task identifiers, settings and returned links; review_brief.md for the exact review boundaries.

