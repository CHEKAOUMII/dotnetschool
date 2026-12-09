namespace Pencil2.Application.Students;

public sealed record StudentAccessScope(string SchoolYear, string Level, string Section);

public sealed class StudentAccessEntry(
    StudentAccessScope scope, string code, string name, string birthDate, string gender,
    string username, string password, string familyName = "", string givenName = "")
{
    public StudentAccessScope Scope { get; } = scope;
    public string Code { get; } = code;
    public string Name { get; } = name;
    public string FamilyName { get; } = familyName;
    public string GivenName { get; } = givenName;
    public string BirthDate { get; } = birthDate;
    public string Gender { get; } = gender;
    public string Username { get; } = username;
    public string Password { get; } = password;
}

public interface IStudentAccessWorkbook
{
    Task<IReadOnlyList<StudentAccessEntry>> ReadAsync(string path, CancellationToken ct = default);
}
