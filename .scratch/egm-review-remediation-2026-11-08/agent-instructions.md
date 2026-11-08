# Implementation instructions for the four delegates

Work in D:/Projects/dotnetschool. Read AGENTS.md, docs/agents/domain.md, GLOSSARY.md, relevant ADRs, this plan.md and your assigned issue before exploring. Local issue instructions were read by the parent; if fetching another issue/spec yourself, read docs/agents/issue-tracker.md first.

The user authorized this plan and four implementers, Gemini 3.8 Flash with high thinking, two each on antiedar5/chakaoumi. Do the assigned task yourself. Do not spawn or delegate. No questions about whether to proceed are needed.

All workers share a dirty working tree. Your changes must preserve existing user edits. Read each owned file and a neighbor before writing. Modify only the files/areas allocated in your ticket. If a necessary integration file is outside your ownership, report the exact required change for the parent; do not overwrite another worker's files. Do not revert unrelated changes or run formatting across the repo.

Do not build, restore, test, run the app, invoke generators, or start processes that compile while other workers share this tree. The parent owns compilation and test execution. You must still add the meaningful regression tests requested in your ticket, using existing fixtures/stack (C#, xUnit, .NET 10). Explain why each added scenario catches a distinct bug; use theories for simple variants. Test observable output/persisted state, not helper-call counts. Real temporary SQLCipher/SQLite fixtures are required when database behavior is under test. Never inspect or alter live user data.

Do not weaken tests, remove regression scenarios, add broad allowlists, regenerate golden outputs to force success, or install dependencies. C01 has a specific documented maintenance SQL allowance, not permission to disable general guards. Keep functions cohesive and preserve the project error/clock/transaction conventions.

No git add/commit/push/reset/clean, no checkout/worktree creation, no PR. Read-only git status/diff is allowed. Report changes, planned verification, and limitations in your final response. You may write a completion note only to your own implementation/<worker-id>.md if useful; the parent will maintain task statuses and the combined report.

This is implementation, not a Goldfish design review: no installed persona files are required. The authoritative inputs are the verified consolidated review and this concrete plan, not unverified raw reviewer reports.

