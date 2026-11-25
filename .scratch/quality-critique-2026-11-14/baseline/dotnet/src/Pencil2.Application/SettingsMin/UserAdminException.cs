using Pencil2.Domain.Common;

namespace Pencil2.Application.SettingsMin;

/// <summary>User administration failure with a stable machine code.</summary>
public sealed class UserAdminException : UserFacingException
{
    public const string UserNotFoundCode = "USER_NOT_FOUND";

    public UserAdminException(string code, string message)
        : base(message) => Code = code;

    public override string? Code { get; }
}
