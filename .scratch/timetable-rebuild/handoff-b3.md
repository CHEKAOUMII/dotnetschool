# B3 handoff

Partial implementation; not ready for integration as complete.

- Candidate provider now returns only active current-year repository teachers, retains canonically mapped keys, returns no targets without a repository, and propagates repository failures. Subject-specific classification retains alternatives.
- Document clone and codec supplement missing teacher metadata from resolved activities without changing the source document; batch candidates also receive that metadata.
- Joint activities currently use their combined StudentsLabel as a single row. This avoids partial reassignment but requires further verification of group visibility and filtering.
- Application project build passed (zero warnings/errors). Existing focused filter for redistribution, codec and candidates passed 6 tests.
- Required new boundary-repository and real workspace ApplyChangeSet -> Encode -> Decode regressions were not added. Review the metadata case where a key exists with unresolved metadata, and verify all joint activity group representations. The requested task remains incomplete until those tests and any resulting fixes are completed.
