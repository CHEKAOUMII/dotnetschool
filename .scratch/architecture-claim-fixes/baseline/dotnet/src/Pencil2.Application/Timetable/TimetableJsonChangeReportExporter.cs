using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Pencil2.Application.Auth;

namespace Pencil2.Application.Timetable;

public sealed record TimetableJsonExportOptions(
    bool Indented = true);

/// <summary>
/// Schema-versioned document model for timetable change reports.
/// WARNING: This document is produced strictly for human and audit review.
/// It is NOT an importable or replayable backup document.
/// </summary>
public sealed record TimetableJsonReportDocument
{
    [JsonPropertyName("reportSchemaVersion")]
    public int ReportSchemaVersion { get; init; } = 1;

    [JsonPropertyName("reportType")]
    public string ReportType { get; init; } = "TimetableChangeReport";

    [JsonPropertyName("disclaimer")]
    public string Disclaimer { get; init; } =
        "This document is a human and audit review report for timetable session changes. It is NOT an automatic replayable backup or import document.";

    [JsonPropertyName("metadata")]
    public TimetableJsonReportMetadata Metadata { get; init; } = new();

    [JsonPropertyName("pendingOperations")]
    public IReadOnlyList<TimetableJsonReportOperation> PendingOperations { get; init; } = [];

    [JsonPropertyName("committedOperations")]
    public IReadOnlyList<TimetableJsonReportOperation> CommittedOperations { get; init; } = [];
}

public sealed record TimetableJsonReportMetadata
{
    [JsonPropertyName("schoolYear")]
    public string SchoolYear { get; init; } = string.Empty;

    [JsonPropertyName("cycleCode")]
    public string CycleCode { get; init; } = string.Empty;

    [JsonPropertyName("actor")]
    public string Actor { get; init; } = string.Empty;

    [JsonPropertyName("exportedAt")]
    public DateTimeOffset ExportedAt { get; init; }

    [JsonPropertyName("hasUnsavedChanges")]
    public bool HasUnsavedChanges { get; init; }

    [JsonPropertyName("pendingCount")]
    public int PendingCount { get; init; }

    [JsonPropertyName("committedCount")]
    public int CommittedCount { get; init; }
}

public sealed record TimetableJsonReportOperation
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = string.Empty;

    [JsonPropertyName("kind")]
    public string Kind { get; init; } = string.Empty;

    [JsonPropertyName("state")]
    public string State { get; init; } = string.Empty;

    [JsonPropertyName("resource")]
    public string Resource { get; init; } = string.Empty;

    [JsonPropertyName("description")]
    public string Description { get; init; } = string.Empty;

    [JsonPropertyName("timestamp")]
    public DateTimeOffset Timestamp { get; init; }

    [JsonPropertyName("day")]
    public string? Day { get; init; }

    [JsonPropertyName("period")]
    public string? Period { get; init; }

    [JsonPropertyName("slot")]
    public string? Slot { get; init; }

    [JsonPropertyName("subject")]
    public string? Subject { get; init; }

    [JsonPropertyName("affectedActivityIds")]
    public IReadOnlyList<string> AffectedActivityIds { get; init; } = [];

    [JsonPropertyName("beforeActivities")]
    public IReadOnlyList<TimetableJsonReportActivity> BeforeActivities { get; init; } = [];

    [JsonPropertyName("afterActivities")]
    public IReadOnlyList<TimetableJsonReportActivity> AfterActivities { get; init; } = [];
}

public sealed record TimetableJsonReportActivity
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = string.Empty;

    [JsonPropertyName("teacher")]
    public string Teacher { get; init; } = string.Empty;

    [JsonPropertyName("subject")]
    public string Subject { get; init; } = string.Empty;

    [JsonPropertyName("students")]
    public string Students { get; init; } = string.Empty;

    [JsonPropertyName("room")]
    public string Room { get; init; } = string.Empty;

    [JsonPropertyName("day")]
    public string Day { get; init; } = string.Empty;

    [JsonPropertyName("period")]
    public string Period { get; init; } = string.Empty;

    [JsonPropertyName("slot")]
    public string Slot { get; init; } = string.Empty;

    [JsonPropertyName("duration")]
    public int Duration { get; init; }
}

