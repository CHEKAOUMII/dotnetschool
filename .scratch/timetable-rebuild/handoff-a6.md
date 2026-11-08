# A6 handoff

Added `dotnet/tests/Pencil2.Infrastructure.Tests/Repositories/TimetableRepositoryRaceTests.cs` and this handoff. Four real migrated file SQLite tests cover stale tracked repository writes and deletes with translated EF concurrency exceptions, deterministic concurrent insertion and unique-constraint translation, expected-absence rejection, and delete/recreate generation protection. Database contents and revisions are checked after conflicts.

Verification: `dotnet test dotnet/tests/Pencil2.Infrastructure.Tests --filter FullyQualifiedName~TimetableRepositoryRaceTests --nologo` passed 4/4 on current source. Applied test-guard: tests exercise distinct repository behaviors with real infrastructure and no mocked sessions. No production fix or integration requirement identified in this bounded scope. This is not a whole-feature completion claim.
