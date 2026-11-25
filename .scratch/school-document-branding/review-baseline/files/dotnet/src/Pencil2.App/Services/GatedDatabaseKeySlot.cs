// D-RF8: the SQLCipher rekey inside a password-slot promotion must not race
// concurrent readers. The promote (pre-rotation backup + rekey + provision)
// runs on the exclusive side of the database gate; the gated backup it takes
// re-enters the already-held exclusive side inline.
using Pencil2.Application.SettingsMin;

namespace Pencil2.App.Services;

public sealed class GatedDatabaseKeySlot(
    IDatabaseKeyPasswordSlot inner,
    DatabaseLifecycle lifecycle) : IDatabaseKeyPasswordSlot
{
    private readonly IDatabaseKeyPasswordSlot _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    private readonly DatabaseLifecycle _lifecycle = lifecycle ?? throw new ArgumentNullException(nameof(lifecycle));

    public Task<long> GetOwnerUserIdAsync(CancellationToken ct = default) =>
        _inner.GetOwnerUserIdAsync(ct);

    public Task<bool> StagePasswordAsync(long userId, string newPassword, CancellationToken ct = default) =>
        _inner.StagePasswordAsync(userId, newPassword, ct);

    public Task<bool> PromoteStagedPasswordAsync(long userId, CancellationToken ct = default) =>
        _lifecycle.RunExclusiveAsync(ct => _inner.PromoteStagedPasswordAsync(userId, ct), ct);
}
