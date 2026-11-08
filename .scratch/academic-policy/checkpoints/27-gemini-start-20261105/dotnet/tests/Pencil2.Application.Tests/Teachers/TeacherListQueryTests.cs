using Pencil2.Application.Teachers;
using Pencil2.Domain.Teachers;
using Xunit;

namespace Pencil2.Application.Tests.Teachers;

public sealed class TeacherListQueryTests
{
    private static readonly string[] ExpectedCadres = ["ا", "ب"];
    private static readonly string[] ExpectedSubjects = ["رياضيات", "علوم"];

    private static TeacherListItem Row(
        string fullName = "أحمد العلوي",
        string? gender = null,
        string? cadre = null,
        string? subject = null,
        string? specialty = null,
        string? source = null,
        string? functionTitle = null,
        string? position = null,
        string? statut = null,
        bool surplusFlag = false,
        string? ppr = null,
        string? phone = null,
        string? cin = null,
        string? fullNameFr = null) =>
        new(0, fullName, ppr, subject, TeacherScopeType.TeachingAssignment, false,
            FullNameFr: fullNameFr, Cin: cin, Phone: phone, Gender: gender,
            Cadre: cadre, FunctionTitle: functionTitle, Position: position,
            Statut: statut, SpecialtySubject: specialty, Source: source,
            SurplusFlag: surplusFlag);

    [Theory]
    [InlineData(true, null, null, null, true)] // is_surplus flag wins
    [InlineData(false, "Enseignant en surnombre", null, null, true)]
    [InlineData(false, null, "Excédentaire", null, true)]
    [InlineData(false, null, "excedentaire", null, true)]
    [InlineData(false, null, null, "أستاذ فائض", true)]
    [InlineData(false, null, null, "مدرس", false)]
    [InlineData(false, null, null, null, false)]
    public void IsSurplusFollowsLegacyPredicate(
        bool flag, string? position, string? statut, string? function, bool expected)
    {
        var row = Row(position: position, statut: statut, functionTitle: function, surplusFlag: flag);
        Assert.Equal(expected, TeacherListPredicates.IsSurplus(row));
        Assert.Equal(expected, row.IsSurplus);
    }

    [Theory]
    [InlineData("مدرس", true)]
    [InlineData("مدرس فائض", true)]
    [InlineData("Enseignant", true)]
    [InlineData("enseignant en surnombre", true)]
    [InlineData("أستاذ فائض", true)]
    [InlineData("مدير", false)]
    [InlineData(null, false)]
    public void IsTeachingRoleFollowsLegacyPredicate(string? functionTitle, bool expected) =>
        Assert.Equal(expected, TeacherListPredicates.IsTeachingRole(functionTitle));

    [Theory]
    [InlineData("1", TeacherGenderKind.Male)]
    [InlineData("ذكر", TeacherGenderKind.Male)]
    [InlineData("2", TeacherGenderKind.Female)]
    [InlineData("أنثى", TeacherGenderKind.Female)]
    [InlineData(null, TeacherGenderKind.Unknown)]
    [InlineData("", TeacherGenderKind.Unknown)]
    [InlineData("M", TeacherGenderKind.Unknown)]
    public void ClassifyGenderFollowsLegacyPredicate(string? gender, TeacherGenderKind expected) =>
        Assert.Equal(expected, TeacherListPredicates.ClassifyGender(gender));

    [Theory]
    [InlineData("agent_xml", "الوزارة")]
    [InlineData("fet", "FET")]
    [InlineData("manual", "يدوي")]
    [InlineData(null, "يدوي")]
    [InlineData("", "يدوي")]
    public void SourceLabelMapsKnownSources(string? source, string expected) =>
        Assert.Equal(expected, TeacherListPredicates.SourceLabel(source));

    [Fact]
    public void SubjectLabelPrefersSpecialty()
    {
        Assert.Equal("الرياضيات", TeacherListPredicates.SubjectLabel("الرياضيات", "علوم"));
        Assert.Equal("علوم", TeacherListPredicates.SubjectLabel(null, "علوم"));
        Assert.Null(TeacherListPredicates.SubjectLabel(null, null));
    }

    [Theory]
    [InlineData("أحمد", true)] // full_name
    [InlineData("ahmed", true)] // full_name_fr (case-insensitive)
    [InlineData("A123", true)] // ppr
    [InlineData("رياضيات", true)] // subject
    [InlineData("فيزياء", true)] // specialty_subject
    [InlineData("061234", true)] // phone
    [InlineData("EE99", true)] // cin
    [InlineData("  أحمد  ", true)] // trimmed
    [InlineData("غير موجود", false)]
    [InlineData("", true)]
    public void MatchesTextSearchesLegacyHaystack(string query, bool expected)
    {
        var row = Row("أحمد العلوي", ppr: "A123", phone: "0612345678", cin: "EE99",
            fullNameFr: "Ahmed Alaoui", subject: "رياضيات", specialty: "فيزياء");
        Assert.Equal(expected, TeacherListPredicates.MatchesText(row, query));
    }

