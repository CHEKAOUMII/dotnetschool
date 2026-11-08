# EGM codebase review brief

Date: 2026-11-08
Repository: D:/Projects/dotnetschool
Starting HEAD: 2b657fa6e3f010cf0944fec1f1bbf7d9e06a2863
Mode: consolidated, as selected by the user.

## Target and method

The user requested a codebase review with six Gemini Flash reviewers at high thinking, using antipadar35 and chakaoumi. Three reviewers use each provider. Review the current working tree, including tracked changes and untracked source files; do not treat deleted files as still present. This is not a review restricted to a commit diff.

This adapts EGM's document review to implemented source. No design document or implementation-plan line split was supplied or required by the user's codebase request. Apply the skeptical, fresh-context, evidence-based review method to code. Do not claim that a formal document comprehension or implementation-plan audit was performed. Document-only rules about headings, feature ranges, and avoiding code-level detail do not apply to the source review. The parent will save individual reviewer results, five adapted stage reports, a traceability matrix, and a consolidated report.

Each child receives only its task and this explicit reading list, without parent conversation history. The filesystem and project instructions are shared. Do not retrieve prior conversations, agent memories, previous review reports, or other reviewers' results. Do not spawn agents. No web research is needed.

## Required baseline reads, in order

1. D:/Projects/dotnetschool/AGENTS.md
2. D:/Projects/dotnetschool/docs/agents/domain.md
3. D:/Projects/dotnetschool/GLOSSARY.md
4. D:/Projects/dotnetschool/docs/adr/0001-import-boundary-and-raw-row-provenance.md
5. D:/Projects/dotnetschool/docs/adr/0002-import-attempt-lifecycle-and-raw-retention.md
6. D:/Projects/dotnetschool/README.md
7. D:/Projects/dotnetschool/dotnet/src/README.md
8. Relevant module README files and source code in the assigned scope.

Also read the absolute persona and standard paths supplied in the task. Report any inaccessible required file as incomplete coverage. Follow only existing local links needed to understand the assigned source. Do not fetch external URLs. Do not read or modify local issues/specifications unless needed; if needed, read docs/agents/issue-tracker.md first. No issue triage or issue creation is requested.

## Read-only constraints

Read source, tests, installed configuration, and git diffs. Do not edit any file, write a report, compile, restore packages, run tests, launch the app, inspect live user databases, alter Git state, commit, push, or create a PR. Return the entire report as your final response; the parent writes artifacts and owns any verification. Use bounded searches rather than dumping generated directories. Exclude bin, obj, node_modules, generated reports, and unrelated scratch output.

## Six scopes

| ID | Provider | Primary scope | Persona |
| --- | --- | --- | --- |
| R1 | antipadar35 | Application composition, startup/shutdown, database lifecycle, cross-layer boundaries and legacy integration points | zoom_out.md |
| R2 | antipadar35 | Authorization, academic write guard, confirmed corrections, identity, key handling, and capability enforcement | codebase_details.md |
| R3 | antipadar35 | Import pipeline, preview tokens, parsing, mappings, commits, ledger recovery, legacy import compatibility | design_critic.md |
| R4 | chakaoumi | EF persistence, transactions, migrations, soft deletion, audit, backup/restore, and data consistency | implementation_readiness.md |
| R5 | chakaoumi | Academic domain behavior: grades, absences, students, teachers, staff, exams, stage rules, issuance | codebase_details.md |
| R6 | chakaoumi | Timetable and WPF behavior: session switching, navigation, async races, bindings, print/export correctness, UI controls | design_critic.md |

Cross a scope boundary only to verify a suspected issue's callers, contracts, or downstream effects. Prioritize concrete correctness, authorization, data loss, and reachable lifecycle bugs. Do not flag interface counts, class length, speculative concurrency, or naming by themselves. Respect ADR status: proposed requirements are not implemented guarantees.

## Required result

Use these sections in your final response:

1. Read evidence: required files actually read; important source and test paths inspected; commands used; unavailable reads.
2. Initial zoom out: subsystem purpose, major boundaries, and risks to investigate, without asserting unverified findings.
3. Comprehension: a short source-backed paraphrase of the main execution path and invariants. This is a code comprehension adaptation, not a document-only self-containment test.
4. Critic findings: at most five highest-value findings, each with a stable ID (R1-F1 etc.), severity (Blocker/Major/Nit), exact current file path and line range, short quoted evidence, reachable trigger and impact, call-chain reasoning, concrete fix direction, and an existing or proposed focused verification. State confidence. Explicitly examine the strongest counterargument and existing guards/tests before retaining a finding. Prefer no finding to a speculative one.
5. Intermediate zoom out: reconsider the initial model against the detailed evidence; identify duplicates within your report and rejected suspicions.
6. Release readiness: what the evidence supports, what remains untested, and specific verification gaps. Do not claim a build or test passed.

Keep the final report concise enough to transfer (aim for 8,000-14,000 characters). Distinguish verified source facts, hypotheses, and coverage limits. Do not fix anything. Do not ask for mode, a target document, or further review authorization; the user has selected a consolidated codebase review.
