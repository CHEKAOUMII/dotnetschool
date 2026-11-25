using Pencil2.Domain.Teachers;

namespace Pencil2.Application.Timetable;

/// <summary>
/// A teacher slot occupancy record from another cycle.
/// </summary>
public sealed record OtherCycleTeacherSlot(
    string CycleCode,
    string Day,
    DayPeriod Period,
    string SlotKey,
    int? TeacherId,
    string TeacherKey,
    string? TeacherDisplayName = null,
    string? ActivityId = null,
    string? SourceActivityId = null,
    string? SubjectName = null,
    string? ClassName = null,
    string? Room = null,
    string? SourceDocumentHash = null);

/// <summary>
/// A room slot occupancy record from another cycle.
/// </summary>
public sealed record OtherCycleRoomSlot(
    string CycleCode,
    string Day,
    DayPeriod Period,
    string SlotKey,
    string NormalizedRoomKey,
    string OriginalRoomLabel,
    string? ActivityId = null,
    string? TeacherKey = null,
    string? SubjectName = null,
    string? ClassName = null);

/// <summary>
/// Cross-cycle teacher and room occupancy across active cycles in the same school year.
/// Provides confirmed identity matching and records incomplete check diagnostics
/// if other-cycle data is missing, unreadable, or unresolved.
/// </summary>
public sealed class OtherCycleOccupancy
{
    public static readonly OtherCycleOccupancy Empty = new([], [], []);

    public IReadOnlyList<OtherCycleTeacherSlot> TeacherSlots { get; }
    public IReadOnlyList<OtherCycleRoomSlot> RoomSlots { get; }
    public IReadOnlyList<TimetableValidationDiagnostic> IncompleteCheckDiagnostics { get; }
    public IReadOnlyList<string> ActiveCycleCodes { get; }

    public bool HasIncompleteChecks => IncompleteCheckDiagnostics.Count > 0;
    public bool HasOtherCycles => ActiveCycleCodes.Count > 0;

    private readonly Dictionary<(string Day, DayPeriod Period, string SlotKey), List<OtherCycleTeacherSlot>> _teacherSlotsBySlot;
    private readonly Dictionary<(string Day, DayPeriod Period, string SlotKey), List<OtherCycleRoomSlot>> _roomSlotsBySlot;

