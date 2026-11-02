# 10 Per-category tab access (D-SA7, Task 16)

Status: ready-for-agent
Blocked by: 07
Spec: ../spec.md §4 (Q6)

## What

Apply `school-architecture-plan.md` D-SA7 and Task 16 to the rebuilt page:

- Replace `Capability.ProfileWrite` with per-category Read and Write
  capabilities (health, social/economic, guardian/followup, guidance). One
  exhaustive switch maps tab key to capability.
- `GetAllTabs` omits tabs the actor cannot read. The VM hides those tabs
  and makes read-only tabs read-only.
- `SaveRiskSnapshot` requires `ProfileSocialWrite` plus `RequireCycle`.
- Print (ticket 09) leaves out hidden tabs.
- Add guard tests that keep sensitive fields out of list, search, dashboard
  and CSV output.

## Acceptance

- Per-role tests for every tab: visible, read-only or hidden, as set by the
  Task 17 role map.

## Comments

Owner decision: all roles may edit all profile categories except teacher. Teachers may view all categories, including health and psychological notes, but may not edit them.
