using System.Globalization;
using System.Xml.Linq;
using Pencil2.Application.ImportCenter;

namespace Pencil2.Infrastructure.ImportCenter.Readers.Fet;

public sealed record FetGroup(string Name, IReadOnlyList<string> Subgroups);

public sealed record FetYear(string Name, IReadOnlyList<FetGroup> Groups);

public sealed record FetActivity
{
    public string Id { get; init; } = string.Empty;

    public IReadOnlyList<string> Teachers { get; init; } = Array.Empty<string>();

    public string Subject { get; init; } = string.Empty;

    public string? Tag { get; init; }

    public IReadOnlyList<string> Students { get; init; } = Array.Empty<string>();

    public int Duration { get; init; }

    public string? ActivityGroupId { get; init; }

    public bool Active { get; init; }
}

public sealed record FetPlacement(string Day, string Hour, string? Room);

public sealed record FetTimetableSlot
{
    public string Teacher { get; init; } = string.Empty;

    public string ActivityId { get; init; } = string.Empty;

    public DayOfWeek Day { get; init; }

    public FetDayPeriod Period { get; init; }

    public string SlotKey { get; init; } = string.Empty;

    public string Subject { get; init; } = string.Empty;

    public string? Tag { get; init; }

    public IReadOnlyList<string> Students { get; init; } = Array.Empty<string>();

    public string? Room { get; init; }
}

public sealed record FetProject
{
    public string Version { get; init; } = string.Empty;

    public string Mode { get; init; } = string.Empty;

    public string InstitutionName { get; init; } = string.Empty;

    public string Comments { get; init; } = string.Empty;

    public string Format { get; init; } = "fet";

    public IReadOnlyList<FetDay> Days { get; init; } = Array.Empty<FetDay>();

    public IReadOnlyList<string> Hours { get; init; } = Array.Empty<string>();

    public IReadOnlyList<string> Teachers { get; init; } = Array.Empty<string>();

    public IReadOnlyList<string> Subjects { get; init; } = Array.Empty<string>();

    public IReadOnlyList<string> Rooms { get; init; } = Array.Empty<string>();

    public IReadOnlyList<FetYear> Years { get; init; } = Array.Empty<FetYear>();

    public IReadOnlyList<FetActivity> Activities { get; init; } = Array.Empty<FetActivity>();

    public IReadOnlyDictionary<string, FetPlacement> Placements { get; init; } =
        new Dictionary<string, FetPlacement>(StringComparer.Ordinal);

    public IReadOnlyList<FetTimetableSlot> Slots { get; init; } = Array.Empty<FetTimetableSlot>();
}

public sealed class FetDocumentParseException : Exception
{
    public FetDocumentParseException(string code, string message)
        : base(message)
    {
        Code = code;
    }

    public string Code { get; }
}

public static class FetDocumentParser
{
    public static FetProject Parse(XDocument projectDocument, XDocument? activitiesCompanion = null)
    {
        ArgumentNullException.ThrowIfNull(projectDocument);

        XElement root = projectDocument.Root
            ?? throw new ImportTemplateException("The XML document has no root element.");
        if (IsNamed(root, "fet"))
        {
            if (activitiesCompanion is not null && activitiesCompanion.Root is null)
            {
                throw CompanionMismatch("The activities companion has no root element.");
            }

            return ParseFetProject(root, activitiesCompanion?.Root);
        }

        if (activitiesCompanion is not null)
        {
            throw CompanionMismatch("An activities companion requires a .fet project.");
        }

        if (IsNamed(root, "Teachers_Timetable"))
        {
            return ParseTeachersTimetable(root);
        }

        throw new ImportTemplateException(
            $"The XML root '{root.Name.LocalName}' is not a FET project or Teachers_Timetable export.");
    }

    private static FetProject ParseFetProject(XElement root, XElement? companionRoot)
    {
        EnsureCompanionRoot(companionRoot);
        var context = new FetParseContext(ReadProject(root));
        context.Project = context.Project with
        {
            Format = companionRoot is null ? "fet" : "fet+activities"
        };
        context.Placements = ReadPlacements(root, context.ActivitiesById);
        if (companionRoot is not null)
        {
            ApplyCompanion(context, companionRoot);
        }

        return BuildProject(context);
    }

