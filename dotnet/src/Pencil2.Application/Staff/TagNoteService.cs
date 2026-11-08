// Shared staff/students reconstruction (§5.6 / rebuild plan §6.5b): note groups in
// system_tags. Ports main/repos/system-tags.js saveNote/deleteByGroup:
// - one row per resolved @mention, or a single general row when there is none;
// - every row of one note shares note_group + note_text + details;
// - details keep the legacy "time::HH:MM|title" encoding for import compatibility;
// - edit replaces the whole group; delete is a hard delete of the group (annotations,
//   audited through the audit interceptor);
// - inspection notes that mention an @inspector automatically update Inspector.LastVisitDate
//   when the report date is newer.
using System.Globalization;
using Pencil2.Application.Auth;
using Pencil2.Domain.Common;
using Pencil2.Domain.Teachers;

namespace Pencil2.Application.Staff;

public sealed class TagNoteService : ITagNoteService
{
    private readonly ITagNoteRepository _repo;
    private readonly IMentionIndex _mentions;
    private readonly IActorProvider _actor;
    private readonly ISchoolYearProvider _schoolYears;
    private readonly IInspectorRepository? _inspectors;

    public TagNoteService(
        ITagNoteRepository repo,
        IMentionIndex mentions,
        IActorProvider actor,
        ISchoolYearProvider schoolYears,
        IInspectorRepository? inspectors = null)
    {
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(mentions);
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(schoolYears);
        _repo = repo;
        _mentions = mentions;
        _actor = actor;
        _schoolYears = schoolYears;
        _inspectors = inspectors;
    }

    public async Task SaveAsync(TagNoteSaveRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        AccessPolicy.Require(_actor.Current, Capability.StaffWrite);
        string year = await _schoolYears.RequireActiveAsync(ct).ConfigureAwait(false);
        SystemTagType type = Validate(request);
        IReadOnlyList<MentionCandidate> mentions =
            await _mentions.ResolveAsync(request.NoteText, ct).ConfigureAwait(false);
        string group = Guid.NewGuid().ToString();

        await _repo.AddGroupAsync(
            BuildRows(group, request, year, type, mentions), ct).ConfigureAwait(false);
        await UpdateInspectorVisitDatesAsync(request, year, type, mentions, ct).ConfigureAwait(false);
    }

    public async Task UpdateAsync(
        string noteGroup, TagNoteSaveRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(noteGroup);
        AccessPolicy.Require(_actor.Current, Capability.StaffWrite);
        string year = await _schoolYears.RequireActiveAsync(ct).ConfigureAwait(false);
        SystemTagType type = Validate(request);
        IReadOnlyList<MentionCandidate> mentions =
            await _mentions.ResolveAsync(request.NoteText, ct).ConfigureAwait(false);

        await _repo.ReplaceGroupAsync(
            noteGroup, BuildRows(noteGroup, request, year, type, mentions), ct).ConfigureAwait(false);
        await UpdateInspectorVisitDatesAsync(request, year, type, mentions, ct).ConfigureAwait(false);
    }

    public Task DeleteAsync(string noteGroup, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(noteGroup);
        AccessPolicy.Require(_actor.Current, Capability.StaffWrite);
        return _repo.DeleteGroupAsync(noteGroup, ct);
    }

    public async Task<IReadOnlyList<TagNoteGroup>> ListByDateAsync(
        DateOnly day, CancellationToken ct = default)
    {
        string year = await _schoolYears.RequireActiveAsync(ct).ConfigureAwait(false);
        IReadOnlyList<SystemTag> rows =
            await _repo.ListByDateAsync(day, year, ct).ConfigureAwait(false);

        List<TagNoteGroup> groups = [];
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (SystemTag row in rows)
        {
            string group = string.IsNullOrWhiteSpace(row.NoteGroup)
                ? string.Concat("tag-", row.Id)
                : row.NoteGroup;
            if (!seen.Add(group))
            {
                continue;
            }

            (string? eventTime, string? title) = TagDetails.Parse(row.Details);
            List<string> mentions = [];
            foreach (SystemTag mention in rows)
            {
                string mentionGroup = string.IsNullOrWhiteSpace(mention.NoteGroup)
                    ? string.Concat("tag-", mention.Id)
                    : mention.NoteGroup;
                if (string.Equals(mentionGroup, group, StringComparison.Ordinal)
                    && !string.Equals(mention.EntityType, "general", StringComparison.Ordinal)
                    && !string.IsNullOrWhiteSpace(mention.EntityName))
                {
                    mentions.Add(mention.EntityName);
                }
            }

            groups.Add(new TagNoteGroup(
                group,
                row.TagKey,
                SystemTagTypes.Label(row.TagKey),
                eventTime,
                title,
                string.IsNullOrWhiteSpace(row.NoteText) ? null : row.NoteText,
                mentions));
        }

        return groups;
    }

