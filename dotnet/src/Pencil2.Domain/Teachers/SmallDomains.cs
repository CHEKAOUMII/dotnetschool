// M10 small domains: inspectors, school events, system tags, notifications.
// Spec: main/ipc/inspectors.js, main/repos/inspectors.js + school-events.js,
// main/ipc/system-tags.js + notifications.js. Notifications are local in-app only (§9.2.8).

namespace Pencil2.Domain.Teachers;

public sealed class Inspector
{
    public int Id { get; set; }
    public string SchoolYear { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public string? Subject { get; set; }
    public string? CycleCode { get; set; }
    public string? Phone { get; set; }
    public DateTime? DeletedAt { get; set; }
}

public sealed class SchoolEvent
{
    public int Id { get; set; }
    public string SchoolYear { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public DateOnly? Date { get; set; }
    public string? Description { get; set; }
}

public sealed class SystemTag
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Color { get; set; }
    public string? EntityType { get; set; }
    public string? EntityId { get; set; }
}

public sealed class Notification
{
    public int Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Body { get; set; }
    public string? Mention { get; set; }
    public long? ActorUserId { get; set; }
    public bool IsRead { get; set; }
    public DateTime CreatedAt { get; set; }
}
