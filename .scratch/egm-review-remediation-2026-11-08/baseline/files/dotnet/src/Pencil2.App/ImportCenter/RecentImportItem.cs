// One row of the Import Center's recent-imports table. Wraps the audit entry so the
// view can offer «تراجع عن آخر استيراد» on the latest grade batch (design §9, task 10.1).
using System.Globalization;
using System.Text.Json;
using Pencil2.App.Services;
using Pencil2.Infrastructure.Audit;

namespace Pencil2.App.ImportCenter;

public sealed class RecentImportItem
{
    private readonly ILocalizer? _localizer;

    public RecentImportItem(AuditLogEntry entry, bool canUndo, ILocalizer? localizer = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        Entry = entry;
        CanUndo = canUndo;
        _localizer = localizer;
        ImportKind = ReadImportKind(entry.AfterJson);
    }

    public AuditLogEntry Entry { get; }

    public DateTime UtcAt => Entry.UtcAt;

    public long? ActorUserId => Entry.ActorUserId;

    public string Action => Entry.Action.ToString();

    public string EntityType => Entry.EntityType;

    public string EntityId => Entry.EntityId;

    public string? Reason => Entry.Reason;

    public string? ImportKind { get; }

    public string ImportKindText
    {
        get
        {
            if (string.IsNullOrEmpty(ImportKind))
            {
                return string.Empty;
            }

            string key = ImportKind switch
            {
                "MassarStudents" => "Import_Card_Students_Title",
                "PprTeachers" => "Import_Card_Teachers_Title",
                "FetTimetable" => "Import_Card_Fet_Title",
                "Grades" => "Import_Card_Grades_Title",
                "Absences" => "Import_Card_Absences_Title",
                "StudentStatus" => "Import_Card_StudentStatus_Title",
                _ => string.Empty,
            };
            if (key.Length == 0)
            {
                return ImportKind;
            }

            return _localizer is not null && _localizer.TryGetString(key, out string value)
                ? value
                : ImportKind;
        }
    }

    /// <summary>True only for the latest open batch of its destination, for a user who may undo.</summary>
    public bool CanUndo { get; }

    public bool IsGrade => string.Equals(EntityType, "Grade", StringComparison.Ordinal);

    /// <summary>Grade import batch id carried by the audit entry's EntityId.</summary>
    public int? BatchId =>
        IsGrade && int.TryParse(EntityId, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id)
            ? id
            : null;

    private static string? ReadImportKind(string? afterJson)
    {
        if (string.IsNullOrWhiteSpace(afterJson))
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(afterJson);
            return document.RootElement.TryGetProperty("kind", out JsonElement kind)
                && kind.ValueKind == JsonValueKind.String
                    ? kind.GetString()
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
