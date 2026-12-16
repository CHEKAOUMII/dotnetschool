using Pencil2.Infrastructure.ImportCenter.SchoolProfiles;

namespace Pencil2.App.DirectorLicensing;

/// <summary>
/// Seam between the director school-application form and the stage-05 local
/// file inspector. The parent integrates stage 05 by supplying an
/// implementation (the default below adapts the shipped inspector directly);
/// the form only ever sees proposed identity fields, never file content or
/// person records.
/// </summary>
public interface IDirectorSchoolIdentityFileInspector
{
    /// <summary>Reads a school-identity proposal from one local <c>.xlsx</c>/<c>.xml</c> file.</summary>
    Task<SchoolIdentityFileProposal> InspectAsync(string path, CancellationToken ct = default);
}

/// <summary>Default adapter over the stage-05 <see cref="SchoolIdentityFileInspector"/>.</summary>
public sealed class InfrastructureDirectorSchoolIdentityFileInspector(
    SchoolIdentityFileInspector? inner = null) : IDirectorSchoolIdentityFileInspector
{
    private readonly SchoolIdentityFileInspector _inner = inner ?? new SchoolIdentityFileInspector();

    public Task<SchoolIdentityFileProposal> InspectAsync(string path, CancellationToken ct = default) =>
        _inner.InspectAsync(path, ct);
}

/// <summary>Identity fields after merging a file proposal with current manual entry.</summary>
public sealed record DirectorSchoolIdentityMerged(
    string? SchoolCode,
    string? SchoolName,
    string? Academy,
    string? Directorate,
    string? Commune,
    IReadOnlyList<string> Cycles);

/// <summary>
/// Pure merge policy for the school-application form: a field the file
/// proposed unambiguously replaces the manual value; a missing or
/// conflicting field keeps whatever the director already typed (so manual
/// entry always completes the form, and a conflict is never auto-resolved).
/// Cycles are the union of the file's cycles and the manually checked ones.
/// </summary>
public static class DirectorSchoolIdentityMerger
{
    public static DirectorSchoolIdentityMerged Merge(
        SchoolIdentityFileProposal proposal,
        string? currentSchoolCode,
        string? currentSchoolName,
        string? currentAcademy,
        string? currentDirectorate,
        string? currentCommune,
        IEnumerable<string>? currentCycles)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        return new DirectorSchoolIdentityMerged(
            ResolveScalar(proposal, SchoolIdentityFields.SchoolCode, currentSchoolCode),
            ResolveScalar(proposal, SchoolIdentityFields.SchoolName, currentSchoolName),
            ResolveScalar(proposal, SchoolIdentityFields.Academy, currentAcademy),
            ResolveScalar(proposal, SchoolIdentityFields.Directorate, currentDirectorate),
            ResolveScalar(proposal, SchoolIdentityFields.Commune, currentCommune),
            MergeCycles(proposal.Cycles, currentCycles));
    }

    /// <summary>Canonical field names whose proposal is missing or conflicting (manual entry required).</summary>
    public static IReadOnlyList<string> FieldsRequiringManualEntry(SchoolIdentityFileProposal proposal)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        var fields = new List<string>();
        foreach (string field in SchoolIdentityFields.All)
        {
            if (!proposal.Provenance.TryGetValue(field, out SchoolIdentityFieldProvenance? provenance)
                || provenance.State != SchoolIdentityFieldState.Proposed)
            {
                fields.Add(field);
            }
        }

        return fields;
    }

    private static string? ResolveScalar(
        SchoolIdentityFileProposal proposal, string field, string? current)
    {
        if (proposal.Provenance.TryGetValue(field, out SchoolIdentityFieldProvenance? provenance)
            && provenance.State == SchoolIdentityFieldState.Proposed
            && !string.IsNullOrWhiteSpace(provenance.Value))
        {
            return provenance.Value.Trim();
        }

        return string.IsNullOrWhiteSpace(current) ? null : current.Trim();
    }

    private static List<string> MergeCycles(
        IEnumerable<string>? proposed, IEnumerable<string>? current)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cycles = new List<string>();
        foreach (string? cycle in (proposed ?? []).Concat(current ?? []))
        {
            string? trimmed = cycle?.Trim();
            if (!string.IsNullOrEmpty(trimmed) && seen.Add(trimmed))
            {
                cycles.Add(trimmed);
            }
        }

        return cycles;
    }
}