    public bool CannotProveAvailability(TimetableActivity activity, IReadOnlyList<TimetableValidationDiagnostic> diagnostics)
    {
        if (diagnostics.Any(d => d.IsIncompleteCheck && d.TeacherKey is null))
        {
            return true;
        }

        if (activity.Span is null)
        {
            return false;
        }

        bool unresolved = activity.Teacher?.IsResolved != true;
        string normDay = TimetableDays.TryNormalizeDay(activity.Span.Day, out string normalized, out _)
            ? normalized
            : activity.Span.Day;

        foreach (string slotKey in activity.Span.SlotKeys)
        {
            string upperSlot = slotKey.Trim().ToUpperInvariant();
            var key = (normDay, activity.Span.Period, upperSlot);
            if (_teacherSlotsBySlot.TryGetValue(key, out var candidateSlots))
            {
                foreach (OtherCycleTeacherSlot slot in candidateSlots)
                {
                    if (unresolved || slot.TeacherId is null or <= 0)
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    public bool IsProvenJointActivity(TimetableActivity activity, TimetableDocument document, OtherCycleTeacherSlot collision)
    {
        if (!activity.SourceMetadata.HasSourceActivityId || string.IsNullOrWhiteSpace(document.Source?.Sha256)
            || document.Source.Sha256 != collision.SourceDocumentHash
            || activity.SourceMetadata.SourceActivityId != collision.SourceActivityId)
        {
            return false;
        }

        string[] sourceSlots = TeacherSlots.Where(s => s.CycleCode == collision.CycleCode
            && s.ActivityId == collision.ActivityId && s.Day == activity.Span.Day && s.Period == activity.Span.Period)
            .Select(s => s.SlotKey).Order(StringComparer.Ordinal).ToArray();
        return sourceSlots.SequenceEqual(activity.Span.SlotKeys.Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    public static OtherCycleOccupancy FromStoredRows(IEnumerable<TimetableDataRow> rows, string currentCycle)
    {
        List<(string CycleCode, TimetableDocument Document)> documents = [];
        List<TimetableValidationDiagnostic> diagnostics = [];
        foreach (TimetableDataRow row in rows.Where(r => !string.Equals(r.CycleCode, currentCycle, StringComparison.OrdinalIgnoreCase)))
        {
            if (TimetableDocumentCodec.TryDecode(row.DataJson, out TimetableDocument? document, out _) && document is not null)
            {
                documents.Add((row.CycleCode, document));
            }
            else
            {
                diagnostics.Add(TimetableValidationDiagnostic.IncompleteCheck(
                    "OTHER_CYCLE_UNREADABLE",
                    $"تعذر التحقق من جدول الحصص للسلك '{row.CycleCode}'.",
                    cycleCode: row.CycleCode));
            }
        }
        return FromDocuments(documents, diagnostics);
    }

    public OtherCycleOccupancy(
        IEnumerable<OtherCycleTeacherSlot>? teacherSlots,
        IEnumerable<OtherCycleRoomSlot>? roomSlots,
        IEnumerable<TimetableValidationDiagnostic>? incompleteCheckDiagnostics = null,
        IEnumerable<string>? activeCycleCodes = null)
    {
        TeacherSlots = teacherSlots?.ToList() ?? [];
        RoomSlots = roomSlots?.ToList() ?? [];
        IncompleteCheckDiagnostics = incompleteCheckDiagnostics?.ToList() ?? [];

        var cycles = activeCycleCodes?.ToList()
            ?? TeacherSlots.Select(s => s.CycleCode)
                .Concat(RoomSlots.Select(r => r.CycleCode))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

        ActiveCycleCodes = cycles;

        _teacherSlotsBySlot = new Dictionary<(string Day, DayPeriod Period, string SlotKey), List<OtherCycleTeacherSlot>>();
        foreach (OtherCycleTeacherSlot slot in TeacherSlots)
        {
            string slotDay = TimetableDays.TryNormalizeDay(slot.Day, out string normalized, out _)
                ? normalized
                : (slot.Day ?? string.Empty);
            string slotKey = (slot.SlotKey ?? string.Empty).Trim().ToUpperInvariant();
            var key = (slotDay, slot.Period, slotKey);
            if (!_teacherSlotsBySlot.TryGetValue(key, out var list))
            {
                list = [];
                _teacherSlotsBySlot[key] = list;
            }
            list.Add(slot);
        }

        _roomSlotsBySlot = new Dictionary<(string Day, DayPeriod Period, string SlotKey), List<OtherCycleRoomSlot>>();
        foreach (OtherCycleRoomSlot slot in RoomSlots)
        {
            string slotDay = TimetableDays.TryNormalizeDay(slot.Day, out string normalized, out _)
                ? normalized
                : (slot.Day ?? string.Empty);
            string slotKey = (slot.SlotKey ?? string.Empty).Trim().ToUpperInvariant();
            var key = (slotDay, slot.Period, slotKey);
            if (!_roomSlotsBySlot.TryGetValue(key, out var list))
            {
                list = [];
                _roomSlotsBySlot[key] = list;
            }
            list.Add(slot);
        }
    }

    /// <summary>
    /// Finds any other-cycle teacher occupancy colliding at the specified day, period, and slot.
    /// Matches by canonical TeacherId (if resolved > 0) or confirmed TeacherKey.
    /// Partial name matching alone is NEVER considered proof of identity.
    /// </summary>
    public IReadOnlyList<OtherCycleTeacherSlot> FindTeacherOccupancy(
        TeacherIdentity? teacher,
        string? teacherKey,
        string day,
        DayPeriod period,
        string slotKey)
    {
        if (string.IsNullOrWhiteSpace(day) || string.IsNullOrWhiteSpace(slotKey))
        {
            return [];
        }

        string normDay = TimetableDays.TryNormalizeDay(day, out string normalized, out _)
            ? normalized
            : day;

        string normSlot = slotKey.Trim().ToUpperInvariant();

        var key = (normDay, period, normSlot);
        if (!_teacherSlotsBySlot.TryGetValue(key, out var candidateSlots) || candidateSlots.Count == 0)
        {
            return [];
        }

        int? teacherId = teacher?.TeacherId is > 0 ? teacher.TeacherId : null;
        string lookupKey = (teacherKey ?? teacher?.TeacherKey ?? string.Empty).Trim();

        var matches = new List<OtherCycleTeacherSlot>();

        foreach (OtherCycleTeacherSlot slot in candidateSlots)
        {
            // Match by canonical TeacherId
            if (teacherId.HasValue && slot.TeacherId.HasValue && teacherId.Value == slot.TeacherId.Value)
            {
                matches.Add(slot);
                continue;
            }

            // Match by confirmed TeacherKey
            if (lookupKey.Length > 0 && string.Equals(slot.TeacherKey, lookupKey, StringComparison.OrdinalIgnoreCase))
            {
                matches.Add(slot);
            }
        }

        return matches;
    }

    /// <summary>
    /// Finds any other-cycle room occupancy colliding at the specified day, period, and slot.
    /// Matches by normalized room key. Unassigned rooms never collide.
    /// </summary>
    public IReadOnlyList<OtherCycleRoomSlot> FindRoomOccupancy(
        RoomIdentity room,
        string day,
        DayPeriod period,
        string slotKey)
    {
        if (room == null || room.IsEmpty || string.IsNullOrWhiteSpace(day) || string.IsNullOrWhiteSpace(slotKey))
        {
            return [];
        }

        string normDay = TimetableDays.TryNormalizeDay(day, out string normalized, out _)
            ? normalized
            : day;

        string normSlot = slotKey.Trim().ToUpperInvariant();

        var key = (normDay, period, normSlot);
        if (!_roomSlotsBySlot.TryGetValue(key, out var candidateSlots) || candidateSlots.Count == 0)
        {
            return [];
        }

        var matches = new List<OtherCycleRoomSlot>();

        foreach (OtherCycleRoomSlot slot in candidateSlots)
        {
            if (string.Equals(slot.NormalizedRoomKey, room.NormalizedKey, StringComparison.Ordinal))
            {
                matches.Add(slot);
            }
        }

        return matches;
    }

    /// <summary>
    /// Builds an <see cref="OtherCycleOccupancy"/> from active cycle timetable documents.
    /// </summary>
    public static OtherCycleOccupancy FromDocuments(
        IEnumerable<(string CycleCode, TimetableDocument Document)> cycleDocuments,
        IEnumerable<TimetableValidationDiagnostic>? additionalDiagnostics = null)
    {
        ArgumentNullException.ThrowIfNull(cycleDocuments);

        var teacherSlots = new List<OtherCycleTeacherSlot>();
        var roomSlots = new List<OtherCycleRoomSlot>();
        var diagnostics = new List<TimetableValidationDiagnostic>(additionalDiagnostics ?? []);
        var cycleCodes = new List<string>();

        foreach (var (cycleCode, doc) in cycleDocuments)
        {
            if (string.IsNullOrWhiteSpace(cycleCode) || doc is null)
            {
                continue;
            }

            cycleCodes.Add(cycleCode);

            foreach (TimetableActivity activity in doc.Activities)
            {
                // Check if teacher in other cycle is unresolved
                if (activity.Teacher is not null && !activity.Teacher.IsResolved)
                {
                    diagnostics.Add(TimetableValidationDiagnostic.IncompleteCheck(
                        "OTHER_CYCLE_UNRESOLVED_TEACHER",
                        $"الأستاذ '{activity.Teacher.GetSafeDisplayName()}' في السلك '{cycleCode}' غير مطابق بعد مع سجل الأساتذة.",
                        cycleCode: cycleCode,
                        teacherKey: activity.TeacherKey));
                }

                foreach (string slotKey in activity.Span.SlotKeys)
                {
                    teacherSlots.Add(new OtherCycleTeacherSlot(
                        cycleCode,
                        activity.Span.Day,
                        activity.Span.Period,
                        slotKey,
                        activity.Teacher?.TeacherId,
                        activity.TeacherKey,
                        activity.Teacher?.GetSafeDisplayName(),
                        activity.Id,
                        activity.SourceMetadata.SourceActivityId,
                        activity.Subject.SubjectName,
                        activity.StudentsLabel,
                        activity.Room.OriginalLabel,
                        doc.Source?.Sha256));

                    if (!activity.Room.IsEmpty)
                    {
                        roomSlots.Add(new OtherCycleRoomSlot(
                            cycleCode,
                            activity.Span.Day,
                            activity.Span.Period,
                            slotKey,
                            activity.Room.NormalizedKey,
                            activity.Room.OriginalLabel,
                            activity.Id,
                            activity.TeacherKey,
                            activity.Subject.SubjectName,
                            activity.StudentsLabel));
                    }
                }
            }
        }

        return new OtherCycleOccupancy(teacherSlots, roomSlots, diagnostics,
            cycleCodes.Concat(diagnostics.Select(d => d.CycleCode).OfType<string>()).Distinct(StringComparer.OrdinalIgnoreCase));
    }
}
