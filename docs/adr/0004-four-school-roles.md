# Four school roles and Directeur-only account management

Status: accepted. Date: 2026-12-12. Implemented for 0.2.0. Deployment pending.

## Decision

Each account has one of four fixed roles. The Directeur chooses a role when creating or reactivating an account. The server enforces the shared permission matrix on every request. The desktop uses the same rules for navigation and actions.

| Stored role | Arabic label | French name | Access |
|---|---|---|---|
| `directeur` | مدير المؤسسة | Directeur | All pages and capabilities, including exclusive authority over user accounts, licences, logs, application administration and exam setup |
| `censeur` | الناظر | Censeur | Existing `supervisor` permissions |
| `surveillant` | الحارس العام | Surveillant | Existing `external-guardian` permissions (الحارس العام للخارجية) |
| `specialiste` | المختص | Spécialiste | Home and full editing in **تدبير التلاميذ** and **تدبير الغياب**, including student access codes and absence letters to parents. School-file correspondence stays outside this role. |

All four roles can select every supported education cycle. Academic requests still carry one active education cycle and session school year under [ADR 0003](0003-postgresql-and-central-server.md). Existing school-year state and confirmed correction rules remain in force.

## Why fixed roles

A single permission matrix makes the effect of choosing a role predictable. Per-user permission editors and legacy page overrides would make two accounts with the same role behave differently across versions. Retire override evaluation in the server and desktop. Review changes to effective access before rollout.

Only a signed-in Directeur can administer users. Internal development identities cannot sign in as staff or administer accounts. The server protects the last active Directeur across concurrent requests, requires a password change after creation or reset, and records account changes. Disabling an account preserves its history.

## Consequences

- This supersedes the role and cycle recommendations in the [original design review](../reviews/user-management-system-design-2026-12-12.md).
- Both former guardian roles become Surveillant. Former internal guardians gain rights including student registration, grade editing and imports. Former principals gain user administration. The rollout must account for these changes and for previously restricted cycles.
- Accounts in retired teaching, assistant and viewing roles remain disabled until a Directeur explicitly chooses a role and reactivates them. Preserve existing disabled states for all other accounts.
- Old role names are migration inputs and historical evidence only. Runtime authorization accepts only the four stored roles.
- The merge loses the original role distinctions. Verify an encrypted PostgreSQL backup and rehearse recovery before rollout. Release matching server and desktop versions together, reject older clients and invalidate existing sessions.

See the [specification and implementation tickets](../../.scratch/four-school-roles/spec.md) for the mapping, permissions and release checks.
