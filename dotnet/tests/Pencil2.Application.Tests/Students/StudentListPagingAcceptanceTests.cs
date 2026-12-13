// Phase 2 (docs/page-data-loading-plan.md) acceptance tests at the stable
// StudentListQueryService entry point. These pin the end-to-end roster
// behaviors the bounded first-25 load must preserve: filtering applies to the
// whole scoped roster before paging, Arabic sorting is deterministic across
// pages (including ties), and complete sets (ListAllAsync) are exact.
// They deliberately use only the pre-existing service/filter APIs so they
// hold before and after the production paging seam changes.

using System.Reflection;
using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Pencil2.Application.Tests.Auth;
using Pencil2.Domain.Profile;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.Application.Tests.Students;

public sealed class StudentListPagingAcceptanceTests
{
    private const string Year = "2025/2026";
    private const string Cycle = "C";
    private static readonly StubActorProvider Actor =
        new(new ActorContext(7, Cycle, new HashSet<string> { Roles.Directeur }));

    private static Student Row(int id, string code, string name, string section = "S1", string level = "الأولى") => new()
    {
        Id = id,
        Code = code,
        FullName = name,
        Gender = "m",
        Section = section,
        Level = level,
        SchoolYear = Year,
        CycleCode = Cycle,
        Status = StudentStatus.Active,
    };

    private static StudentListQueryService ServiceFor(IReadOnlyList<Student> scopedRows, out RosterProxy proxy)
    {
        var created = DispatchProxy.Create<IStudentRepository, RosterProxy>();
        proxy = (RosterProxy)created;
        proxy.Rows = scopedRows;
        return new StudentListQueryService(created, Actor);
    }

    [Fact]
    public async Task QueryAsyncFindsStudentBeyondTheFirst25Rows()
    {
        // 60 students; the only match for the search text sits at position 47,
        // far beyond the first page of the unfiltered roster. If filtering
        // were applied after taking 25 rows, this student would be lost.
        List<Student> rows = Enumerable.Range(1, 60)
            .Select(i => Row(i, $"M{i:D3}", i == 47 ? "هدف بعيد المنال" : $"طالب عادي {i:D3}"))
            .ToList();
        StudentListQueryService service = ServiceFor(rows, out RosterProxy proxy);

        PagedResult<StudentDto> unfiltered = await service.QueryAsync(
            new StudentListFilter(Page: 1, PageSize: 25), Year);
        Assert.Equal(25, unfiltered.Rows.Count);
        Assert.DoesNotContain(unfiltered.Rows, r => r.Code == "M047");

        PagedResult<StudentDto> found = await service.QueryAsync(
            new StudentListFilter(Text: "بعيد المنال", Page: 1, PageSize: 25), Year);
        Assert.Equal(1, found.Total);
        Assert.Equal("M047", Assert.Single(found.Rows).Code);
        Assert.Equal(Year, proxy.LastYear);
        Assert.Equal(Cycle, proxy.LastCycle);
    }

