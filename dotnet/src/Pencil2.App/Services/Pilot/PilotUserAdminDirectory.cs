using Pencil2.Application.SettingsMin;

namespace Pencil2.App.Services.Pilot;

internal sealed class PilotUserAdminDirectory(PilotSessionState session) : IUserAdminDirectory
{
    public Task<IReadOnlyList<UserAdminDto>> ListAsync(CancellationToken ct = default) =>
        session.ExecuteAsync(session.CaptureScope(), (client, token) => client.GetUserDirectoryAsync(token), ct);
}
