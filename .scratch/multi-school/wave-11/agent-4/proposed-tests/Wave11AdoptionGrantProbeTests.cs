// DRAFT — Wave 11 agent-4. DO NOT ADD to the tree until Wave 10 is delivered
// and the coordinator integrates. Uses only verified public APIs:
// SchoolAdoptionService.ClassifySchema / CountsPreserved (public static).
// The grant-probe half is a binding sketch for the adoption owner (P2-2):
// SchoolAdoptionService.PlanAsync must gain a grant-matrix probe before the
// last test can go green; do not fake it green.
using Pencil2.Migrator.Schools.Adoption;
using Xunit;

namespace Pencil2.Migrator.Tests;

/// <summary>
/// Wave-11 adoption schema classification + counts preservation (pure, no DB),
/// plus the grant-probe scenario that P2-2 requires wiring into PlanAsync.
/// Synthetic migration ids use the compiled timestamp-prefixed shape.
/// </summary>
public sealed class Wave11AdoptionGrantProbeTests
{
    private static readonly string[] Compiled =
    [
        "20261208200844_0001_PostgreSqlBaseline",
        "20261212003323_0003_TeachingAssignmentUniqueness",
        "20261212003411_0004_AcademicIntegrityChecks",
        "20261214140000_0010_TemporaryPasswordExpiry",
    ];

    [Fact]
    public void ClassifySchema_ExactHead_IsAtHead() =>
        Assert.Equal(SchoolAdoptionSchemaState.AtHead,
            SchoolAdoptionService.ClassifySchema(Compiled, Compiled).State);

    [Fact]
    public void ClassifySchema_StrictPrefix_IsOlderPrefixWithPendingSuffix()
    {
        var applied = Compiled.Take(2).ToList();
        var result = SchoolAdoptionService.ClassifySchema(applied, Compiled);
        Assert.Equal(SchoolAdoptionSchemaState.OlderPrefix, result.State);
        Assert.Equal(Compiled.Skip(2).ToList(), result.PendingMigrationIds);
        Assert.Equal(Compiled[^1], result.ExpectedHeadMigrationId);
    }

    [Fact]
    public void ClassifySchema_Gap_IsDiverged()
    {
        var applied = new List<string> { Compiled[0], Compiled[2] };
        Assert.Equal(SchoolAdoptionSchemaState.DivergedHistory,
            SchoolAdoptionService.ClassifySchema(applied, Compiled).State);
    }

    [Fact]
    public void ClassifySchema_Duplicate_IsDiverged() =>
        Assert.Equal(SchoolAdoptionSchemaState.DivergedHistory,
            SchoolAdoptionService.ClassifySchema(
                [Compiled[0], Compiled[0]], Compiled).State);

    [Fact]
    public void ClassifySchema_UnknownNewer_IsUnknownHistory() =>
        Assert.Equal(SchoolAdoptionSchemaState.UnknownHistory,
            SchoolAdoptionService.ClassifySchema(
                [Compiled[0], "20270101000000_9999_Future"], Compiled).State);

    [Fact]
    public void ClassifySchema_Empty_IsEmptyHistoryNeverGuessed() =>
        Assert.Equal(SchoolAdoptionSchemaState.EmptyHistory,
            SchoolAdoptionService.ClassifySchema([], Compiled).State);

    // INTEGRATION SCENARIO (real PG19 lab, coordinator only — see lab-scenarios-ar.md S5):
    // Given: existing synthetic school DB at head, stamped identity, one active directeur,
    //        but PUBLIC still has CONNECT (harden not run).
    // When:  adoption PlanAsync runs (after P2-2 probe wiring).
    // Then:  plan is blocked with a grant/public-connect blocker and nothing is written
    //        in either database. Until the probe exists this scenario MUST fail:
    //        today's PlanAsync does not inspect grants at all — that failure is the
    //        P2-2 regression evidence. Do not delete or skip it silently; bind it to
    //        the new blocker code when the adoption owner lands the probe.
}
