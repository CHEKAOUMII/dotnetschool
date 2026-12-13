namespace Pencil2.Contracts;

public enum OfficeScreen
{
    DailyAbsences = 1,
    Grades = 2,
    StudentMovements = 3,
}

public sealed record OfficeWatch(OfficeScreen Screen, string? Section = null, DateOnly? Date = null,
    string? Subject = null, string? Semester = null)
{
    public const string HubPath = "/api/v1/office-realtime";
    public const string PassiveReadHeader = "X-Pencil2-Passive-Read";
}
