# Director personal licence, platform owner and last-Directeur vacancy

Status: accepted. Date: 2026-12-15. Implementation pending (units 02–18
of the director personal licence plan; unit 01 baseline recorded below).

## Context

[ADR 0004](0004-four-school-roles.md) fixed four school roles and made the
school Directeur the only administrator of local user accounts; the server
protects the last active Directeur there. The personal licence work adds a
layer above the school: a director personal account that outlives any one
school assignment, a personal entitlement that follows the person, and a
single platform owner who decides subscription and assignment requests.
Baseline for this record is commit `551c34ae` on
`feature/multi-school-waves-1-11`; the planning documents are
[`spec.md`](../../.scratch/director-personal-license/spec.md),
[`contracts.md`](../../.scratch/director-personal-license/contracts.md) and
[`verification.md`](../../.scratch/director-personal-license/verification.md).

The current code already contains the fences this decision must not weaken:
the production multi-school composition is disabled by default, refuses the
Testing environment, rejects fallback school selection and inline secrets,
and never falls back to a default school; the platform panel maps nothing
while its key is off; the subscription write gate queries nothing while its
key is off; and legacy operator mutations still require dual control.

## Decision

### 1. One platform owner, decided by trusted identity — never by a school role

- There is exactly one platform owner. The role is assigned at provisioning
  from trusted configuration and is independent of the four ADR 0004 school
  roles and of the monitoring account. It is never granted to the first
  registrant, never taken from a client-supplied field, and never promoted
  automatically from support or monitoring identities.
- The owner alone decides: school requests, director assignments and
  transfers (including the confirmed cutoff instant), personal subscription
  requests, trial review, manual recovery, and archive hold/release. The
  owner needs no second operator for personal subscription decisions; the
  owner confirms the decision personally with a fresh additional factor.
- A delegated read-only operator sees aggregate beneficiary statistics only:
  no subscription decisions, no decision challenges on the owner's behalf,
  no owner notes. Support and monitoring identities hold no decision
  authority and cannot open school data in this capacity.
- Every state-changing human decision requires a short-lived, single-use
  decision challenge bound to the owner identity, session, factor version,
  resource type and id, resource revision, action and input fingerprint
  (including cutoff instant, source/destination and stated reason where
  applicable). Editing the decision after verification invalidates the proof;
  replay, expiry, restart and factor revocation all fail closed.
- Owner recovery is a separate, pre-provisioned path (backup factor or
  single-use recovery codes kept outside the platform). Successful recovery
  binds a new factor, revokes old sessions, challenges and codes, and alerts
  the owner. Losing every factor stops decisions until a documented
  out-of-band recovery; no test factor is ever accepted in production.
- When no owner identity or no additional-factor provider is composed,
  decisions stay closed. The owner identity never opens a school database,
  and personal-account login/recovery never opens one either.

### 2. The owner path is separate from the existing operator dual-control path

- The existing operator path (per-operator MFA sessions,
  `PlatformDualControlService`, separation of duties) is unchanged in
  authority: it still governs the legacy operator operations it covers
  today, such as exceptional extension and suspension on the legacy
  subscription source. This decision does not disable dual control and does
  not re-route owner decisions through it.
- Personal subscription decisions do not pass the owner identity twice into
  the operator service and do not wait for a second operator. The two paths
  have different actors, different proofs and different audit subjects;
  mixing them would either invent a second approver the product decided
  against, or let operator approval impersonate an owner decision.
- After a school's balance source is cut over (Decision 3), the legacy
  operator path can no longer modify that school's commercial balance.
  One school, one writable balance source, at all times.

### 3. Cutover of the balance source: Legacy → Shadow → Personal, or Frozen

- Each school carries one entitlement-source mode. In **Legacy** the current
  institution subscription decides. In **Shadow** the personal entitlement is
  computed and compared but grants nothing; differences are recorded, never
  treated as a licence, and never create balance. In **Personal** only the
  director personal licence decides. **Frozen** stops access until the
  difference is settled.
- Cutover to Personal locks the legacy source in the same registry
  transaction that records the cutover operation reference: no legacy
  renewal, extension or pending settlement may apply afterwards. This does
  not clear an operational suspension; those are independent states.
- Rollback to Legacy is possible only before the final cutover. Afterwards
  the remedy is per-school freeze and documented settlement — never
  resurrecting the old balance, old sessions or a pending legacy operation.
- Linking a local Directeur account to a personal account preserves the
  paid end date and source reference and creates no trial and no second
  balance. Ambiguous appendix-11 states are frozen for owner review, never
  guessed: an institution-only balance stays transitional until ownership is
  settled (then the remaining period is recorded once and the old source is
  locked); several Directeur accounts or several schools per person are
  reviewed assignment by assignment with no automatic demotion; a disabled
  account or suspended school keeps its state through linking; missing or
  conflicting dates stop that school's migration and go to the owner with
  the reason — no assumed duration, no freshly granted balance.

### 4. Last-Directeur vacancy exists only inside the platform transfer procedure

- The ADR 0004 guard in ordinary user administration is **not** loosened:
  demoting or disabling the last active Directeur through the user screen
  stays rejected, identifiers of disabled accounts stay reserved, and only
  an active Directeur recorded in the school database may administer
  accounts. Unit 01 pins this as baseline behaviour
  (`DirectorLicenseBaselineV24Tests`).
