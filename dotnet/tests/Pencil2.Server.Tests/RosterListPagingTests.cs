using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class RosterListPagingTests(Pencil2ServerTestFactory factory) : IClassFixture<Pencil2ServerTestFactory>
{
    [Fact]
    public async Task RosterListKeepsPageShapeWhileFilteringInThePageStore()
    {
        string year = factory.CurrentSchoolYear;
        await using (Pencil2DbContext db = factory.CreateUnguardedDbContext())
        {
            db.Sections.Add(new Section
            {
                SectionCode = " 1AC-1 ",
                RawName = " 1AC-1 ",
                NormalizedName = "1ac-1",
                CycleCode = CycleCodes.Collegial,
                LevelCode = "1AC",
                SchoolYear = year,
            });
            db.Students.AddRange(
                new Student
                {
                    Code = "H2-DROP",
                    FullName = "منقطع خاص",
                    FamilyName = "خاص",
                    Section = " 1AC-1 ",
                    Level = "1AC",
                    SchoolName = "Test School",
                    SchoolYear = year,
                    Status = StudentStatus.Dropout,
                    RegistrationType = "new",
                    CycleCode = CycleCodes.Collegial,
                },
                new Student
                {
                    Code = "100%",
                    FullName = "Wildcard Pupil",
                    Section = Pencil2ServerTestFactory.CollegialSection,
                    Level = "1AC",
                    SchoolName = "Test School",
                    SchoolYear = year,
                    Status = StudentStatus.Active,
                    RegistrationType = "new",
                    CycleCode = CycleCodes.Collegial,
                    NormalizedFullName = LookupNormalizer.Normalize("Wildcard Pupil"),
                },
                new Student
                {
                    Code = "H2-AR",
                    FullName = "زينب الاختبار",
                    Section = Pencil2ServerTestFactory.CollegialSection,
                    Level = "1AC",
                    SchoolName = "Test School",
                    SchoolYear = year,
                    Status = StudentStatus.Active,
                    RegistrationType = "new",
                    CycleCode = CycleCodes.Collegial,
                });
            await db.SaveChangesAsync();
        }

        Pencil2HttpPilotClient client = factory.CreatePilotClient();
        await client.LoginAsync(new LoginRequest(
            Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword));
        client.SetDestination(CycleCodes.Collegial, year);

        Pencil2ApiException invalid = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.ListStudentsAsync(new StudentListRequest(year, StatusFilter: "not-a-status")));
        Assert.Equal("INVALID_STATUS_FILTER", invalid.ErrorCode);

        StudentListResponse capped = await client.ListStudentsAsync(new StudentListRequest(year, PageSize: 500));
        Assert.Equal(200, capped.PageSize);
        Assert.NotNull(capped.SectionLevels);
        Assert.Contains(capped.SectionLevels!, pair => pair.Section == "1AC-1");
        Assert.NotNull(capped.FirstLevelBySection);

        StudentListResponse past = await client.ListStudentsAsync(new StudentListRequest(year, Page: 40, PageSize: 10));
        Assert.Empty(past.Items);
        Assert.Equal(40, past.Page);
        Assert.True(past.TotalCount >= 2);
        Assert.NotNull(past.SectionLevels);

        StudentListResponse dropouts = await client.ListStudentsAsync(
            new StudentListRequest(year, StatusFilter: "DROPOUT"));
        Assert.Equal("H2-DROP", Assert.Single(dropouts.Items).Code);
        Assert.Equal("dropout", dropouts.Items[0].Status);
        Assert.Equal(" 1AC-1 ", dropouts.Items[0].Section);
        Assert.Null(dropouts.SectionLevels);
        Assert.Null(dropouts.FirstLevelBySection);

        StudentListResponse trimmed = await client.ListStudentsAsync(
            new StudentListRequest(year, Section: "1AC-1", StatusFilter: "dropout"));
        Assert.Equal("H2-DROP", Assert.Single(trimmed.Items).Code);

        StudentListResponse wildcard = await client.ListStudentsAsync(
            new StudentListRequest(year, Search: "100%"));
        Assert.Equal("100%", Assert.Single(wildcard.Items).Code);
        Assert.Null(wildcard.SectionLevels);

        StudentListResponse arabic = await client.ListStudentsAsync(
            new StudentListRequest(year, Search: "\u0632\u064A\u0646\u0628"));
        Assert.Equal("H2-AR", Assert.Single(arabic.Items).Code);

        StudentListResponse pastFiltered = await client.ListStudentsAsync(
            new StudentListRequest(year, Search: "Wildcard", Page: 5, PageSize: 10));
        Assert.Empty(pastFiltered.Items);
        Assert.Equal(5, pastFiltered.Page);
        Assert.Equal(1, pastFiltered.TotalCount);
        Assert.Null(pastFiltered.SectionLevels);
    }
}
