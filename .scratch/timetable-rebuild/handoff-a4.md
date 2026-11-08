# A4 persistence handoff

Configured revision and generation as EF concurrency tokens and updated the model snapshot. Repository translates EF concurrency failures on its row and SQLite unique-index failures on insert; expected revision 0 now requires absence. Existing policy handling and ambient scope remain intact.

Independent SQLite contexts demonstrate stale tracked update and delete fail. Focused infrastructure integration/migration suite passed 9 tests before the final explicit-zero edge adjustment; application save suite passed 15. A rerun after that adjustment was started. The test exercises EF directly, not repository exception translation. Controlled competing creation, repository-level races, and delete/recreate coverage remain necessary before claiming R4 complete. Other save/policy/workspace integration remains with the parent.

Final rerun after the explicit-zero adjustment: infrastructure integration/migration suite passed 9/9.
