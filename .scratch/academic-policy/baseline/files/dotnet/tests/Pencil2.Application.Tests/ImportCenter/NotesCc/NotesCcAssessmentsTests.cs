using Pencil2.Application.ImportCenter.NotesCc;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter.NotesCc;

public sealed class NotesCcAssessmentsTests
{
    public static TheoryData<string, string, string, string, string> Assessments => new()
    {
        { "#1#", "EXAM_1", "الفرض الأول", " (فرض 1)", NotesCcAssessmentKinds.Exam },
        { "#2#", "EXAM_2", "الفرض الثاني", " (فرض 2)", NotesCcAssessmentKinds.Exam },
        { "#3#", "EXAM_3", "الفرض الثالث", " (فرض 3)", NotesCcAssessmentKinds.Exam },
        { "#5#", "EXAM_4", "الفرض الرابع", " (فرض 4)", NotesCcAssessmentKinds.Exam },
        { "#6#", "ORAL", "الفرض الشفهي", " (الفرض الشفهي)", NotesCcAssessmentKinds.Exam },
        { "#4#", "ACTIVITIES", "الأنشطة المندمجة", " (الأنشطة المندمجة)", NotesCcAssessmentKinds.Activity },
    };

    [Theory]
    [MemberData(nameof(Assessments))]
    public void MapsEveryMarkerToItsCodeLabelKindAndSuffix(
        string marker,
        string code,
        string header,
        string suffix,
        string kind)
    {
        NotesCcAssessment assessment = Assert.IsType<NotesCcAssessment>(
            NotesCcAssessments.ResolveMarker(marker));

        Assert.Equal(code, assessment.Code);
        Assert.Equal(header, assessment.HeaderAr);
        Assert.Equal(suffix, assessment.LegacySuffix);
        Assert.Equal(kind, assessment.Kind);
        Assert.False(assessment.IsIgnored);
        Assert.Same(assessment, NotesCcAssessments.ResolveCode(code));
    }

    [Fact]
    public void ActivitiesIsAnActivityNotAnExam()
    {
        NotesCcAssessment? assessment = NotesCcAssessments.ResolveMarker("#4#");

        Assert.NotNull(assessment);
        Assert.True(assessment.IsActivity);
        Assert.Equal(NotesCcAssessmentKinds.Activity, assessment.Kind);
    }

    [Fact]
    public void NotesBlockIsIgnored()
    {
        NotesCcAssessment? assessment = NotesCcAssessments.ResolveMarker("#100#");

        Assert.NotNull(assessment);
        Assert.True(assessment.IsIgnored);
        Assert.Equal(string.Empty, assessment.Code);
        Assert.Null(assessment.LegacySuffix);
        Assert.Null(NotesCcAssessments.ResolveCode(string.Empty));
    }

    [Theory]
    [InlineData("#9#")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("#1")]
    public void UnknownMarkersDoNotResolve(string? marker)
    {
        Assert.Null(NotesCcAssessments.ResolveMarker(marker));
    }

    [Theory]
    [InlineData("#1#", "الفرض الأول", true)]
    [InlineData("#1#", " الفرض  الأول ", true)]
    [InlineData("#1#", "الفرض الاول", true)]
    [InlineData("#1#", "الفرض الثاني", false)]
    [InlineData("#1#", "", false)]
    [InlineData("#4#", "الأنشطة المندمجة", true)]
    [InlineData("#100#", "أي نص", true)]
    [InlineData("#9#", "أي نص", false)]
    public void HeaderCrossCheckIsNormalizationInsensitiveAndTheMarkerWins(
        string marker,
        string header,
        bool expected)
    {
        Assert.Equal(expected, NotesCcAssessments.HeaderMatches(marker, header));
    }
}
