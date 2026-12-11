# DB-04 postgresql ci

Status: ready-for-agent

Require synthetic PostgreSQL 19 CI verification and fail explicitly when the database is unavailable.

## Comments

The requested Cursor Muse Spark 1.3 worker could not start under the current weekly entitlement. Implementation and synthetic provider verification pending.

Reassigned the CI workflow and synthetic fixture checks to OpenCode Muse Ember 1.1 Free at maximum effort.

Implemented and reviewed. The workflow uses an Ubuntu service container. Required-mode validation and live PostgreSQL 19.0 checks passed locally (67 infrastructure and 4 server checks). Hosted execution and branch protection remain unverified.