/// <summary>
/// Exports pending and session-committed changes from an ITimetableWorkspace to a schema-versioned JSON report.
/// Documented explicitly as a human and audit review report, NOT an automatic replayable backup.
/// Pure projection: export failure or cancellation never mutates the workspace.
/// </summary>
public static class TimetableJsonChangeReportExporter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly JsonSerializerOptions CompactJsonOptions = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Export(
        ITimetableWorkspace workspace,
        ActorContext? actor = null,
        TimetableJsonExportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        string actorName = actor?.Username ?? "session-user";

        TimetableJsonReportDocument reportDoc = BuildReportDocument(
            workspace.DraftDocument,
            workspace.PendingOperations,
            workspace.CommittedOperations,
            workspace.SchoolYear,
            workspace.CycleCode,
            actorName,
            workspace.IsDirty);

        return Serialize(reportDoc, options);
    }

    public static string Export(
        TimetableDocument document,
        IReadOnlyList<TimetableOperation> pendingOperations,
        IReadOnlyList<TimetableOperation> committedOperations,
        string schoolYear = "",
        string cycleCode = "",
        string actor = "session-user",
        bool hasUnsavedChanges = false,
        TimetableJsonExportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(pendingOperations);
        ArgumentNullException.ThrowIfNull(committedOperations);

        TimetableJsonReportDocument reportDoc = BuildReportDocument(
            document,
            pendingOperations,
            committedOperations,
            schoolYear,
            cycleCode,
            actor,
            hasUnsavedChanges);

        return Serialize(reportDoc, options);
    }

    public static byte[] ExportBytes(
        ITimetableWorkspace workspace,
        ActorContext? actor = null,
        TimetableJsonExportOptions? options = null)
    {
        string json = Export(workspace, actor, options);
        return System.Text.Encoding.UTF8.GetBytes(json);
    }

    public static async Task ExportAsync(
        ITimetableWorkspace workspace,
        Stream destinationStream,
        ActorContext? actor = null,
        TimetableJsonExportOptions? options = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(destinationStream);
        ct.ThrowIfCancellationRequested();

        byte[] bytes = ExportBytes(workspace, actor, options);
        await destinationStream.WriteAsync(bytes, ct).ConfigureAwait(false);
        await destinationStream.FlushAsync(ct).ConfigureAwait(false);
    }

    public static async Task ExportToFileAsync(
        ITimetableWorkspace workspace,
        string filePath,
        ActorContext? actor = null,
        TimetableJsonExportOptions? options = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ct.ThrowIfCancellationRequested();

        byte[] bytes = ExportBytes(workspace, actor, options);
        string? directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await File.WriteAllBytesAsync(filePath, bytes, ct).ConfigureAwait(false);
    }

    public static TimetableJsonReportDocument BuildReportDocument(
        TimetableDocument document,
        IReadOnlyList<TimetableOperation> pendingOperations,
        IReadOnlyList<TimetableOperation> committedOperations,
        string schoolYear,
        string cycleCode,
        string actor,
        bool hasUnsavedChanges)
    {
        var pendingMapped = pendingOperations
            .Select(op => MapOperation(op, "Pending", document))
            .ToList();

        var committedMapped = committedOperations
            .Select(op => MapOperation(op, "Committed", document))
            .ToList();

        return new TimetableJsonReportDocument
        {
            ReportSchemaVersion = 1,
            ReportType = "TimetableChangeReport",
            Disclaimer = "This document is a human and audit review report for timetable session changes. It is NOT an automatic replayable backup or import document.",
            Metadata = new TimetableJsonReportMetadata
            {
                SchoolYear = schoolYear,
                CycleCode = cycleCode,
                Actor = actor,
                ExportedAt = DateTimeOffset.UtcNow,
                HasUnsavedChanges = hasUnsavedChanges,
                PendingCount = pendingOperations.Count,
                CommittedCount = committedOperations.Count,
            },
            PendingOperations = pendingMapped,
            CommittedOperations = committedMapped,
        };
    }

    private static string Serialize(TimetableJsonReportDocument doc, TimetableJsonExportOptions? options)
    {
        if (options is not null && !options.Indented)
        {
            return JsonSerializer.Serialize(doc, CompactJsonOptions);
        }

        return JsonSerializer.Serialize(doc, JsonOptions);
    }

    private static TimetableActivity? GetFirstActivity(TimetableOperation op)
    {
        if (op.AfterActivities.Count > 0)
        {
            return op.AfterActivities[0];
        }

        if (op.BeforeActivities.Count > 0)
        {
            return op.BeforeActivities[0];
        }

        return null;
    }

    private static TimetableJsonReportOperation MapOperation(
        TimetableOperation op,
        string state,
        TimetableDocument document)
    {
        TimetableActivity? firstAct = GetFirstActivity(op);
        string resource = FormatCanonicalResource(op.ResourceLabel, document, firstAct);
        string? day = firstAct?.Span.Day;
        string? period = firstAct?.Span.Period.ToString();
        string? slot = firstAct is not null ? string.Join(", ", firstAct.Span.SlotKeys) : null;
        string? subject = firstAct is not null
            ? (!string.IsNullOrWhiteSpace(firstAct.Subject.SubjectName) ? firstAct.Subject.SubjectName : firstAct.Subject.SourceName)
            : null;

        var beforeMapped = op.BeforeActivities
            .Select(a => MapActivity(a, document))
            .ToList();

        var afterMapped = op.AfterActivities
            .Select(a => MapActivity(a, document))
            .ToList();

        return new TimetableJsonReportOperation
        {
            Id = op.Id,
            Kind = op.Kind.ToString(),
            State = state,
            Resource = resource,
            Description = op.Description,
            Timestamp = op.Timestamp,
            Day = day,
            Period = period,
            Slot = slot,
            Subject = subject,
            AffectedActivityIds = op.AffectedActivityIds,
            BeforeActivities = beforeMapped,
            AfterActivities = afterMapped,
        };
    }

    private static TimetableJsonReportActivity MapActivity(
        TimetableActivity act,
        TimetableDocument document)
    {
        string teacherName = act.Teacher?.GetSafeDisplayName()
            ?? document.ResolveTeacher(act.TeacherKey).GetSafeDisplayName();

        string subjectName = !string.IsNullOrWhiteSpace(act.Subject.SubjectName)
            ? act.Subject.SubjectName
            : act.Subject.SourceName;

        string studentsLabel = act.StudentGroups.Count > 0
            ? string.Join(", ", act.StudentGroups.Select(g => g.OriginalLabel))
            : act.StudentsLabel;

        string roomLabel = !act.Room.IsEmpty ? act.Room.OriginalLabel : string.Empty;

        return new TimetableJsonReportActivity
        {
            Id = act.Id,
            Teacher = teacherName,
            Subject = subjectName,
            Students = studentsLabel,
            Room = roomLabel,
            Day = act.Span.Day,
            Period = act.Span.Period.ToString(),
            Slot = act.Span.StartSlot,
            Duration = act.Span.Duration,
        };
    }

    private static string FormatCanonicalResource(
        string? rawResource,
        TimetableDocument document,
        TimetableActivity? fallbackActivity)
    {
        string label = (rawResource ?? string.Empty).Trim();

        if (TeacherIdentity.IsStorageKey(label))
        {
            TeacherIdentity identity = document.ResolveTeacher(label);
            return identity.GetSafeDisplayName();
        }

        if (string.IsNullOrWhiteSpace(label) && fallbackActivity is not null)
        {
            TeacherIdentity identity = document.ResolveTeacher(fallbackActivity.TeacherKey);
            return identity.GetSafeDisplayName();
        }

        return label;
    }
}
