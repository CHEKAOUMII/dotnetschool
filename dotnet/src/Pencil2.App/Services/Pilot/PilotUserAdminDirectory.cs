using Pencil2.Application.SettingsMin;
using Pencil2.Contracts;

namespace Pencil2.App.Services.Pilot;

internal sealed class PilotUserAdminDirectory(
    PilotSessionState session,
    PilotIdempotentOperationRunner operations) : IUserAdminOperations
{
    public Task<IReadOnlyList<UserAdminDto>> ListAsync(CancellationToken ct = default) =>
        session.ExecuteAsync(session.CaptureScope(), (client, token) => client.GetUserDirectoryAsync(token), ct);

    public Task<UserAdminDto?> GetByIdAsync(long id, CancellationToken ct = default) =>
        session.ExecuteAsync(session.CaptureScope(), (client, token) => client.GetUserByIdAsync(id, token), ct);

    public async Task<long> CreateAsync(CreateUserRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        PilotSessionState.RequestScope scope = session.CaptureScope();
        AdminCreateUserResponse created = await operations.ExecuteAsync(
            "admin.users.create",
            scope.CycleCode ?? string.Empty,
            scope.SchoolYear ?? string.Empty,
            // Never fingerprint the temporary password into the pending operation.
            new { request.FullName, request.Name, request.Email, request.Role },
            (operationId, token) => session.ExecuteAsync(
                scope, (client, innerCt) => client.CreateUserAsync(request, operationId, innerCt), token),
            ct).ConfigureAwait(false);
        return created.Id;
    }

    public Task<UserAdminDto> UpdateProfileAsync(
        long id, UpdateUserProfileRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        PilotSessionState.RequestScope scope = session.CaptureScope();
        return operations.ExecuteAsync(
            "admin.users.profile",
            scope.CycleCode ?? string.Empty,
            scope.SchoolYear ?? string.Empty,
            new { id, request.FullName, request.Name, request.Email, request.ExpectedRevision },
            (operationId, token) => session.ExecuteAsync(
                scope, (client, innerCt) => client.UpdateUserProfileAsync(id, request, operationId, innerCt), token),
            ct);
    }

    public Task<UserAdminDto> SetRoleAsync(
        long id, ChangeUserRoleRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        PilotSessionState.RequestScope scope = session.CaptureScope();
        return operations.ExecuteAsync(
            "admin.users.role",
            scope.CycleCode ?? string.Empty,
            scope.SchoolYear ?? string.Empty,
            new { id, request.Role, request.ExpectedRevision },
            (operationId, token) => session.ExecuteAsync(
                scope, (client, innerCt) => client.SetUserRoleAsync(id, request, operationId, innerCt), token),
            ct);
    }

    public Task<UserAdminDto> SetDisabledAsync(
        long id, SetUserDisabledRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        PilotSessionState.RequestScope scope = session.CaptureScope();
        return operations.ExecuteAsync(
            "admin.users.disabled",
            scope.CycleCode ?? string.Empty,
            scope.SchoolYear ?? string.Empty,
            new { id, request.Disabled, request.ExpectedRevision, request.Role },
            (operationId, token) => session.ExecuteAsync(
                scope, (client, innerCt) => client.SetUserDisabledAsync(id, request, operationId, innerCt), token),
            ct);
    }

    public Task<PasswordResetResult> ResetPasswordAsync(
        long id, ResetUserPasswordRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        PilotSessionState.RequestScope scope = session.CaptureScope();
        return operations.ExecuteAsync(
            "admin.users.reset-password",
            scope.CycleCode ?? string.Empty,
            scope.SchoolYear ?? string.Empty,
            // Never fingerprint the new temporary password into the pending operation.
            new { id, request.ExpectedRevision },
            (operationId, token) => session.ExecuteAsync(
                scope, (client, innerCt) => client.ResetUserPasswordAsync(id, request, operationId, innerCt), token),
            ct);
    }

    public async Task RevokeSessionsAsync(long id, CancellationToken ct = default)
    {
        PilotSessionState.RequestScope scope = session.CaptureScope();
        _ = await operations.ExecuteAsync(
            "admin.users.revoke-sessions",
            scope.CycleCode ?? string.Empty,
            scope.SchoolYear ?? string.Empty,
            new { id },
            (operationId, token) => session.ExecuteAsync(
                scope, (client, innerCt) => client.RevokeUserSessionsAsync(id, operationId, innerCt), token),
            ct).ConfigureAwait(false);
    }

    public Task<UserAccountHistoryPage> GetHistoryAsync(
        long id, int page = 1, int pageSize = UserAdminService.DefaultHistoryPageSize, CancellationToken ct = default) =>
        session.ExecuteAsync(
            session.CaptureScope(),
            (client, token) => client.GetUserHistoryAsync(id, page, pageSize, token),
            ct);
}
