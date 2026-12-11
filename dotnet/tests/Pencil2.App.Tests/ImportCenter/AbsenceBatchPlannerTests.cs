using Pencil2.App.ImportCenter;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Absences;
using Xunit;

namespace Pencil2.App.Tests.ImportCenter;

/// <summary>
/// Pure batch-planning rules for absences (F09): (data year, cycle) grouping
/// from header evidence, institution/year/cycle-scoped duplicate keys and the
/// active-group choice. No WPF or pipeline is involved.
/// </summary>
public sealed class AbsenceBatchPlannerTests
{
    private const string Collegial = "secondary_collegial";
    private const string Qualifiant = "secondary_qualifiant";

    private static MassarAbsenceIdentity Identity(
        string layout = "L1",
        string schoolCode = "10401E",
        string schoolYear = "2026/2027",
        string level = "الأولى إعدادي عام",
        string section = "1APIC-1",
        string month = "10",
        string nefstat = "") => new(
        Layout: layout,
        SchoolCode: schoolCode,
        SchoolName: "ثانوية اختبار",
        SchoolYear: schoolYear,
        Level: level,
        Section: section,
        Month: month,
        ClassGuid: "bc7abddf-5b85-4b5d-b848-15dfab6ef794",
        Nefstat: nefstat,
        Session: "1");

    [Fact]
    public void CollegialLevelAndSectionResolveToActiveDestination()
    {
        AbsenceBatchDestination destination =
            AbsenceBatchPlanner.ResolveDestination(Identity());

        Assert.True(destination.IsKnownCycle);
        Assert.Equal(Collegial, destination.CycleCode);
        Assert.Equal("2026/2027", destination.SchoolYear);
        Assert.True(AbsenceBatchPlanner.IsActiveDestination(destination, "2026/2027", Collegial));
        Assert.False(AbsenceBatchPlanner.IsActiveDestination(destination, "2026/2027", Qualifiant));
        Assert.False(AbsenceBatchPlanner.IsActiveDestination(destination, "2025/2026", Collegial));
    }

    [Fact]
    public void QualifiantSectionAndLevelResolveToQualifiant()
    {
        AbsenceBatchDestination destination = AbsenceBatchPlanner.ResolveDestination(
            Identity(level: "الثانية ثانوي تأهيلي", section: "2BAC-1"));

        Assert.True(destination.IsKnownCycle);
        Assert.Equal(Qualifiant, destination.CycleCode);
        Assert.True(AbsenceBatchPlanner.IsActiveDestination(destination, "2026/2027", Qualifiant));
    }

    [Fact]
    public void ConflictingLevelAndSectionEvidenceStaysUnknown()
    {
        AbsenceBatchDestination destination = AbsenceBatchPlanner.ResolveDestination(
            Identity(level: "الأولى إعدادي عام", section: "2BAC-1"));

        Assert.False(destination.IsKnownCycle);
        Assert.Contains("unknown:", destination.GroupKey, StringComparison.Ordinal);
    }

    [Fact]
    public void NefstatIdentifiesTheCycleAndConflictsWithContradictoryLevelEvidence()
    {
        AbsenceBatchDestination fromNefstat = AbsenceBatchPlanner.ResolveDestination(
            Identity(level: "", section: "", nefstat: "3A31101110"));

        Assert.True(fromNefstat.IsKnownCycle);
        Assert.Equal(Qualifiant, fromNefstat.CycleCode);

        AbsenceCycleSuggestion conflict = AbsenceBatchPlanner.SuggestCycle(
            Identity(level: "الأولى إعدادي عام", section: "", nefstat: "3A31101110"));

        Assert.True(conflict.IsConflict);
        Assert.Null(conflict.CycleCode);
    }

    [Fact]
    public void DistinctUnknownEvidenceKeepsDistinctGroups()
    {
        AbsenceBatchDestination first = AbsenceBatchPlanner.ResolveDestination(
            Identity(level: "مستوى غامض أ", section: "X1"));
        AbsenceBatchDestination second = AbsenceBatchPlanner.ResolveDestination(
            Identity(level: "مستوى غامض ب", section: "X1"));

        Assert.False(first.IsKnownCycle);
        Assert.False(second.IsKnownCycle);
        Assert.NotEqual(first.GroupKey, second.GroupKey);
    }