    private static FetProject ReadProject(XElement root)
    {
        FetCalendar calendar = ReadCalendar(root);
        return new FetProject
        {
            Version = AttributeValue(root, "version") ?? string.Empty,
            Mode = calendar.Mode,
            InstitutionName = ChildValue(root, "Institution_Name") ?? string.Empty,
            Comments = ChildValue(root, "Comments") ?? string.Empty,
            Days = calendar.Days,
            Hours = calendar.Hours,
            Teachers = ListNames(root, "Teachers_List", "Teacher"),
            Subjects = ListNames(root, "Subjects_List", "Subject"),
            Rooms = ListNames(root, "Rooms_List", "Room"),
            Years = ReadYears(Child(root, "Students_List")),
            Activities = ReadActivities(Child(root, "Activities_List"))
        };
    }

    private static FetCalendar ReadCalendar(XElement root)
    {
        string mode = ChildValue(root, "Mode") ?? string.Empty;
        string[] dayNames = ListNames(root, "Days_List", "Day");
        string[] realDayNames = ListNames(root, "Real_Days_List", "Day");
        string[] hours = ListNames(root, "Hours_List", "Hour");
        EnsureCalendarLists(dayNames, hours);
        IReadOnlyList<FetDay> days = FetDayMap.MapDays(mode, dayNames, realDayNames, hours.Length);
        return new FetCalendar(mode, days, hours);
    }

    private static void EnsureCalendarLists(string[] days, string[] hours)
    {
        if (days.Length == 0 || hours.Length == 0)
        {
            throw new InvalidDataException("The FET project is missing its days or hours list.");
        }
    }

    private static List<FetActivity> ReadActivities(XElement? list)
    {
        var activities = new List<FetActivity>();
        var activityIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (XElement activityElement in Children(list, "Activity"))
        {
            FetActivity? activity = ReadActivity(activityElement);
            if (activity is null)
            {
                continue;
            }

            if (!activityIds.Add(activity.Id))
            {
                throw new InvalidDataException($"The FET activity id '{activity.Id}' is duplicated.");
            }

            activities.Add(activity);
        }

        return activities;
    }

    private static FetActivity? ReadActivity(XElement activityElement)
    {
        if (IsFalse(ChildValue(activityElement, "Active")))
        {
            return null;
        }

        string id = RequiredChildValue(activityElement, "Id", "A FET activity has no id.");
        return new FetActivity
        {
            Id = id,
            Teachers = ChildValues(activityElement, "Teacher"),
            Subject = ChildValue(activityElement, "Subject") ?? string.Empty,
            Tag = ChildValue(activityElement, "Activity_Tag"),
            Students = ChildValues(activityElement, "Students"),
            Duration = ReadDuration(activityElement, id),
            ActivityGroupId = ChildValue(activityElement, "Activity_Group_Id"),
            Active = true
        };
    }

    private static int ReadDuration(XElement activityElement, string activityId)
    {
        string durationText = ChildValue(activityElement, "Duration") ?? "1";
        if (int.TryParse(durationText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int duration) &&
            duration > 0)
        {
            return duration;
        }

        throw new InvalidDataException($"The FET activity '{activityId}' has an invalid duration.");
    }

    private static List<FetYear> ReadYears(XElement? list)
    {
        var years = new List<FetYear>();
        foreach (XElement yearElement in Children(list, "Year"))
        {
            years.Add(ReadYear(yearElement));
        }

        return years;
    }

    private static FetYear ReadYear(XElement yearElement) =>
        new(ChildValue(yearElement, "Name") ?? string.Empty, ReadGroups(yearElement));

    private static List<FetGroup> ReadGroups(XElement yearElement)
    {
        var groups = new List<FetGroup>();
        foreach (XElement groupElement in Children(yearElement, "Group"))
        {
            groups.Add(ReadGroup(groupElement));
        }

        return groups;
    }

