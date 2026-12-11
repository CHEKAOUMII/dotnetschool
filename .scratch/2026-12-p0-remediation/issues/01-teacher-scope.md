# NEON-01 teacher scope

Status: ready-for-agent

Scope teacher and teaching assignment operations to the authorized education cycle and data school year. Verify decision attribution with the authenticated actor.

## Comments

Assigned to the requested MAI Code 2 worker. Implementation and verification evidence pending.

The shared tree now scopes teacher and assignment reads and writes to the authorized cycle and year, and stores the signed-in actor on assignment decisions. A manual affiliation change records one audit; the legacy second audit call does not add another, and a closed year or an arbitrary audit kind is rejected. Server tests `TeacherAssignmentScopeAuthorizationTests` passed with the rest of the server project (86 passed, 4 PostgreSQL acceptance tests skipped without a connection).