    private async Task UpdateInspectorVisitDatesAsync(
        TagNoteSaveRequest request,
        string year,
        SystemTagType type,
        IReadOnlyList<MentionCandidate> mentions,
        CancellationToken ct)
    {
        if (_inspectors is null || !string.Equals(type.Key, "inspection", StringComparison.Ordinal))
        {
            return;
        }

        List<int> inspectorIds = mentions
            .Where(m => string.Equals(m.Type, MentionIndex.Inspector, StringComparison.Ordinal) && m.Id is > 0)
            .Select(m => m.Id!.Value)
            .Distinct()
            .ToList();
        if (inspectorIds.Count == 0 && string.IsNullOrWhiteSpace(request.Title))
        {
            return;
        }

        string dateText = request.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        IReadOnlyList<Inspector> allInspectors = await _inspectors.ListAsync(year, ct).ConfigureAwait(false);

        foreach (Inspector inspector in allInspectors)
        {
            bool matchedById = inspectorIds.Contains(inspector.Id);
            bool matchedByTitle = !matchedById
                && !string.IsNullOrWhiteSpace(request.Title)
                && string.Equals(inspector.FullName?.Trim(), request.Title.Trim(), StringComparison.OrdinalIgnoreCase);

            if (!matchedById && !matchedByTitle)
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(inspector.LastVisitDate)
                || string.CompareOrdinal(dateText, inspector.LastVisitDate.Trim()) > 0)
            {
                inspector.LastVisitDate = dateText;
                await _inspectors.UpdateAsync(inspector, ct).ConfigureAwait(false);
            }
        }
    }

    private static SystemTagType Validate(TagNoteSaveRequest request)
    {
        SystemTagType? type = SystemTagTypes.Find(request.TagKey);
        if (type is null)
        {
            throw new BusinessRuleException("نوع الوسم غير معروف");
        }

        if (string.IsNullOrWhiteSpace(request.NoteText) && string.IsNullOrWhiteSpace(request.Title))
        {
            throw new BusinessRuleException("اكتب ملاحظة أو عنوان النشاط");
        }

        return type;
    }

    private static List<SystemTag> BuildRows(
        string noteGroup,
        TagNoteSaveRequest request,
        string year,
        SystemTagType type,
        IReadOnlyList<MentionCandidate> mentions)
    {
        string? details = TagDetails.Format(request.EventTime, request.Title);
        string? noteText = string.IsNullOrWhiteSpace(request.NoteText) ? null : request.NoteText.Trim();

        if (mentions.Count == 0)
        {
            return
            [
                NewRow(noteGroup, request.Date, "general", null, type.Label, type, details, noteText, year),
            ];
        }

        List<SystemTag> rows = new(mentions.Count);
        foreach (MentionCandidate mention in mentions)
        {
            rows.Add(NewRow(
                noteGroup, request.Date, mention.Type, mention.Id, mention.Name,
                type, details, noteText, year));
        }

        return rows;
    }

    private static SystemTag NewRow(
        string noteGroup,
        DateOnly date,
        string entityType,
        int? entityId,
        string entityName,
        SystemTagType type,
        string? details,
        string? noteText,
        string year) =>
        new()
        {
            TagDate = date,
            EntityType = entityType,
            EntityId = entityId,
            EntityName = entityName,
            TagKey = type.Key,
            TagLabel = type.Label,
            Details = details,
            SchoolYear = year,
            NoteGroup = noteGroup,
            NoteText = noteText,
        };
}
