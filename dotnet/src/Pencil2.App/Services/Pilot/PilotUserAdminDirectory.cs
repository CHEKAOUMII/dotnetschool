using Pencil2.Application.SettingsMin;
using Pencil2.Contracts;

namespace Pencil2.App.Services.Pilot;

internal sealed class PilotUserAdminDirectory(
    PilotSessionState session,
    PilotIdempotentOperationRunner operations) : IUserAdminOperations
{
    public Task<IReadOnlyList<UserAdminDto>> ListAsync(CancellationToken ct = default) =>
        session.ExecuteAsync(session.CaptureScope(), (client, token) => client.GetUserDirectoryAsync(token), ct);

    public async Task<long> CreateAsync(CreateUserRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        PilotSessionState.RequestScope scope = session.CaptureScope();
        AdminCreateUserResponse created = await operations.ExecuteAsync(
            "admin.users.create",
            scope.CycleCode ?? string.Empty,
            scope.SchoolYear ?? string.Empty,
            new { request.Name, request.Email, request.Role, request.CycleAccess },
            (operationId, token) => session.ExecuteAsync(
                scope, (client, innerCt) => client.CreateUserAsync(request, operationId, innerCt), token),
            ct).ConfigureAwait(false);
        return created.Id;
    }

    public Task SetRoleAsync(long id, string role, CancellationToken ct = default)
    {
        PilotSessionState.RequestScope scope = session.CaptureScope();
        return operations.ExecuteAsync(
            "admin.users.role",
            scope.CycleCode ?? string.Empty,
            scope.SchoolYear ?? string.Empty,
            new { id, role },
            (operationId, token) => session.ExecuteAsync(
                scope, (client, innerCt) => client.SetUserRoleAsync(id, role, operationId, innerCt), token),
            ct);
    }

    public Task SetDisabledAsync(long id, bool disabled, CancellationToken ct = default)
    {
        PilotSessionState.RequestScope scope = session.CaptureScope();
        return operations.ExecuteAsync(
            "admin.users.disabled",
            scope.CycleCode ?? string.Empty,
            scope.SchoolYear ?? string.Empty,
            new { id, disabled },
            (operationId, token) => session.ExecuteAsync(
                scope, (client, innerCt) => client.SetUserDisabledAsync(id, disabled, operationId, innerCt), token),
            ct);
    }

    public Task SetCycleAccessAsync(long id, IReadOnlyList<string> cycleCodes, CancellationToken ct = default)
    {
        PilotSessionState.RequestScope scope = session.CaptureScope();
        return operations.ExecuteAsync(
            "admin.users.cycles",
            scope.CycleCode ?? string.Empty,
            scope.SchoolYear ?? string.Empty,
            new { id, cycleCodes },
            (operationId, token) => session.ExecuteAsync(
                scope, (client, innerCt) => client.SetUserCycleAccessAsync(id, cycleCodes, operationId, innerCt), token),
            ct);
    }

    public Task<PasswordResetResult> ResetPasswordAsync(long id, string newPassword, CancellationToken ct = default)
    {
        PilotSessionState.RequestScope scope = session.CaptureScope();
        return operations.ExecuteAsync(
            "admin.users.reset-password",
            scope.CycleCode ?? string.Empty,
            scope.SchoolYear ?? string.Empty,
            new { id },
            (operationId, token) => session.ExecuteAsync(
                scope, (client, innerCt) => client.ResetUserPasswordAsync(id, newPassword, operationId, innerCt), token),
            ct);
    }
}