    private static FetGroup ReadGroup(XElement groupElement) =>
        new(
            ChildValue(groupElement, "Name") ?? string.Empty,
            ReadSubgroups(groupElement));

    private static string[] ReadSubgroups(XElement groupElement) =>
        Children(groupElement, "Subgroup")
            .Select(subgroupElement =>
                ChildValue(subgroupElement, "Name") ?? subgroupElement.Value.Trim())
            .Where(subgroupName => subgroupName.Length > 0)
            .ToArray();

    private static Dictionary<string, FetPlacement> ReadPlacements(
        XElement root,
        Dictionary<string, FetActivity> activitiesById)
    {
        var placements = ReadStartingTimeConstraints(
            Child(root, "Time_Constraints_List"),
            activitiesById);
        ApplyPreferredRooms(Child(root, "Space_Constraints_List"), placements);
        return placements;
    }

    private static Dictionary<string, FetPlacement> ReadStartingTimeConstraints(
        XElement? list,
        Dictionary<string, FetActivity> activitiesById)
    {
        var placements = new Dictionary<string, FetPlacement>(StringComparer.Ordinal);
        foreach (XElement constraintElement in Children(list, "ConstraintActivityPreferredStartingTime"))
        {
            ActivityPlacement? preferredStart = ReadStartingTimeConstraint(constraintElement, activitiesById);
            if (preferredStart is not null)
            {
                placements.TryAdd(preferredStart.ActivityId, preferredStart.Placement);
            }
        }

        return placements;
    }

    private static ActivityPlacement? ReadStartingTimeConstraint(
        XElement constraintElement,
        Dictionary<string, FetActivity> activitiesById)
    {
        if (!HasWeight100(constraintElement) || IsFalse(ChildValue(constraintElement, "Active")))
        {
            return null;
        }

        string? activityId = ChildValue(constraintElement, "Activity_Id");
        if (activityId is null || !activitiesById.ContainsKey(activityId))
        {
            return null;
        }

        string[] dayTokens = ChildValues(constraintElement, "Day", "Preferred_Day");
        string[] hourTokens = ChildValues(constraintElement, "Hour", "Preferred_Hour");
        if (dayTokens.Length != 1 || hourTokens.Length != 1)
        {
            return null;
        }

        return new ActivityPlacement(
            activityId,
            new FetPlacement(dayTokens[0], hourTokens[0], null));
    }

    private static void ApplyPreferredRooms(
        XElement? list,
        Dictionary<string, FetPlacement> placements)
    {
        foreach (XElement constraintElement in Children(list, "ConstraintActivityPreferredRoom"))
        {
            RoomPreference? preference = ReadPreferredRoom(constraintElement);
            if (preference is not null && placements.TryGetValue(preference.ActivityId, out FetPlacement? placement))
            {
                placements[preference.ActivityId] = placement with { Room = preference.Room };
            }
        }
    }

    private static RoomPreference? ReadPreferredRoom(XElement constraintElement)
    {
        if (!HasWeight100(constraintElement) || IsFalse(ChildValue(constraintElement, "Active")))
        {
            return null;
        }

        string? activityId = ChildValue(constraintElement, "Activity_Id");
        string? room = ChildValue(constraintElement, "Room", "Preferred_Room");
        return activityId is null || room is null ? null : new RoomPreference(activityId, room);
    }

    private static void ApplyCompanion(FetParseContext context, XElement companionRoot)
    {
        foreach (XElement activityElement in Children(companionRoot, "Activity"))
        {
            ActivityPlacement placement = ReadCompanionPlacement(activityElement, context);
            context.Placements[placement.ActivityId] = placement.Placement;
        }
    }

    private static void EnsureCompanionRoot(XElement? companionRoot)
    {
        if (companionRoot is null)
        {
            return;
        }

        if (!IsNamed(companionRoot, "Activities_Timetable"))
        {
            throw CompanionMismatch("The companion root is not Activities_Timetable.");
        }
    }

