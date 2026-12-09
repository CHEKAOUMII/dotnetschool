using Pencil2.Domain.Teachers;

namespace Pencil2.Application.Teachers;

/// <summary>Baseline Ministry function codes and Arabic titles for teacher entry.</summary>
public static class TeacherFunctionCatalog
{
    public static IReadOnlyList<(string Code, string Title)> Defaults { get; } =
    [
        ("E001", "مدرس"),
        ("E002", "مدرس (فائض)"),
        ("E003", "إدارة"),
    ];

    public static string? GetDefaultTitle(string? functionCode)
    {
        if (string.IsNullOrWhiteSpace(functionCode))
        {
            return null;
        }

        string code = functionCode.Trim();
        foreach ((string defaultCode, string title) in Defaults)
        {
            if (string.Equals(defaultCode, code, StringComparison.OrdinalIgnoreCase))
            {
                return title;
            }
        }

        return null;
    }

    public static string? ResolveTitle(string? functionCode, IEnumerable<Teacher> roster)
    {
        if (string.IsNullOrWhiteSpace(functionCode))
        {
            return null;
        }

        return GetDefaultTitle(functionCode) ?? roster
            .Where(teacher => teacher.DeletedAt is null
                && !HasCodeChanged(teacher.FunctionCode, functionCode)
                && !string.IsNullOrWhiteSpace(teacher.FunctionTitle))
            .MinBy(teacher => teacher.Id)?.FunctionTitle?.Trim();
    }

    public static bool HasCodeChanged(string? previousCode, string? nextCode) =>
        !string.Equals(previousCode?.Trim() ?? string.Empty, nextCode?.Trim() ?? string.Empty,
            StringComparison.OrdinalIgnoreCase);
}
