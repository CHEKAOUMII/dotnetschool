# Role catalog and permission matrix

Status: ready-for-agent

Projects: `Pencil2.Application` and affected shared authorization code. See the [permission matrix](../spec.md#permission-matrix).

## Work

- Capture the current `supervisor` and `external-guardian` page and capability sets in independent test fixtures before changing them. Map these to Censeur and Surveillant respectively.
- Define `Directeur`, `Censeur`, `Surveillant` and `Specialiste` in `Roles` with the approved slugs and Arabic labels. Update `WellKnownRoles` and the glossary. Remove runtime aliases and old role constants. Distinguish role slugs from usernames, URL segments and teaching records.
- Centralize authorization in `RoleCapabilities`. Align or retire duplicate defaults in `PageAccess`. Grant `UserAdmin` exclusively to Directeur. Reject internal and unknown identities for account management.
- Grant Spécialiste exactly the listed student and absence operations. Introduce `AbsenceLettersWrite` for all parent-letter writes, including batch and print status. Update correspondence service guards for all roles retaining this feature. Keep school-file operations on `CorrespondenceWrite`.
- Remove user-specific education-cycle requirements from `CycleAccess` and `UserAdmin`. Preserve active-cycle, session school year and historical-write checks.
- Define account rules for explicit role selection, reactivation, self-disablement and the last active Directeur. Coordinate persistence with [02](02-data-migration.md) and server enforcement with [03](03-server-and-contracts.md).

## Acceptance

- Exact page and operation sets match the spec for each role. Baseline tests account for the new parent-letter permission without changing existing access to those operations.
- Missing, retired or internal roles cannot administer accounts. No old role aliases remain in the shared runtime.
- All four roles can work in each supported education cycle with zero assignment rows. Invalid academic contexts fail.