    private static ActivityPlacement ReadCompanionPlacement(
        XElement activityElement,
        FetParseContext context)
    {
        string activityId = RequiredCompanionValue(activityElement, "Id");
        var placement = new FetPlacement(
            RequiredCompanionValue(activityElement, "Day"),
            RequiredCompanionValue(activityElement, "Hour"),
            ChildValue(activityElement, "Room"));
        EnsureCompanionTokens(context, activityId, placement);
        return new ActivityPlacement(activityId, placement);
    }

    private static string RequiredCompanionValue(XElement activityElement, string childName) =>
        ChildValue(activityElement, childName)
        ?? throw CompanionMismatch($"A companion activity has no '{childName}' token.");

    private static void EnsureCompanionTokens(
        FetParseContext context,
        string activityId,
        FetPlacement placement)
    {
        if (!context.ActivitiesById.ContainsKey(activityId) ||
            !context.DaysByName.ContainsKey(placement.Day) ||
            !context.HourIndexes.ContainsKey(placement.Hour))
        {
            throw CompanionMismatch("The activities companion contains an unknown activity, day, or hour.");
        }

        if (placement.Room is not null &&
            !context.Project.Rooms.Contains(placement.Room, StringComparer.OrdinalIgnoreCase))
        {
            throw CompanionMismatch(
                $"The activities companion names an unknown room '{placement.Room}'.");
        }
    }

    private static FetProject BuildProject(FetParseContext context)
    {
        IReadOnlyDictionary<string, FetPlacement> placements =
            new Dictionary<string, FetPlacement>(context.Placements, StringComparer.Ordinal);
        IReadOnlyList<FetTimetableSlot> slots = ExpandActivities(context);
        return context.Project with
        {
            Placements = placements,
            Slots = slots
        };
    }

    private static List<FetTimetableSlot> ExpandActivities(FetParseContext context)
    {
        var slots = new List<FetTimetableSlot>();
        foreach (FetActivity activity in context.Project.Activities)
        {
            slots.AddRange(ExpandActivity(context, activity));
        }

        return slots;
    }

    private static List<FetTimetableSlot> ExpandActivity(
        FetParseContext context,
        FetActivity activity)
    {
        ActivityStart? start = ReadActivityStart(context, activity);
        if (start is null)
        {
            return [];
        }

        EnsureDurationFits(context, activity, start);
        var slots = new List<FetTimetableSlot>();
        for (int hour = start.HourIndex; hour < start.HourIndex + activity.Duration; hour++)
        {
            slots.AddRange(ExpandActivityHour(context, activity, start, hour));
        }

        return slots;
    }

    private static ActivityStart? ReadActivityStart(
        FetParseContext context,
        FetActivity activity)
    {
        if (!context.Placements.TryGetValue(activity.Id, out FetPlacement? placement))
        {
            return null;
        }

        if (!context.DaysByName.TryGetValue(placement.Day, out FetDay? day))
        {
            throw new FetDocumentParseException(
                "FET_DAY_UNKNOWN",
                $"The FET placement for activity '{activity.Id}' uses unknown day '{placement.Day}'.");
        }

        if (!context.HourIndexes.TryGetValue(placement.Hour, out int hourIndex))
        {
            throw new FetDocumentParseException(
                "FET_HOUR_OUT_OF_RANGE",
                $"The FET placement for activity '{activity.Id}' uses unknown hour '{placement.Hour}'.");
        }

        return new ActivityStart(day, hourIndex, placement);
    }

    private static void EnsureDurationFits(
        FetParseContext context,
        FetActivity activity,
        ActivityStart start)
    {
        int lastHour = FetDayMap.LastHourOfHalfDay(
            context.Project.Mode,
            start.HourIndex,
            context.Project.Hours.Count);
        if (start.HourIndex + activity.Duration - 1 > lastHour)
        {
            throw new FetDocumentParseException(
                "FET_HOUR_OUT_OF_RANGE",
                $"Activity '{activity.Id}' runs past the last hour of its half-day.");
        }
    }

