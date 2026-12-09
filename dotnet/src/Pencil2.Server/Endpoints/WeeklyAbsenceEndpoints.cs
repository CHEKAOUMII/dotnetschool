using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Absences;
using Pencil2.Application.Students;
using Pencil2.Contracts;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Security;

namespace Pencil2.Server.Endpoints;

internal static class WeeklyAbsenceEndpoints
{
    public const string PageId = "absence-weekly";
    public const string AnnualPageId = "absence-students";

    public static void MapWeeklyAbsenceEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/v1/absences/weekly");
        group.MapGet("/catalog", CatalogAsync);
        group.MapGet("/section", SectionAsync);
        app.MapGet("/api/v1/absences/students/register", AnnualRegisterAsync);
    }

    private static async Task<IResult> AnnualRegisterAsync(string schoolYear, ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory, AbsenceService absences, CancellationToken ct)
    {
        ServerRequestContext context = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor, dbFactory, schoolYear, AnnualPageId, ct).ConfigureAwait(false);
        return Results.Ok(await absences.ListByYearAsync(context.SelectedSchoolYear!, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> CatalogAsync(string schoolYear, ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory, IStudentRepository students, CancellationToken ct)
    {
        ServerRequestContext context = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor, dbFactory, schoolYear, PageId, ct).ConfigureAwait(false);
        string cycle = context.ActiveCycleCode!;
        string year = context.SelectedSchoolYear!;
        var catalog = await students.ListSectionLevelsAsync(year, cycle, ct).ConfigureAwait(false);
        return Results.Ok(new WeeklyAbsenceCatalogResponse(year, cycle,
            catalog.Select(row => new WeeklyAbsenceSectionOption(row.Section, row.Level)).ToArray()));
    }

    private static async Task<IResult> SectionAsync(string schoolYear, string section, DateOnly weekStart,
        ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> dbFactory,
        IStudentRepository students, IAbsenceRepository absences, CancellationToken ct)
    {
        ServerRequestContext context = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor, dbFactory, schoolYear, PageId, ct).ConfigureAwait(false);
        string cycle = context.ActiveCycleCode!;
        string year = context.SelectedSchoolYear!;
        section = section.Trim();
        if (section.Length == 0 || weekStart.DayOfWeek != DayOfWeek.Monday || weekStart.DayNumber > DateOnly.MaxValue.DayNumber - 5)
        {
            throw new BusinessRuleException("حدد قسماً وتاريخ بداية الأسبوع يوم الاثنين.", "INVALID_WEEKLY_ABSENCE_SCOPE");
        }

        DateOnly weekEnd = weekStart.AddDays(5);
        var roster = await students.SearchAsync(year, cycle, string.Empty, section, string.Empty, ct).ConfigureAwait(false);
        WeeklyAbsenceStudent[] names = roster.Select(student => new WeeklyAbsenceStudent(student.Code, student.FullName)).ToArray();
        if (names.Length == 0)
        {
            return Results.Ok(new WeeklyAbsenceSectionResponse(year, cycle, section, weekStart, [], [], []));
        }

        var days = await absences.ListDaysInRangeAsync(year, cycle, section, weekStart, weekEnd, ct).ConfigureAwait(false);
        var legacy = await absences.GetBySectionAsync(section, year, cycle, ct).ConfigureAwait(false);
        HashSet<string> codes = names.Select(student => student.Code).ToHashSet(StringComparer.Ordinal);
        WeeklyLegacyAbsenceMark[] marks = legacy
            .Where(row => row.AbsenceDate >= weekStart && row.AbsenceDate <= weekEnd && codes.Contains(row.StudentCode))
            .Select(row => new WeeklyLegacyAbsenceMark(row.StudentCode, row.AbsenceDate!.Value, row.AbsenceType)).ToArray();
        WeeklyDailyAbsenceMark[] dailyMarks = days.Where(day => codes.Contains(day.StudentCode))
            .Select(day => new WeeklyDailyAbsenceMark(day.StudentCode, day.AbsenceDate, day.AbsenceType, day.IsFullDay, day.Slots)).ToArray();
        return Results.Ok(new WeeklyAbsenceSectionResponse(year, cycle, section, weekStart, names, dailyMarks, marks));
    }
}
