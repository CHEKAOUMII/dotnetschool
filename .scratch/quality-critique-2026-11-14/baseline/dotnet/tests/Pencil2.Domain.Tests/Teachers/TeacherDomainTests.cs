using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;
using Xunit;

namespace Pencil2.Domain.Tests.Teachers;

public sealed class TeacherDomainTests
{
    [Theory]
    [InlineData("Alami", "Ahmed", "Alami Ahmed")]
    [InlineData("Benali", "", "Benali ")]
    [InlineData("", "Fatima", " Fatima")]
    [InlineData("", "", " ")]
    public void InspectorFullNameComputesLastNameAndFirstName(string lastName, string firstName, string expectedFullName)
    {
        var inspector = new Inspector
        {
            LastName = lastName,
            FirstName = firstName,
        };

        Assert.Equal(expectedFullName, inspector.FullName);
    }

    [Fact]
    public void InspectorDefaultPropertiesMatchAuthoritativeDefaults()
    {
        var inspector = new Inspector();

        Assert.Equal("نشط", inspector.Status);
        Assert.Equal(string.Empty, inspector.Specialty);
        Assert.Equal(string.Empty, inspector.LastName);
        Assert.Equal(string.Empty, inspector.FirstName);
        Assert.Equal(string.Empty, inspector.SchoolYear);
    }

    [Fact]
    public void AffiliationErrorsConstantsAndLimitMatchSpec()
    {
        Assert.Equal(500, AffiliationErrors.ManualNoteMaxLength);
        Assert.Equal("UNKNOWN_CYCLE", AffiliationErrors.UnknownCycle);
        Assert.Equal("CYCLE_NOT_IN_INSTITUTION", AffiliationErrors.CycleNotInInstitution);
        Assert.Equal("TEACHER_NOT_FOUND", AffiliationErrors.TeacherNotFound);
        Assert.Equal("SCHOOL_YEAR_MISMATCH", AffiliationErrors.SchoolYearMismatch);
        Assert.Equal("AFFILIATION_NOT_FOUND", AffiliationErrors.AffiliationNotFound);
        Assert.Equal("AFFILIATION_NOT_MANUAL", AffiliationErrors.AffiliationNotManual);
    }

    [Fact]
    public void TeacherEnumsAndClassificationTypesPreserveValues()
    {
        Assert.Equal(0, (int)AffiliationSource.Ministry);
        Assert.Equal(1, (int)AffiliationSource.Manual);

        Assert.Equal(0, (int)TeacherScopeType.TeachingAssignment);
        Assert.Equal(1, (int)TeacherScopeType.InstitutionWide);

        var classification = new MinistryFunctionClassification(
            ScopeType: TeacherScopeType.TeachingAssignment,
            NeedsReview: true);

        Assert.Equal(TeacherScopeType.TeachingAssignment, classification.ScopeType);
        Assert.True(classification.NeedsReview);
    }

    [Fact]
    public void TeacherDefaultsMatchDomainInvariants()
    {
        var teacher = new Teacher();

        Assert.True(teacher.Active);
        Assert.False(teacher.IsSurplus);
        Assert.False(teacher.IsAssigned);
        Assert.Equal(string.Empty, teacher.FullName);
        Assert.Equal(string.Empty, teacher.SchoolYear);
    }

    [Fact]
    public void TeacherCycleAffiliationDefaultsMatchDomainInvariants()
    {
        var affiliation = new TeacherCycleAffiliation();

        Assert.True(affiliation.IsActive);
        Assert.Equal(string.Empty, affiliation.SchoolYear);
        Assert.Equal(string.Empty, affiliation.CycleCode);
    }

    [Fact]
    public void StaffAttendanceRecordDefaultsToAbsenceAndFullDay()
    {
        var record = new StaffAttendanceRecord();

        Assert.Equal(AttendanceType.Absence, record.Type);
        Assert.Equal(AbsencePeriod.FullDay, record.AbsencePeriod);
        Assert.Null(record.ArrivalTime);
        Assert.Null(record.LateDuration);
    }

    [Fact]
    public void CompensationSessionDefaultsMatchDomainInvariants()
    {
        var session = new CompensationSession();

        Assert.False(session.Compensated);
        Assert.Null(session.CompensatedDate);
        Assert.Equal(string.Empty, session.TeacherName);
        Assert.Equal(string.Empty, session.Section);
        Assert.Equal(string.Empty, session.PeriodSlot);
    }

    [Fact]
    public void SupportSessionDefaultsToFullAttendanceStatus()
    {
        var session = new SupportSession();

        Assert.Equal("full", session.AttendanceStatus);
        Assert.Equal(string.Empty, session.Subject);
        Assert.Equal(string.Empty, session.Section);
    }

    [Fact]
    public void SystemTagDefaultsToGeneralEntityType()
    {
        var tag = new SystemTag();

        Assert.Equal("general", tag.EntityType);
        Assert.Equal(string.Empty, tag.EntityName);
        Assert.Equal(string.Empty, tag.TagKey);
        Assert.Equal(string.Empty, tag.TagLabel);
    }

    [Fact]
    public void TimetableDataRowDefaultsToRevisionOneAndGeneratesValidGuid()
    {
        var row = new TimetableDataRow();

        Assert.Equal(1, row.Revision);
        Assert.False(string.IsNullOrWhiteSpace(row.GenerationId));
        Assert.True(Guid.TryParse(row.GenerationId, out _));
    }
}
