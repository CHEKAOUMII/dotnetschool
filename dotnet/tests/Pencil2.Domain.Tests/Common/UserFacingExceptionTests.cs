using Pencil2.Domain.Absences;
using Pencil2.Domain.Common;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.Domain.Tests.Common;

public sealed class UserFacingExceptionTests
{
    private sealed class TestUserFacingException : UserFacingException
    {
        public TestUserFacingException(string message) : base(message) { }
        public TestUserFacingException(string message, Exception? inner) : base(message, inner) { }
    }

    [Fact]
    public void UserFacingExceptionBaseProperties()
    {
        var inner = new InvalidOperationException("inner");
        var ex1 = new TestUserFacingException("user-friendly message");
        Assert.Equal("user-friendly message", ex1.Message);
        Assert.Null(ex1.InnerException);
        Assert.Null(ex1.Code);

        var ex2 = new TestUserFacingException("with inner", inner);
        Assert.Equal("with inner", ex2.Message);
        Assert.Same(inner, ex2.InnerException);
        Assert.Null(ex2.Code);
    }

    [Fact]
    public void BusinessRuleExceptionInheritanceAndProperties()
    {
        var inner = new InvalidOperationException("inner error");
        var ex1 = new BusinessRuleException("rule failed");
        Assert.True(ex1 is UserFacingException);
        Assert.Equal("rule failed", ex1.Message);
        Assert.Null(ex1.Code);
        Assert.Null(ex1.InnerException);

        var ex2 = new BusinessRuleException("rule failed", "RULE_CODE", inner);
        Assert.True(ex2 is UserFacingException);
        Assert.Equal("rule failed", ex2.Message);
        Assert.Equal("RULE_CODE", ex2.Code);
        Assert.Same(inner, ex2.InnerException);
    }

    [Fact]
    public void StudentValidationExceptionInheritsUserFacingException()
    {
        var ex1 = new StudentValidationException("invalid student");
        Assert.True(ex1 is UserFacingException);
        Assert.Equal("invalid student", ex1.Message);
        Assert.Null(ex1.Code);

        var ex2 = new StudentValidationException("invalid code", "INVALID_CODE");
        Assert.True(ex2 is UserFacingException);
        Assert.Equal("invalid code", ex2.Message);
        Assert.Equal("INVALID_CODE", ex2.Code);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("   ", true)]
    [InlineData("1", true)]
    [InlineData("12", true)]
    [InlineData("سنوي", true)]
    [InlineData("annuel", true)]
    [InlineData("ANNUAL", true)]
    [InlineData("2024-01", true)]
    [InlineData("2024-12", true)]
    [InlineData("0", false)]
    [InlineData("13", false)]
    [InlineData("2024-00", false)]
    [InlineData("2024-13", false)]
    [InlineData("invalid", false)]
    public void AbsenceMonthIsValid(string? month, bool expected)
    {
        Assert.Equal(expected, AbsenceMonth.IsValid(month));
    }
}
