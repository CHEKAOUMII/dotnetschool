using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter.Fet;

public sealed class FetTeacherResolverTests
{
    private static readonly int[] AmbiguousTeacherIds = [1, 3];

    private static Teacher Teacher(
        int id,
        string name,
        string? cin = null,
        string? frenchName = null) =>
        new()
        {
            Id = id,
            SchoolYear = "2025/2026",
            FullName = name,
            FullNameFr = frenchName,
            Cin = cin,
        };

    private static TeacherAlias Alias(int id, string name, string storedNormalized = "deliberately-stale") =>
        new()
        {
            TeacherId = id,
            SchoolYear = "2025/2026",
            AliasName = name,
            AliasNormalized = storedNormalized,
        };

    [Fact]
    public void CinMatchNormalizesSpacingAndLeadingZerosBeforeOtherNames()
    {
        var teachers = new[] { Teacher(9, "مريم العلمي", "Z12345") };
        FetTeacherResolution resolution = FetTeacherResolver.Resolve(
            "Z 012345",
            teachers,
            [Alias(9, "اسم قديم")]);

        Assert.Equal(9, resolution.TeacherId);
        Assert.Equal("cin", resolution.MatchStatus);
        Assert.Equal("cin", resolution.Method);
    }

    [Fact]
    public void AliasMatchRecomputesTheKeyInsteadOfTrustingStoredNormalizedValue()
    {
        var teachers = new[] { Teacher(2, "عبد الله العلمي") };
        FetTeacherResolution resolution = FetTeacherResolver.Resolve(
            "العلمي عبد الله",
            teachers,
            [Alias(2, "العلمي عبد الله")]);

        Assert.Equal(2, resolution.TeacherId);
        Assert.Equal("alias", resolution.Method);
        Assert.Equal("matched", resolution.MatchStatus);
    }

    [Fact]
    public void NameMatchUsesFrenchAndArabicNameVariantsButDoesNotFuzzyMatch()
    {
        var teachers = new[] { Teacher(4, "مريم بنعلي", frenchName: "Marie Benali") };
        FetTeacherResolution exact = FetTeacherResolver.Resolve("Benali Marie", teachers, []);
        FetTeacherResolution different = FetTeacherResolver.Resolve("Marie Ben Ali", teachers, []);

        Assert.Equal(4, exact.TeacherId);
        Assert.Equal("name", exact.Method);
        Assert.Null(different.TeacherId);
        Assert.Equal("unmatched", different.MatchStatus);
    }

    [Fact]
    public void DuplicateExactNamesAreAmbiguousAndUnmappedPlaceholdersStayUnmatched()
    {
        Teacher[] teachers =
        [
            Teacher(1, "سعيد المرابط"),
            Teacher(3, "المرابط سعيد"),
        ];
        FetTeacherResolution ambiguous = FetTeacherResolver.Resolve("المرابط سعيد", teachers, []);
        FetTeacherResolution placeholder = FetTeacherResolver.Resolve("MATH01", teachers, []);

        Assert.Equal("ambiguous", ambiguous.MatchStatus);
        Assert.Equal(AmbiguousTeacherIds, ambiguous.CandidateTeacherIds);
        Assert.Equal("placeholder", placeholder.MatchStatus);
        Assert.Null(placeholder.TeacherId);
    }

    [Fact]
    public void SavedPlaceholderAliasWinsOverThePlaceholderPattern()
    {
        var teachers = new[] { Teacher(5, "أستاذ الرياضيات") };
        FetTeacherResolution resolution = FetTeacherResolver.Resolve(
            "MATH01",
            teachers,
            [Alias(5, "MATH01")]);

        Assert.Equal(5, resolution.TeacherId);
        Assert.Equal("alias", resolution.Method);
        Assert.Equal("matched", resolution.MatchStatus);
    }

    [Fact]
    public void CinShapedPlaceholderResolvesByCinBeforeThePlaceholderPattern()
    {
        var teachers = new[] { Teacher(6, "أستاذ الرياضيات", "MATH01") };
        FetTeacherResolution resolution = FetTeacherResolver.Resolve("MATH01", teachers, []);

        Assert.Equal(6, resolution.TeacherId);
        Assert.Equal("cin", resolution.Method);
        Assert.Equal("cin", resolution.MatchStatus);
    }

    [Fact]
    public void ExactNameThatLooksLikeAPlaceholderStillResolves()
    {
        var teachers = new[] { Teacher(7, "MATH01") };
        FetTeacherResolution resolution = FetTeacherResolver.Resolve("MATH01", teachers, []);

        Assert.Equal(7, resolution.TeacherId);
        Assert.Equal("name", resolution.Method);
    }
}