    [Fact]
    public void DuplicateKeyIsScopedByInstitutionYearAndCycle()
    {
        MassarAbsenceIdentity baseline = Identity();
        string baselineKey = AbsenceBatchPlanner.DuplicateKey(
            baseline, AbsenceBatchPlanner.ResolveDestination(baseline));

        // Same identity again duplicates; another institution never supersedes.
        string sameKey = AbsenceBatchPlanner.DuplicateKey(
            Identity(), AbsenceBatchPlanner.ResolveDestination(Identity()));
        Assert.Equal(baselineKey, sameKey);

        MassarAbsenceIdentity otherSchool = Identity(schoolCode: "20999X");
        Assert.NotEqual(baselineKey, AbsenceBatchPlanner.DuplicateKey(
            otherSchool, AbsenceBatchPlanner.ResolveDestination(otherSchool)));

        MassarAbsenceIdentity otherYear = Identity(schoolYear: "2025/2026");
        Assert.NotEqual(baselineKey, AbsenceBatchPlanner.DuplicateKey(
            otherYear, AbsenceBatchPlanner.ResolveDestination(otherYear)));

        MassarAbsenceIdentity otherCycle = Identity(level: "الثانية ثانوي تأهيلي", section: "2BAC-1");
        Assert.NotEqual(baselineKey, AbsenceBatchPlanner.DuplicateKey(
            otherCycle, AbsenceBatchPlanner.ResolveDestination(otherCycle)));
    }

    [Fact]
    public void DuplicateKeyWithoutInstitutionCodeStillScopesByYearCycleSectionMonth()
    {
        // L2/L3 identify the institution by name.
        MassarAbsenceIdentity first = Identity(layout: "L2", schoolCode: "", section: "1APIC-1", month: "10");
        MassarAbsenceIdentity otherSection = Identity(layout: "L2", schoolCode: "", section: "1APIC-2", month: "10");
        MassarAbsenceIdentity otherMonth = Identity(layout: "L2", schoolCode: "", section: "1APIC-1", month: "11");
        MassarAbsenceIdentity otherInstitution = first with { SchoolName = "مؤسسة أخرى" };

        string firstKey = AbsenceBatchPlanner.DuplicateKey(first, AbsenceBatchPlanner.ResolveDestination(first));
        Assert.NotEqual(firstKey, AbsenceBatchPlanner.DuplicateKey(
            otherSection, AbsenceBatchPlanner.ResolveDestination(otherSection)));
        Assert.NotEqual(firstKey, AbsenceBatchPlanner.DuplicateKey(
            otherMonth, AbsenceBatchPlanner.ResolveDestination(otherMonth)));
        Assert.NotEqual(firstKey, AbsenceBatchPlanner.DuplicateKey(
            otherInstitution, AbsenceBatchPlanner.ResolveDestination(otherInstitution)));
    }

    [Fact]
    public void DuplicateDetectionNormalizesMonthAndRequiresSectionEvidence()
    {
        var older = new AbsenceBatchItem("older.xlsx", DateTime.UnixEpoch);
        var newer = new AbsenceBatchItem("newer.xlsx", DateTime.UnixEpoch.AddMinutes(1));
        older.SetIdentity(Identity(month: "09"), "HASH");
        newer.SetIdentity(Identity(month: "9"), "HASH");

        Assert.Same(newer, Assert.Single(AbsenceBatchPlanner.FindDuplicateGroups([older, newer])).Newest);

        older.SetIdentity(Identity(month: "09", section: ""), "HASH");
        newer.SetIdentity(Identity(month: "9", section: ""), "HASH");
        Assert.Empty(AbsenceBatchPlanner.FindDuplicateGroups([older, newer]));
    }

    [Fact]
    public void YearlyL3FilesDuplicateWithinSameSectionAndYear()
    {
        MassarAbsenceIdentity first = Identity(layout: "L3", month: "", schoolCode: "");
        MassarAbsenceIdentity second = Identity(layout: "L3", month: "", schoolCode: "");
        MassarAbsenceIdentity monthly = Identity(layout: "L2", month: "10", schoolCode: "");

        string firstKey = AbsenceBatchPlanner.DuplicateKey(first, AbsenceBatchPlanner.ResolveDestination(first));

        Assert.Equal(firstKey, AbsenceBatchPlanner.DuplicateKey(
            second, AbsenceBatchPlanner.ResolveDestination(second)));
        Assert.NotEqual(firstKey, AbsenceBatchPlanner.DuplicateKey(
            monthly, AbsenceBatchPlanner.ResolveDestination(monthly)));
    }

    [Fact]
    public void ChooseActiveDestinationPrefersSessionDestinationOverLargerGroup()
    {
        AbsenceBatchDestination collegial =
            AbsenceBatchPlanner.ResolveDestination(Identity());
        AbsenceBatchDestination qualifiant = AbsenceBatchPlanner.ResolveDestination(
            Identity(level: "الثانية ثانوي تأهيلي", section: "2BAC-1"));

        AbsenceBatchDestination? active = AbsenceBatchPlanner.ChooseActiveDestination(
            [(qualifiant, 5), (collegial, 1)], "2026/2027", Collegial);

        Assert.Equal(collegial.GroupKey, active?.GroupKey);
    }

