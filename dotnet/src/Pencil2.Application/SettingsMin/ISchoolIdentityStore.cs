namespace Pencil2.Application.SettingsMin;

/// <summary>Key/value persistence for the school_identity table.</summary>
public interface ISchoolIdentityStore
{
    Task<SchoolIdentity> GetAsync(CancellationToken ct = default);
    Task SaveAsync(SchoolIdentity identity, CancellationToken ct = default);
}
