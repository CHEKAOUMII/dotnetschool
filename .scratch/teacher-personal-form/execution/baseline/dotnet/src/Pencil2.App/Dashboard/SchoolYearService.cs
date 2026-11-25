// M13: school-year switch. The active year scopes every query (students,
// grades, absences); switching requires a dirty-guard pass (IDirtyAware in the
// shell) and reloads the shell. Persisted in app settings by the host.
namespace Pencil2.App.Dashboard;

public sealed record SchoolYearEntry(string Year, bool IsCurrent, bool IsArchived);

public interface ISchoolYearService
{
    string ActiveYear { get; }
    IReadOnlyList<SchoolYearEntry> AvailableYears { get; }

    /// <summary>Returns false when the switch is vetoed (dirty page, unknown year).</summary>
    Task<bool> SwitchYearAsync(string year, CancellationToken ct = default);

    event EventHandler<string>? ActiveYearChanged;
}

public sealed class SchoolYearService : ISchoolYearService
{
    private readonly List<SchoolYearEntry> _years;
    private readonly Func<string, CancellationToken, Task> _persistAsync;
    private readonly Func<CancellationToken, Task<bool>> _dirtyGuardAsync;

    public SchoolYearService(
        IEnumerable<SchoolYearEntry> years,
        Func<string, CancellationToken, Task> persistAsync,
        Func<CancellationToken, Task<bool>> dirtyGuardAsync)
    {
        _years = years.ToList();
        _persistAsync = persistAsync;
        _dirtyGuardAsync = dirtyGuardAsync;
        ActiveYear = _years.FirstOrDefault(y => y.IsCurrent)?.Year
            ?? _years.FirstOrDefault()?.Year
            ?? string.Empty;
    }

    public string ActiveYear { get; private set; }
    public IReadOnlyList<SchoolYearEntry> AvailableYears => _years;
    public event EventHandler<string>? ActiveYearChanged;

    public async Task<bool> SwitchYearAsync(string year, CancellationToken ct = default)
    {
        if (string.Equals(year, ActiveYear, StringComparison.Ordinal))
        {
            return true;
        }

        if (_years.All(y => y.Year != year))
        {
            return false;
        }

        if (!await _dirtyGuardAsync(ct).ConfigureAwait(false))
        {
            return false;
        }

        await _persistAsync(year, ct).ConfigureAwait(false);
        ActiveYear = year;
        ActiveYearChanged?.Invoke(this, year);
        return true;
    }
}