- A school may nevertheless reach zero active Directeurs, but only through
  the platform transfer procedure: the owner confirms a cutoff instant; at
  that instant — even if the successor is not ready, the destination failed,
  or the scheduler is down — the outgoing assignment ends, the access
  generation rises, office accounts bound to the assignment are suspended,
  sessions/streams/invitations are revoked, and the school is archived.
  This deliberately differs from the isolated handover logic, which proves
  the successor inside the school before withdrawing the predecessor; that
  ordering is not reused for vacancy, because the predecessor's access must
  never depend on the successor's readiness.
- Knowing the successor's personal account in advance does not open the
  school. Reopening requires the verified assignment **and** a currently
  valid paid personal entitlement, proven before the archive deadline;
  a trial, a grant or a renewed predecessor entitlement never reopens the
  archive. Office accounts stay suspended after reopening until the new
  Directeur re-approves each one individually with fresh credentials and
  bindings; previously disabled office accounts are not reactivated by
  implication, and revoked sessions or device bindings never revive.
- The vacancy must not be fillable from inside the school: creating or
  promoting a local Directeur, or resetting the outgoing local Directeur's
  password, is not an alternative path around assignment or entitlement
  checks in personal mode, and the ordinary user screen stays exactly as
  ADR 0004 defines it.

### 5. Restore constraints: a restored registry never restores access by itself

- Cutoff, takeover and purge decisions are also recorded in an independent
  append-only checkpoint outside the fate of the registry database
  (event id, generation, sequence, integrity fingerprint; no school
  content). The checkpoint outlives the oldest restorable backup.
- Restore starts isolated: apply every checkpoint revocation/purge newer
  than the backup to the restored generations, reject sessions, invitations
  and bindings issued before it, and verify counts of schools, balances and
  files against the pre-restore inventory. If the checkpoint is missing or
  has a gap, user paths stay closed and the case goes to owner review.
- `access_generation` and `revision` never decrease, including across a
  restore; the external checkpoint, not the restored database, is the
  authority for whether a generation may open again.
- Restore never re-grants a consumed trial, resurrects a deleted archive,
  reactivates a purged account, or revives a ended assignment. The 90-day
  archive deadline is computed from the proven cutoff instant and is not
  extended by trial use, delayed workers or a restore; backup expiry is a
  separate, independently verified state, and actual deletion stays disabled
  until its policy and restore rehearsal are approved.
- The production posture is recorded honestly: until an authorised
  administrator supplies the isolated production restore/inventory report,
  production is **unverified** for cutover and purge. Synthetic evidence
  (unit 01 and later units) never substitutes for that report.

### 6. Configuration baseline: new keys fail closed and contradictory settings are rejected

- `MultiSchool:Enabled` (existing) and, when their units land, the proposed
  owner/panel/licence keys are all default-closed. Absent or false keeps
  today's paths: no new routes, no registry queries from the gate, no panel
  surface, no fallback school.
- Enabling a composition without a valid registry, credential references,
  storage root, minimum client version at or above the floor, or composed
  owner/factor providers fails boot with stable, secret-free issue codes.
  Contradictory settings (for example conflicting office-binding keys, or
  candidate and production compositions both enabled) are rejected;
  rejecting a contradictory configuration is preferred over silently
  choosing a default school.
- Existing disabled-by-default production behaviour is regression-pinned in
  `DirectorLicenseBaselineV01Tests` (validator matrix, host build returning
  nothing while disabled, gate inert while disabled, panel routes absent
  until explicitly enabled).

## Consequences

- ADR 0004 remains in force for in-school roles and user administration;
  this ADR complements it and governs only the platform layer above it.
  If a future proposal contradicts either record, the contradiction must be
  resolved explicitly rather than silently overriding it.
- The owner is a single point of decision by design; the recovery procedure
  and its audit trail are therefore part of the security posture, not an
  operational afterthought.
- Cutover and restore are per-school and evidence-gated: a school can be
  Personal while its neighbour stays Legacy, and a restored school stays
  frozen until its checkpoint is reconciled.
- Unit 01 evidence: baseline tests `DirectorLicenseBaselineV01Tests` (V01)
  and `DirectorLicenseBaselineV24Tests` (V24) on commit `551c34ae`, using
  synthetic local data only; the PostgreSQL 19 case is gated on the
  disposable loopback fixture and skips when it is not configured.
  Production verification remains pending the authorised administrator
  report described in Decision 5.

## Alternatives considered

- Removing the last-Directeur guard from the user screen so a vacancy can be
  created locally — rejected: it would make the guard disappear for every
  ordinary misuse it currently prevents, and it conflates a platform
  lifecycle event with an in-school edit.
- Successor-first handover for departures — rejected for vacancy: the
  predecessor's access would depend on the successor's readiness, and a
  failed destination would keep the old assignment alive.
- Requiring dual control (two operators) for personal subscriptions —
  rejected: the product decision is that the owner alone confirms, with a
  fresh personal factor; dual control remains for the legacy operator path.
- Treating a registry restore as a full access restore — rejected: restored
  rows can predate cutoffs and purges; only reconciliation against the
  independent checkpoint may reopen a school.
- Auto-assigning an institution balance to the first linked director —
  rejected: ownership ambiguity is frozen for owner review instead of being
  settled by linking order.