    [Fact]
    public async Task QueryAsyncTiedNamesPartitionAcross25RowPagesWithoutDuplicatesOrLoss()
    {
        // Every row shares the same FullName, so the sort key ties for all
        // 60 rows. Paging with size 25 must still partition the roster:
        // stable order, no duplicates, no losses, last page short.
        List<Student> rows = Enumerable.Range(1, 60)
            .Select(i => Row(i, $"M{i:D3}", "بدر"))
            .ToList();
        StudentListQueryService service = ServiceFor(rows, out _);

        var collected = new List<string>();
        for (int page = 1; page <= 3; page++)
        {
            PagedResult<StudentDto> paged = await service.QueryAsync(
                new StudentListFilter(SortColumn: StudentListSortColumns.FullName, Page: page, PageSize: 25),
                Year);
            Assert.Equal(60, paged.Total);
            Assert.Equal(3, paged.TotalPages);
            Assert.Equal(page < 3 ? 25 : 10, paged.Rows.Count);
            collected.AddRange(paged.Rows.Select(r => r.Code));
        }

        Assert.Equal(rows.Select(r => r.Code), collected);
        Assert.Equal(60, collected.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task QueryAsyncArabicPagedOrderMatchesTheCompleteSortedSet()
    {
        // Distinct Arabic names in a fixed shuffled order. Concatenating the
        // 25-row pages must reproduce the complete sorted set exactly — the
        // invariant a DB-paged implementation must not break by paging
        // before sorting (or by a non-deterministic tie-break).
        string[] names =
        [
            "كريم", "أحمد", "يوسف", "بدر", "سارة", "خديجة", "عمر", "فاطمة",
            "إبراهيم", "مريم", "حسن", "ليلى", "طارق", "نور", "سلمى", "رشيد",
            "آمنة", "هبة", "آدم", "أيوب", "زكرياء", "شيماء", "حمزة", "عثمان",
            "نهيلة", "وليد", "إيمان", "أنس", "أسماء", "ياسين",
        ];
        List<Student> rows = names
            .Select((name, i) => Row(i + 1, $"M{i + 1:D3}", name))
            .ToList();
        StudentListQueryService service = ServiceFor(rows, out _);
        var filter = new StudentListFilter(SortColumn: StudentListSortColumns.FullName, PageSize: 25);

        IReadOnlyList<StudentDto> complete = await service.ListAllAsync(filter, Year);
        Assert.Equal(names.Length, complete.Count);

        var paged = new List<string>();
        for (int page = 1; page <= complete.Count / 25 + 1; page++)
        {
            PagedResult<StudentDto> result = await service.QueryAsync(
                filter with { Page = page }, Year);
            Assert.True(result.Rows.Count <= 25);
            paged.AddRange(result.Rows.Select(r => r.Code));
        }

        Assert.Equal(complete.Select(r => r.Code), paged);
        Assert.Equal(paged.Count, paged.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task QueryAsyncCancelledTokenStopsTheRosterRead()
    {
        StudentListQueryService service = ServiceFor([Row(1, "M1", "أحمد")], out _);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.QueryAsync(new StudentListFilter(), Year, cts.Token));
    }

    [Theory]
    // (final risk, compulsory status, filter, expected match)
    [InlineData("Risk", "WithinCompulsoryAge", "risk", true)]
    [InlineData("Risk", "WithinCompulsoryAge", "critical", false)]
    [InlineData("Risk", "PastCompulsoryAge", "risk", true)]
    [InlineData("Risk", "PastCompulsoryAge", "within_compulsory_at_risk", false)]
    [InlineData("Critical", "WithinCompulsoryAge", "critical", true)]
    [InlineData("Critical", "WithinCompulsoryAge", "risk", false)]
    [InlineData("Critical", "WithinCompulsoryAge", "risk_or_critical", true)]
    [InlineData("Critical", "PastCompulsoryAge", "within_compulsory_at_risk", false)]
    [InlineData("Normal", "WithinCompulsoryAge", "risk_or_critical", false)]
    [InlineData("Normal", "WithinCompulsoryAge", "within_compulsory_at_risk", false)]
    [InlineData("None", "Unknown", "risk_or_critical", false)]
    [InlineData("None", "Unknown", "", true)]
    [InlineData("Risk", "WithinCompulsoryAge", "unknown-filter", true)]
    public void AgeRiskFilterMatchesOnlyTheRequestedRiskSemantics(
        string finalRisk, string compulsory, string filter, bool expected)
    {
        var evaluation = new StudentAgeEvaluation(
            "1AC", 15, true, 12, 3,
            Enum.Parse<CompulsorySchoolingStatus>(compulsory),
            true, 0, 0,
            finalRisk == "None" ? null : Enum.Parse<RiskLevel>(finalRisk),
            finalRisk == "None" ? null : Enum.Parse<RiskLevel>(finalRisk),
            finalRisk == "None" ? null : Enum.Parse<RiskLevel>(finalRisk),
            string.Empty);

        Assert.Equal(expected, StudentAgeRiskFilter.Matches(evaluation, filter));
    }

    /// <summary>
    /// Scoped roster double: honours the (year, cycle) the service passes and
    /// throws on a cancelled token, like a real repository read.
    /// </summary>
    public class RosterProxy : DispatchProxy
    {
        public IReadOnlyList<Student> Rows { get; set; } = [];
        public string? LastYear { get; private set; }
        public string? LastCycle { get; private set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IStudentRepository.ListByYearAsync))
            {
                LastYear = (string)args![0]!;
                LastCycle = (string)args[1]!;
                if (args[2] is CancellationToken ct)
                {
                    ct.ThrowIfCancellationRequested();
                }

                return Task.FromResult<IReadOnlyList<Student>>(
                    Rows.Where(r => r.SchoolYear == LastYear && r.CycleCode == LastCycle).ToList());
            }

            throw new NotSupportedException(targetMethod?.Name);
        }
    }
}
