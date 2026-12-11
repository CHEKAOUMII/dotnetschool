// M5 students-list — filter persistence (ports localStorage 'sl_filters').
// JSON file under %LocalAppData%/Pencil2. Q11 (settings table vs local file) is
// still open — the interface keeps the choice replaceable by the shell slice.

using System.Text.Json;

namespace Pencil2.App.Students;

public sealed record StudentListFilterState(
    string Query = "",
    string Level = "",
    string Class = "",
    string Gender = "",
    string AgeRisk = "",
    string? CanonicalLevel = null);

public interface IStudentListFilterStore
{
    StudentListFilterState Load();
    void Save(StudentListFilterState state);
}

/// <summary>Best-effort JSON persistence; corrupt/missing files load as empty.</summary>
public sealed class JsonStudentListFilterStore : IStudentListFilterStore
{
    private readonly string _path;

    public JsonStudentListFilterStore(string? path = null) =>
        _path = path ?? DefaultPath();

    public static string DefaultPath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Pencil2",
        "students-list-filters.json");

    public StudentListFilterState Load()
    {
        try
        {
            if (!File.Exists(_path))
            {
                return new StudentListFilterState();
            }

            StudentListFilterState? state = JsonSerializer.Deserialize<StudentListFilterState>(
                File.ReadAllText(_path));
            return state ?? new StudentListFilterState();
        }
        catch (Exception)
        {
            return new StudentListFilterState();
        }
    }

    public void Save(StudentListFilterState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        try
        {
            string? directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(_path, JsonSerializer.Serialize(state));
        }
        catch (Exception)
        {
            // Persistence is best-effort: a failed save must not break the list.
        }
    }
}

/// <summary>In-memory filter store used in Server Pilot mode so local school filters never leak across sessions.</summary>
public sealed class InMemoryStudentListFilterStore : IStudentListFilterStore
{
    private StudentListFilterState _state = new();

    public StudentListFilterState Load() => _state;

    public void Save(StudentListFilterState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        _state = state;
    }
}
