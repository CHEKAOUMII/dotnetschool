# Prepare the session destination before publishing it

Status: ready-for-agent

## Scope

Implement the linked section and run its focused suites. [Spec](../spec.md#1-prepare-the-session-destination-before-publishing-it)

## Acceptance

- Validate the requested pair and keep the unsaved-changes prompt ahead of the transition.
- Expire pending stages and block outgoing scoped work during preparation while observers still see the old pair.
- Publish the complete pair once, reconcile selectors and page activation, and keep file hand-offs scoped to the originating request and session.
- Cover cancellation on both sides of publication, rejected cycles, calendar failure, old writes, overlapping switches, and sign-out.

## Comments
