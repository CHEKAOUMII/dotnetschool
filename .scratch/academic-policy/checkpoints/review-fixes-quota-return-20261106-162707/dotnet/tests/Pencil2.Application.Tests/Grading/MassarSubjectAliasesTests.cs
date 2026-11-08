using Pencil2.Application.Grading;
using Xunit;

namespace Pencil2.Application.Tests.Grading;

public sealed class MassarSubjectAliasesTests
{
    [Theory]
    [InlineData("MATHEMATIQUES", "MATH")]
    [InlineData("  maths  ", "MATH")]
    [InlineData("PHYSIQUE-CHIMIE", "PHYSICS_CHEMISTRY")]
    [InlineData("SVT", "EARTH_SCIENCES")]
    [InlineData("LANGUE ANGLAISE", "ENGLISH")]
    [InlineData("FRANÇAIS", "FRENCH")]
    [InlineData("EDUCATION ISLAMIQUE", "ISLAMIC_EDUCATION")]
    [InlineData("EPS", "PHYSICAL_EDUCATION")]
    [InlineData("HISTOIRE-GEOGRAPHIE", "HISTORY_GEOGRAPHY")]
    [InlineData("INFORMATIQUE DE GESTION", "MANAGEMENT_COMPUTER_SCIENCE")]
    [InlineData("ECO. GENERALE ET STATISTIQUES", "ECONOMICS_STATS")]
    [InlineData("COMPTA ET MATHS FINANCIERES", "ACCOUNTING_FINANCE")]
    [InlineData("SCIENCES DE L'INGENIEUR", "ENGINEERING_SCIENCES")]
    [InlineData("الرياضيات", "MATH")]
    public void ResolvesAliasesAndCanonicalLabels(string raw, string expected)
    {
        Assert.Equal(expected, MassarSubjectAliases.ResolveCode(raw));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("مادة غير معروفة")]
    [InlineData("UNKNOWN SUBJECT")]
    public void UnknownAliasesStayUnresolved(string? raw)
    {
        Assert.Null(MassarSubjectAliases.ResolveCode(raw));
    }
}
