# Use one exit backup attempt and deadline

Status: ready-for-agent

## Scope

Implement the linked section and run its focused suites. [Spec](../spec.md#4-use-one-exit-backup-attempt-and-deadline)

## Acceptance

- Reproduce a second wait allowance across close and final exit with the fake clock.
- Have shell close, Windows session end, and final exit share the same backup attempt and 30-second deadline.
- Test early-exit eligibility, failure and notification behavior, and restore relaunch after resource release.

## Comments
