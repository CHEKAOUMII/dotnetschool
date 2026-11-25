namespace Pencil2.Application.Timetable;

/// <summary>
/// Authoritative validation policy and school rules for timetable scheduling.
/// Scoped by school year and cycle; configurable through authorized school administration.
/// </summary>
public sealed record TimetableValidationPolicy
{
    public static readonly TimetableValidationPolicy Default = new();

    /// <summary>
    /// Maximum number of occupied periods per class / student group per day (default 7).
    /// Workloads exceeding this threshold are blocked.
    /// </summary>
    public int MaxDailyPeriodsPerClass { get; init; } = 7;

    /// <summary>
    /// Severity of internal gaps within a morning or afternoon half-day.
    /// Defaults to Warning; configurable to Blocking (strict gap policy) or Ignore.
    /// </summary>
    public ViolationSeverity InternalGapSeverity { get; init; } = ViolationSeverity.Warning;

    /// <summary>
    /// Whether strict room checking is enabled.
    /// When true, room overlaps are treated as Blocking; when false, Warning.
    /// </summary>
    public bool StrictRooms { get; init; }

    /// <summary>
    /// Effective severity for room collisions.
    /// Derived from StrictRooms, or explicitly configured.
    /// </summary>
    public ViolationSeverity RoomOverlapSeverity =>
        StrictRooms ? ViolationSeverity.Blocking : ViolationSeverity.Warning;

    /// <summary>
    /// Severity for multiple sessions of the same subject for a class on the same day.
    /// Defaults to Info (or Warning); never a hard block.
    /// </summary>
    public ViolationSeverity DuplicateSubjectSeverity { get; init; } = ViolationSeverity.Info;

    public TimetableValidationPolicy(
        int maxDailyPeriodsPerClass = 7,
        ViolationSeverity internalGapSeverity = ViolationSeverity.Warning,
        bool strictRooms = false,
        ViolationSeverity duplicateSubjectSeverity = ViolationSeverity.Info)
    {
        MaxDailyPeriodsPerClass = maxDailyPeriodsPerClass > 0 ? maxDailyPeriodsPerClass : 7;
        InternalGapSeverity = internalGapSeverity;
        StrictRooms = strictRooms;
        DuplicateSubjectSeverity = duplicateSubjectSeverity == ViolationSeverity.Blocking
            ? ViolationSeverity.Warning
            : duplicateSubjectSeverity;
    }

    /// <summary>
    /// Deserializes a validation policy from JSON, returning Default on null/empty/invalid input.
    /// </summary>
    public static TimetableValidationPolicy FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Default;
        }

        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<TimetableValidationPolicy>(json, TimetableDocumentCodec.JsonOptions) ?? Default;
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or NotSupportedException)
        {
            return Default;
        }
    }

    /// <summary>
    /// Serializes this validation policy to JSON.
    /// </summary>
    public string ToJson() =>
        System.Text.Json.JsonSerializer.Serialize(this, TimetableDocumentCodec.JsonOptions);
}
