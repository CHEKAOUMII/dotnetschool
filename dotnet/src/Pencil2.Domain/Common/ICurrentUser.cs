// F15: ambient user for audit attribution. Implemented by Auth (F9); tools use SystemCurrentUser.

namespace Pencil2.Domain.Common;

public interface ICurrentUser
{
    long? UserId { get; }

    string? UserName { get; }
}

/// <summary>Non-interactive user (migrations, importer dry-run, tools). Audit rows get NULL actor.</summary>
public sealed class SystemCurrentUser : ICurrentUser
{
    public static readonly SystemCurrentUser Instance = new();

    public long? UserId => null;

    public string? UserName => "system";
}
