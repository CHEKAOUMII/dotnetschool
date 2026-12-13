# Data migration

Status: ready-for-agent
Blocked by: 01

Projects: `Pencil2.Domain`, `Pencil2.Infrastructure`, `Pencil2.Infrastructure.PostgreSql` and `Pencil2.Migrator`. PostgreSQL 19 is the production target. SQLite migrations are for automated tests only.

## Work

- Add `0007_FourSchoolRoles` after the operational schema migration, plus the matching test migration. Update EF mappings and model snapshots. Register the specific migration's SQL operations and schema objects in the migrator catalog. Keep rejection of unsupported operations for other migrations.
- Preflight the [mapping](../spec.md#data-migration), unknown roles, identifier collisions, resulting active Directeurs and access changes. Report aggregate counts, including legacy `staff`, former internal guardians, retired roles, page overrides and cycle restrictions.
- Keep `users.name` as username. Add a full-name field initialized from the username for existing rows, support null email and add an account revision for stale-edit detection. Keep IDs, password hashes, password-change flags and audit history. Require an explicit valid role on new writes. Constrain stored roles to the four slugs.
- Apply mapping and disabled states atomically. Stop populated upgrades with no active Directeur. Permit empty schema creation before trusted provisioning. Force retired accounts disabled even if previously active. Preserve all other disabled states.
- Keep `page_role_access` and `user_cycle_access` as inactive history. Do not translate old grants or rewrite published rule packages. Invalidate all PostgreSQL server sessions as part of the upgrade. Leave SQLite tests independent of PostgreSQL operational tables.
- Document backup-based recovery. A reverse role mapping cannot reconstruct merged accounts.

## Acceptance

- Test fresh provisioning and seeded upgrades from 0006 using PostgreSQL 19. Exercise both EF migrations and `Pencil2.Migrator apply-schema`, including dry run and repeat invocation.
- Verify every legacy mapping, including aliases, preserved fields, disabled flags, null emails, role constraints, unchanged history and invalidated sessions.
- A failed preflight or failed upgrade leaves existing users and migration history unchanged. An empty database can migrate before seeding its first Directeur.
