using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Grading;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class WeeklyAbsenceEndpointsTests(Pencil2ServerTestFactory factory) : IClassFixture<Pencil2ServerTestFactory>
{
    [Fact]
    public async Task WeeklySectionKeepsDailyAndLegacyMarksInTheSelectedScope()
    {
        string year = factory.CurrentSchoolYear;
        string section = Pencil2ServerTestFactory.CollegialSection;
        string student = Pencil2ServerTestFactory.CollegialStudent1Code;
        DateOnly monday = new(2026, 12, 7);
        await using (Pencil2DbContext db = factory.CreateUnguardedDbContext())
        {
            db.AbsenceDays.AddRange(
                new AbsenceDay { StudentCode = student, AbsenceDate = monday, SchoolYear = year, CycleCode = CycleCodes.Collegial, Slots = "H1", Hours = 1, Source = "manual" },
                new AbsenceDay { StudentCode = student, AbsenceDate = monday.AddDays(7), SchoolYear = year, CycleCode = CycleCodes.Collegial, IsFullDay = true, Source = "manual" });
            db.Absences.Add(new Absence
            {
                StudentCode = student, AbsenceDate = monday.AddDays(1), SchoolYear = year,
                CycleCode = CycleCodes.Collegial, Month = "2026-12", AbsenceType = AbsenceType.Justified,
            });
            await db.SaveChangesAsync();
        }

        using HttpClient http = factory.CreateClient();
        Pencil2HttpPilotClient client = new(http);
        await client.LoginAsync(new LoginRequest(Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword));
        client.SetDestination(CycleCodes.Collegial, year);

        WeeklyAbsenceCatalogResponse catalog = await client.GetWeeklyAbsenceCatalogAsync(year);
        Assert.Contains(catalog.Sections, row => row.Section == section);
        Assert.DoesNotContain(catalog.Sections, row => row.Section == Pencil2ServerTestFactory.QualifiantSection);
        WeeklyAbsenceSectionResponse sheet = await client.GetWeeklyAbsenceSectionAsync(year, section, monday);
        Assert.Contains(sheet.Students, row => row.Code == student);
        Assert.Equal(new WeeklyDailyAbsenceMark(student, monday, AbsenceType.Unjustified, false, "H1"), Assert.Single(sheet.Days));
        Assert.Equal(new WeeklyLegacyAbsenceMark(student, monday.AddDays(1), AbsenceType.Justified), Assert.Single(sheet.LegacyMarks));
        var annual = await client.GetAnnualAbsenceRegisterAsync(year);
        Assert.Equal(student, Assert.Single(annual).StudentCode);

        WeeklyAbsenceSectionResponse otherSection = await client.GetWeeklyAbsenceSectionAsync(year, Pencil2ServerTestFactory.QualifiantSection, monday);
        Assert.Empty(otherSection.Students);
        Assert.Empty(otherSection.Days);
        Assert.Empty(otherSection.LegacyMarks);
        Pencil2ApiException wrongWeekStart = await Assert.ThrowsAsync<Pencil2ApiException>(
            () => client.GetWeeklyAbsenceSectionAsync(year, section, monday.AddDays(1)));
        Assert.Equal("INVALID_WEEKLY_ABSENCE_SCOPE", wrongWeekStart.ErrorCode);
        Pencil2ApiException wrongYear = await Assert.ThrowsAsync<Pencil2ApiException>(
            () => client.GetWeeklyAbsenceSectionAsync(factory.HistoricalSchoolYear, section, monday));
        Assert.Equal("SESSION_SCHOOL_YEAR_MISMATCH", wrongYear.ErrorCode);
        client.SetDestination(CycleCodes.Qualifiant, year);
        Assert.Empty(await client.GetAnnualAbsenceRegisterAsync(year));
    }
}
