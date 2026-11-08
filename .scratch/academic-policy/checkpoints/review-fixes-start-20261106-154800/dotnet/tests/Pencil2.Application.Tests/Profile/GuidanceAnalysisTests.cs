using Pencil2.Application.Profile;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Application.Tests.Profile;

public sealed class GuidanceAnalysisTests
{
    public static IEnumerable<object[]> Streams()
    {
        foreach (string stream in new[] { "tc_sci", "sm_a", "sm_b", "sp", "svt", "se", "eco", "gc", "tech" })
        {
            yield return [stream, true];
        }
        foreach (string stream in new[] { "tc_lit", "lettres", "sh" })
        {
            yield return [stream, false];
        }
    }

    [Theory]
    [MemberData(nameof(Streams))]
    public void StreamsMatchStrongOrBalancedSubjectGroups(string stream, bool scientific)
    {
        GuidanceResult science = GuidanceAnalysis.Analyze(CycleCodes.Qualifiant, stream, Values(10, 16));
        GuidanceResult literary = GuidanceAnalysis.Analyze(CycleCodes.Qualifiant, stream, Values(16, 10));
        GuidanceResult balanced = GuidanceAnalysis.Analyze(CycleCodes.Qualifiant, stream, Values(12, 12));
        Assert.Equal(scientific ? 88 : 28, science.AlignmentScore);
        Assert.Equal(scientific ? 28 : 88, literary.AlignmentScore);
        Assert.Equal(72, balanced.AlignmentScore);
        Assert.Equal(scientific ? "good" : "danger", science.Tone);
    }

    [Fact]
    public void MissingGroupsAndOtherCyclesDoNotProduceAlignment()
    {
        var incomplete = GuidanceAnalysis.Analyze(CycleCodes.Qualifiant, "sp", Values(12, null));
        Assert.False(incomplete.Applicable);
        Assert.Null(incomplete.AlignmentScore);
        var collegial = GuidanceAnalysis.Analyze(CycleCodes.Collegial, "sp", Values(12, 15));
        Assert.False(collegial.Applicable);
        Assert.Null(collegial.AlignmentScore);
        Assert.Equal("التوجيه حسب الشعب خاص بالسلك التأهيلي", collegial.Title);
        Assert.Equal(60, GuidanceAnalysis.Analyze(CycleCodes.Qualifiant, "other", Values(12, 15)).AlignmentScore);
    }

    [Fact]
    public void SubjectMatchingPrefersLongestAndBranchMappingUsesSection()
    {
        var matches = GuidanceAnalysis.MatchSubjects(new Dictionary<string, double>
        {
            ["عربية"] = 11, ["اللغة العربية"] = 14, ["الرياضيات"] = 16,
            ["اللغة الفرنسية"] = 12, ["التاريخ والجغرافيا"] = 13, ["علوم الحياة والأرض"] = 17,
        });
        Assert.Equal(14, matches["lit_arabic"].Average);
        Assert.Equal(16, matches["sci_math"].Average);
        Assert.Equal(17, matches["sci_svt"].Average);
        Assert.Equal("sp", GuidanceAnalysis.StreamForSection("2BACSP1"));
        Assert.Null(GuidanceAnalysis.StreamForSection("3AC1"));
    }

    private static Dictionary<string, double?> Values(double? literary, double? science) =>
        new Dictionary<string, double?> { ["lit_arabic"] = literary, ["sci_math"] = science };
}
