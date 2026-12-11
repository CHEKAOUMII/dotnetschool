# BE-01 Durable replay for notes imports and council changes

Status: ready-for-agent

Persist the mutation and successful replay outcome together for Massar notes and class council changes. Synthetic contract tests must show that an interrupted response or a failed outcome write can be retried without repeating a committed mutation.

## Comments

Implemented and verified through controlled outcome-write failures and retries in synthetic HTTP tests. Both regression tests passed in the coordinator's combined server run. Ambiguous PostgreSQL commit and correction nonce restoration remain unverified.