    private static List<FetTimetableSlot> ExpandActivityHour(
        FetParseContext context,
        FetActivity activity,
        ActivityStart start,
        int hourIndex)
    {
        FetDayPeriod period = FetDayMap.GetPeriod(start.Day, context.Project.Mode, hourIndex);
        string slotKey = FetDayMap.GetSlotKey(context.Project.Mode, hourIndex);
        return activity.Teachers.Select(teacher => new FetTimetableSlot
        {
            Teacher = teacher,
            ActivityId = activity.Id,
            Day = start.Day.RealDay,
            Period = period,
            SlotKey = slotKey,
            Subject = activity.Subject,
            Tag = activity.Tag,
            Students = activity.Students,
            Room = start.Placement.Room
        }).ToList();
    }

    private static FetProject ParseTeachersTimetable(XElement root)
    {
        TeacherTimetableContext context = ReadTeacherTimetableContext(root);
        var state = new TeacherTimetableState();
        foreach (XElement teacherElement in context.TeacherElements)
        {
            AddTeacher(context, state, teacherElement);
        }

        return BuildTeacherTimetableProject(context, state);
    }

    private static TeacherTimetableContext ReadTeacherTimetableContext(XElement root)
    {
        List<XElement> teachers = Children(root, "Teacher").ToList();
        List<XElement> dayElements = teachers.SelectMany(teacher => Children(teacher, "Day")).ToList();
        string[] dayNames = ReadTeacherDayNames(dayElements);
        int hourCount = GetMaximumHourCount(dayElements);
        string mode = dayNames.Length > 0 && dayNames.All(FetDayMap.HasPeriodSuffix)
            ? "Mornings_Afternoons"
            : "Standard";
        string[] hours = CreateHourNames(hourCount);
        IReadOnlyList<FetDay> days = FetDayMap.MapDays(mode, dayNames, [], hourCount);
        FetProject project = new() { Format = "teachers_xml", Mode = mode, Days = days, Hours = hours };
        return new TeacherTimetableContext
        {
            Project = project,
            TeacherElements = teachers,
            DaysByName = days.ToDictionary(day => day.Name, StringComparer.OrdinalIgnoreCase)
        };
    }