    [Fact]
    public void ChooseActiveDestinationFallsBackToLargestKnownThenUnknownGroup()
    {
        AbsenceBatchDestination qualifiant = AbsenceBatchPlanner.ResolveDestination(
            Identity(level: "الثانية ثانوي تأهيلي", section: "2BAC-1"));
        AbsenceBatchDestination unknown = AbsenceBatchPlanner.ResolveDestination(
            Identity(level: "مستوى غامض", section: "X1"));

        // No session match (other year): largest known group wins.
        AbsenceBatchDestination? knownFallback = AbsenceBatchPlanner.ChooseActiveDestination(
            [(unknown, 9), (qualifiant, 2)], "2030/2031", Collegial);
        Assert.Equal(qualifiant.GroupKey, knownFallback?.GroupKey);

        // Only unknown evidence: that group is still chosen so its files are
        // previewed explicitly instead of dropped.
        AbsenceBatchDestination? unknownFallback = AbsenceBatchPlanner.ChooseActiveDestination(
            [(unknown, 3)], "2026/2027", Collegial);
        Assert.Equal(unknown.GroupKey, unknownFallback?.GroupKey);

        Assert.Null(AbsenceBatchPlanner.ChooseActiveDestination([], "2026/2027", Collegial));
    }

    [Fact]
    public void FindDuplicateGroupsKeepsNewestProbedFile()
    {
        var older = new AbsenceBatchItem("C:\\abs\\old.xlsx", new DateTime(2026, 10, 1, 10, 0, 0, DateTimeKind.Utc));
        older.SetIdentity(Identity(), "HASH");
        older.Status = AbsenceBatchStatus.Pending;

        var newer = new AbsenceBatchItem("C:\\abs\\new.xlsx", new DateTime(2026, 10, 2, 10, 0, 0, DateTimeKind.Utc));
        newer.SetIdentity(Identity(), "HASH");
        newer.Status = AbsenceBatchStatus.Pending;

        var differentMonth = new AbsenceBatchItem("C:\\abs\\nov.xlsx", new DateTime(2026, 10, 1, 12, 0, 0, DateTimeKind.Utc));
        differentMonth.SetIdentity(Identity(month: "11"), "HASH");
        differentMonth.Status = AbsenceBatchStatus.Pending;

        var groups = AbsenceBatchPlanner.FindDuplicateGroups([older, newer, differentMonth]);

        var group = Assert.Single(groups);
        Assert.Equal(newer.Path, group.Newest.Path);
        Assert.Equal(older.Path, Assert.Single(group.Duplicates).Path);
    }

    [Fact]
    public void FindDuplicateGroupsFallsBackToSectionAndMonthWithoutIdentity()
    {
        var older = new AbsenceBatchItem("C:\\abs\\old.xlsx", new DateTime(2026, 10, 1, 10, 0, 0, DateTimeKind.Utc))
        {
            ClassName = "1APIC-1",
            Month = "10",
            Status = AbsenceBatchStatus.Ready,
        };
        var newer = new AbsenceBatchItem("C:\\abs\\new.xlsx", new DateTime(2026, 10, 2, 10, 0, 0, DateTimeKind.Utc))
        {
            ClassName = "1APIC-1",
            Month = "10",
            Status = AbsenceBatchStatus.Ready,
        };

        // Items whose identity evidence is insufficient (no identity, no
        // section/month) must never be grouped as duplicates of each other.
        var unidentified = new AbsenceBatchItem("C:\\abs\\x.xlsx", new DateTime(2026, 10, 3, 10, 0, 0, DateTimeKind.Utc))
        {
            Status = AbsenceBatchStatus.Pending,
        };
        var unidentified2 = new AbsenceBatchItem("C:\\abs\\y.xlsx", new DateTime(2026, 10, 4, 10, 0, 0, DateTimeKind.Utc))
        {
            Status = AbsenceBatchStatus.Pending,
        };

        var groups = AbsenceBatchPlanner.FindDuplicateGroups([older, newer, unidentified, unidentified2]);

        var group = Assert.Single(groups);
        Assert.Equal(newer.Path, group.Newest.Path);
        Assert.Equal(older.Path, Assert.Single(group.Duplicates).Path);
    }

    [Fact]
    public void SuggestCycleReportsConflictInsteadOfGuessing()
    {
        AbsenceCycleSuggestion suggestion = AbsenceBatchPlanner.SuggestCycle(
            Identity(level: "الأولى إعدادي عام", section: "2BAC-1"));

        Assert.Null(suggestion.CycleCode);
        Assert.True(suggestion.IsConflict);
    }
}
