# DB-03 Grade record revision

Status: ready-for-agent

Carry the grade record revision from the opened sheet through the write transaction. A concurrent write using a stale revision must receive a recoverable conflict. Verify that the first committed value remains in a two-session synthetic PostgreSQL run.

## Comments

Implemented. The coordinator verified both synthetic PostgreSQL 19 tests, including the fixed-clock revision case, and all 13 SQLite grade store tests after the integration follow-up.