    private static string[] ReadTeacherDayNames(List<XElement> dayElements) =>
        dayElements
            .Select(dayElement => AttributeValue(dayElement, "name") ?? string.Empty)
            .Where(dayName => dayName.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static int GetMaximumHourCount(List<XElement> dayElements) =>
        dayElements.Select(dayElement => Children(dayElement, "Hour").Count()).DefaultIfEmpty(0).Max();

    private static string[] CreateHourNames(int hourCount) =>
        Enumerable.Range(1, hourCount)
            .Select(hourIndex => string.Create(CultureInfo.InvariantCulture, $"H{hourIndex}"))
            .ToArray();

    private static void AddTeacher(
        TeacherTimetableContext context,
        TeacherTimetableState state,
        XElement teacherElement)
    {
        string? teacherName = AttributeValue(teacherElement, "name");
        if (teacherName is null)
        {
            return;
        }

        if (!state.Teachers.Contains(teacherName, StringComparer.Ordinal))
        {
            state.Teachers.Add(teacherName);
        }

        foreach (XElement dayElement in Children(teacherElement, "Day"))
        {
            AddTeacherDay(context, state, teacherName, dayElement);
        }
    }

    private static void AddTeacherDay(
        TeacherTimetableContext context,
        TeacherTimetableState state,
        string teacherName,
        XElement dayElement)
    {
        string? dayName = AttributeValue(dayElement, "name");
        if (dayName is null || !context.DaysByName.TryGetValue(dayName, out FetDay? day))
        {
            throw new FetDocumentParseException(
                "FET_DAY_UNKNOWN",
                $"The Teachers_Timetable contains unknown day '{dayName ?? string.Empty}'.");
        }

        int hourIndex = 0;
        foreach (XElement hourElement in Children(dayElement, "Hour"))
        {
            AddTeacherHour(
                context,
                state,
                new TeacherSlotPosition(teacherName, day, ++hourIndex),
                hourElement);
        }
    }

    private static void AddTeacherHour(
        TeacherTimetableContext context,
        TeacherTimetableState state,
        TeacherSlotPosition position,
        XElement hourElement)
    {
        if (IsEmptyHour(hourElement))
        {
            return;
        }

        List<XElement> activityElements = Children(hourElement, "Activity").ToList();
        if (activityElements.Count > 0)
        {
            foreach (XElement activityElement in activityElements)
            {
                AddTeacherActivity(context, state, position, hourElement, activityElement);
            }
        }
        else if (Children(hourElement, "Subject").Any() || Children(hourElement, "Students").Any())
        {
            AddTeacherActivity(context, state, position, hourElement, hourElement);
        }
    }

    private static bool IsEmptyHour(XElement hourElement) =>
        string.IsNullOrWhiteSpace(hourElement.Value)
        && !Children(hourElement, "Activity").Any()
        && !Children(hourElement, "Subject").Any()
        && !Children(hourElement, "Students").Any();

    private static void AddTeacherActivity(
        TeacherTimetableContext context,
        TeacherTimetableState state,
        TeacherSlotPosition position,
        XElement hourElement,
        XElement activityElement)
    {
        ParsedTeacherActivity parsed = ReadTeacherActivity(
            context, position, hourElement, activityElement);
        MergeActivityTeacher(state, parsed.Activity);
        state.Slots.Add(parsed.Slot);
        state.Subjects.Add(parsed.Activity.Subject);
        if (parsed.Placement.Room is not null)
        {
            state.Rooms.Add(parsed.Placement.Room);
        }

        state.Placements.TryAdd(parsed.Activity.Id, parsed.Placement);
    }

    private static ParsedTeacherActivity ReadTeacherActivity(
        TeacherTimetableContext context,
        TeacherSlotPosition position,
        XElement hourElement,
        XElement activityElement)
    {
        TeacherActivityValues values = ReadTeacherActivityValues(hourElement, activityElement);
        FetDayPeriod period = FetDayMap.GetPeriod(position.Day, context.Project.Mode, position.HourIndex);
        string slotKey = FetDayMap.GetSlotKey(context.Project.Mode, position.HourIndex);
        FetTimetableSlot slot = BuildTeacherSlot(position, values, period, slotKey);
        FetActivity activity = BuildTeacherActivity(position, values);
        FetPlacement placement = BuildTeacherPlacement(context, position, values);
        return new ParsedTeacherActivity(slot, activity, placement);
    }

    private static TeacherActivityValues ReadTeacherActivityValues(
        XElement hourElement,
        XElement activityElement)
    {
        // The legacy Teachers_Timetable export puts Subject/Students/Room next to
        // Activity under Hour. Accept the older nested shape as a fallback.
        string[] students = ChildAttributeValues(hourElement, "Students");
        if (students.Length == 0)
        {
            students = ChildAttributeValues(activityElement, "Students");
        }

        string activityId = AttributeValue(activityElement, "id")
            ?? AttributeValue(activityElement, "internal_id")
            ?? AttributeValue(activityElement, "internalId")
            ?? string.Empty;

        return new TeacherActivityValues
        {
            ActivityId = activityId,
            Subject = ChildAttributeValue(hourElement, "Subject")
                ?? ChildAttributeValue(activityElement, "Subject")
                ?? string.Empty,
            Tag = ChildAttributeValue(hourElement, "Activity_Tag")
                ?? ChildAttributeValue(activityElement, "Activity_Tag"),
            Students = students,
            Room = ChildAttributeValue(hourElement, "Room")
                ?? ChildAttributeValue(activityElement, "Room")
        };
    }

    private static FetTimetableSlot BuildTeacherSlot(
        TeacherSlotPosition position,
        TeacherActivityValues values,
        FetDayPeriod period,
        string slotKey) =>
        new()
        {
            Teacher = position.Teacher,
            ActivityId = string.IsNullOrWhiteSpace(values.ActivityId)
                ? $"slot_{position.Teacher}_{position.Day.Name}_H{position.HourIndex}"
                : values.ActivityId,
            Day = position.Day.RealDay,
            Period = period,
            SlotKey = slotKey,
            Subject = values.Subject,
            Tag = values.Tag,
            Students = values.Students,
            Room = values.Room
        };

    private static FetActivity BuildTeacherActivity(
        TeacherSlotPosition position,
        TeacherActivityValues values) =>
        new()
        {
            Id = string.IsNullOrWhiteSpace(values.ActivityId)
                ? $"slot_{position.Teacher}_{position.Day.Name}_H{position.HourIndex}"
                : values.ActivityId,
            Teachers = [position.Teacher],
            Subject = values.Subject,
            Tag = values.Tag,
            Students = values.Students,
            Duration = 1,
            Active = true
        };

    private static FetPlacement BuildTeacherPlacement(
        TeacherTimetableContext context,
        TeacherSlotPosition position,
        TeacherActivityValues values) =>
        new(position.Day.Name, context.Project.Hours[position.HourIndex - 1], values.Room);

    private static void MergeActivityTeacher(
        TeacherTimetableState state,
        FetActivity incomingActivity)
    {
        if (!state.Activities.TryGetValue(incomingActivity.Id, out FetActivity? existingActivity))
        {
            state.Activities.Add(incomingActivity.Id, incomingActivity);
            return;
        }

        if (!existingActivity.Teachers.Contains(incomingActivity.Teachers[0], StringComparer.Ordinal))
        {
            state.Activities[incomingActivity.Id] = existingActivity with
            {
                Teachers = existingActivity.Teachers.Append(incomingActivity.Teachers[0]).ToArray()
            };
        }
    }

    private static FetProject BuildTeacherTimetableProject(
        TeacherTimetableContext context,
        TeacherTimetableState state) =>
        context.Project with
        {
            Teachers = state.Teachers,
            Subjects = state.Subjects.ToArray(),
            Rooms = state.Rooms.ToArray(),
            Activities = state.Activities.Values.ToArray(),
            Placements = state.Placements,
            Slots = state.Slots
        };

    private static string[] ListNames(XElement root, string listName, string elementName) =>
        Children(Child(root, listName), elementName)
            .Select(nameElement => ChildValue(nameElement, "Name") ?? string.Empty)
            .Where(name => name.Length > 0)
            .ToArray();

    private static Dictionary<string, int> BuildIndexes(IReadOnlyList<string> names)
    {
        var indexes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int index = 0; index < names.Count; index++)
        {
            indexes.TryAdd(names[index], index + 1);
        }

        return indexes;
    }