    [Fact]
    public void MatchesCombinesAllFilters()
    {
        var rows = new[]
        {
            Row("أحمد", gender: "ذكر", cadre: "أساتذة التعليم الثانوي", subject: "رياضيات",
                source: "agent_xml", functionTitle: "مدرس"),
            Row("فاطمة", gender: "أنثى", cadre: "أساتذة التعليم الابتدائي", subject: "فرنسية",
                source: "manual", functionTitle: "مديرة"),
            Row("خالد", gender: "1", cadre: "أساتذة التعليم الثانوي", subject: "رياضيات",
                source: "fet", functionTitle: "Enseignant", surplusFlag: true),
        };

        Assert.Equal(3, TeacherListPredicates.Apply(rows, new TeacherQuery()).Count);
        Assert.Single(TeacherListPredicates.Apply(rows, new TeacherQuery(Text: "فاطمة")));
        Assert.Equal(2, TeacherListPredicates.Apply(
            rows, new TeacherQuery(Gender: TeacherQuery.GenderMale)).Count);
        Assert.Single(TeacherListPredicates.Apply(
            rows, new TeacherQuery(Gender: TeacherQuery.GenderFemale)));
        Assert.Equal(2, TeacherListPredicates.Apply(
            rows, new TeacherQuery(Subject: "رياضيات")).Count);
        Assert.Equal(2, TeacherListPredicates.Apply(
            rows, new TeacherQuery(Cadre: "أساتذة التعليم الثانوي")).Count);
        Assert.Single(TeacherListPredicates.Apply(
            rows, new TeacherQuery(Source: TeacherQuery.SourceMinistryFile)));
        Assert.Equal(2, TeacherListPredicates.Apply(
            rows, new TeacherQuery(Function: TeacherQuery.FunctionTeaching)).Count);
        Assert.Single(TeacherListPredicates.Apply(
            rows, new TeacherQuery(Function: TeacherQuery.FunctionNonTeaching)));
        Assert.Single(TeacherListPredicates.Apply(rows, new TeacherQuery(SurplusOnly: true)));

        // Combined: male + secondary cadre + teaching role
        Assert.Equal(2, TeacherListPredicates.Apply(rows, new TeacherQuery(
            Gender: TeacherQuery.GenderMale,
            Cadre: "أساتذة التعليم الثانوي",
            Function: TeacherQuery.FunctionTeaching)).Count);
    }

    [Fact]
    public void ComputeStatsCountsUnfilteredSet()
    {
        var rows = new[]
        {
            Row("أحمد", gender: "ذكر", source: "agent_xml"),
            Row("فاطمة", gender: "أنثى", source: "manual", surplusFlag: true),
            Row("خالد", gender: "1", source: "agent_xml", functionTitle: "surnombre"),
            Row("مجهول", source: "fet"),
        };

        var stats = TeacherListPredicates.ComputeStats(rows);
        Assert.Equal(new TeacherStats(Total: 4, FromMinistryFile: 2, Male: 2, Female: 1, Surplus: 2), stats);
    }

    [Fact]
    public void DistinctOptionsAreSortedAndDeduped()
    {
        var rows = new[]
        {
            Row("a", cadre: "ب", subject: "علوم"),
            Row("b", cadre: "ا", specialty: "رياضيات"),
            Row("c", cadre: "ب", subject: "علوم"),
            Row("d"),
        };

        Assert.Equal(ExpectedCadres, TeacherListPredicates.DistinctCadres(rows));
        Assert.Equal(ExpectedSubjects, TeacherListPredicates.DistinctSubjects(rows));
    }

    [Theory]
    [InlineData(0, 20, 1)] // legacy: empty set still reports page 1
    [InlineData(1, 20, 1)]
    [InlineData(20, 20, 1)]
    [InlineData(21, 20, 2)]
    [InlineData(45, 20, 3)]
    public void TotalPagesMatchesLegacyCeil(int count, int pageSize, int expected) =>
        Assert.Equal(expected, TeacherListPaging.TotalPages(count, pageSize));

    [Theory]
    [InlineData(0, 3, 1)]
    [InlineData(1, 3, 1)]
    [InlineData(5, 3, 3)]
    [InlineData(-2, 1, 1)]
    public void ClampPageStaysInRange(int page, int totalPages, int expected) =>
        Assert.Equal(expected, TeacherListPaging.ClampPage(page, totalPages));

    [Fact]
    public void SliceReturnsPageWindow()
    {
        var source = Enumerable.Range(1, 45).ToList();
        Assert.Equal(Enumerable.Range(1, 20), TeacherListPaging.Slice(source, 1, 20));
        Assert.Equal(Enumerable.Range(21, 20), TeacherListPaging.Slice(source, 2, 20));
        Assert.Equal(Enumerable.Range(41, 5), TeacherListPaging.Slice(source, 3, 20));
        Assert.Empty(TeacherListPaging.Slice(Array.Empty<int>(), 1, 20));
    }
}
