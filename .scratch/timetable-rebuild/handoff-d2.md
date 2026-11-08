# D2 handoff

Implemented initial fail-closed validation of grade intents, malformed baseline rejection, review validation, and baseline/candidate assignment correlation. Existing TimetableSaveServiceTests pass in Release (26 tests).

Incomplete: add GradeSyncIntentSafetyTests covering excluded intents, stale targets and malformed baseline; verify joint activity and multiple old teacher attribution and review the conservative matching logic against real redistribution fixtures. The correlation currently requires every matching baseline activity to have the same old teacher and a matching candidate activity; it may reject legitimate subgroup cases. No commit made.