    private static bool HasWeight100(XElement constraintElement)
    {
        string? weightText = ChildValue(constraintElement, "Weight_Percentage");
        return decimal.TryParse(
            weightText,
            NumberStyles.Number,
            CultureInfo.InvariantCulture,
            out decimal weight) && weight == 100m;
    }

    private static bool IsFalse(string? xmlText) =>
        string.Equals(xmlText, "false", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(xmlText, "0", StringComparison.Ordinal);

    private static string RequiredChildValue(XElement parent, string childName, string message) =>
        ChildValue(parent, childName) ?? throw new InvalidDataException(message);

    private static string RequiredAttributeValue(XElement element, string attributeName) =>
        AttributeValue(element, attributeName)
        ?? throw new InvalidDataException($"An activity is missing its '{attributeName}' attribute.");

    private static string? ChildValue(XElement? parent, params string[] childNames)
    {
        XElement? childElement = parent?.Elements().FirstOrDefault(
            candidate => childNames.Contains(candidate.Name.LocalName, StringComparer.OrdinalIgnoreCase));
        string? elementText = childElement?.Value.Trim();
        return string.IsNullOrEmpty(elementText) ? null : elementText;
    }

    private static string[] ChildValues(XElement? parent, params string[] childNames) =>
        Children(parent, childNames)
            .Select(childElement => childElement.Value.Trim())
            .Where(elementText => elementText.Length > 0)
            .ToArray();

    private static IEnumerable<XElement> Children(XElement? parent, params string[] childNames)
    {
        if (parent is null)
        {
            return Enumerable.Empty<XElement>();
        }

        return parent.Elements().Where(
            candidate => childNames.Contains(candidate.Name.LocalName, StringComparer.OrdinalIgnoreCase));
    }

    private static XElement? Child(XElement? parent, string childName) =>
        parent?.Elements().FirstOrDefault(
            candidate => string.Equals(candidate.Name.LocalName, childName, StringComparison.OrdinalIgnoreCase));

    private static string? AttributeValue(XElement element, string attributeName)
    {
        XAttribute? attribute = element.Attributes().FirstOrDefault(
            candidate => string.Equals(candidate.Name.LocalName, attributeName, StringComparison.OrdinalIgnoreCase));
        string? attributeText = attribute?.Value.Trim();
        return string.IsNullOrEmpty(attributeText) ? null : attributeText;
    }

    private static string? ChildAttributeValue(XElement parent, string childName)
    {
        XElement? childElement = Child(parent, childName);
        return childElement is null ? null : AttributeValue(childElement, "name");
    }

    private static string[] ChildAttributeValues(XElement parent, string childName) =>
        Children(parent, childName)
            .Select(childElement => AttributeValue(childElement, "name"))
            .Where(attributeText => attributeText is not null)
            .Select(attributeText => attributeText!)
            .ToArray();

    private static bool IsNamed(XElement element, string expectedName) =>
        string.Equals(element.Name.LocalName, expectedName, StringComparison.OrdinalIgnoreCase);

    private static FetDocumentParseException CompanionMismatch(string message) =>
        new("FET_COMPANION_MISMATCH", message);

    private sealed record FetCalendar(string Mode, IReadOnlyList<FetDay> Days, string[] Hours);

    private sealed record ActivityPlacement(string ActivityId, FetPlacement Placement);

    private sealed record RoomPreference(string ActivityId, string Room);

    private sealed record ActivityStart(FetDay Day, int HourIndex, FetPlacement Placement);

    private sealed record ParsedTeacherActivity(
        FetTimetableSlot Slot,
        FetActivity Activity,
        FetPlacement Placement);

    private sealed record TeacherActivityValues
    {
        public string ActivityId { get; init; } = string.Empty;

        public string Subject { get; init; } = string.Empty;

        public string? Tag { get; init; }

        public string[] Students { get; init; } = [];

        public string? Room { get; init; }
    }

    private sealed record TeacherSlotPosition(string Teacher, FetDay Day, int HourIndex);

    private sealed class FetParseContext
    {
        public FetParseContext(FetProject project)
        {
            Project = project;
            ActivitiesById = project.Activities.ToDictionary(
                activity => activity.Id,
                StringComparer.Ordinal);
            DaysByName = project.Days.ToDictionary(day => day.Name, StringComparer.OrdinalIgnoreCase);
            HourIndexes = BuildIndexes(project.Hours);
        }

        public FetProject Project { get; set; }

        public Dictionary<string, FetActivity> ActivitiesById { get; }

        public Dictionary<string, FetDay> DaysByName { get; }

        public Dictionary<string, int> HourIndexes { get; }

        public Dictionary<string, FetPlacement> Placements { get; set; } =
            new(StringComparer.Ordinal);
    }

    private sealed class TeacherTimetableContext
    {
        public required FetProject Project { get; init; }

        public required List<XElement> TeacherElements { get; init; }

        public required Dictionary<string, FetDay> DaysByName { get; init; }
    }

    private sealed class TeacherTimetableState
    {
        public List<string> Teachers { get; } = [];

        public HashSet<string> Subjects { get; } = new(StringComparer.Ordinal);

        public HashSet<string> Rooms { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, FetActivity> Activities { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, FetPlacement> Placements { get; } = new(StringComparer.Ordinal);

        public List<FetTimetableSlot> Slots { get; } = [];
    }
}
