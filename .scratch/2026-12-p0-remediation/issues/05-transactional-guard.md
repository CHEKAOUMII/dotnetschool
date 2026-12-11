# DB-01 transactional guard

Status: ready-for-agent

Serialize teacher writes and school-year closure in the database transaction. Verify independent writer and closer sessions with synthetic records.

## Comments

The requested Cursor Muse Spark 1.3 worker could not start under the current weekly entitlement. Implementation and synthetic provider verification pending.

Reassigned the transactional guard and the two-session regression test to two separate OpenCode Muse Ember 1.1 Free workers at maximum effort.

Teacher saves go through the async year-lock path. On PostgreSQL 19 the two-session close/write test left zero late writes, both on a disposable Windows cluster and on `postgres:19.0-alpine`.
