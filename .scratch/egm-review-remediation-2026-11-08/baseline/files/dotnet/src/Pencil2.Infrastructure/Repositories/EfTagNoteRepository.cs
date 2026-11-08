// Staff-section rebuild plan §4.2: EF adapter for the tag-note port (system_tags v3).
// Note groups are hard-deleted by note_group (annotations; the audit interceptor
// records the Deleted rows) — never soft-deleted.
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Staff;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

public sealed class EfTagNoteRepository : ITagNoteRepository
{
    private readonly AmbientDbScope _db;

    public EfTagNoteRepository(IDbContextFactory<Pencil2DbContext> factory, AmbientDbScope? ambient = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
    }

    public async Task<IReadOnlyList<SystemTag>> ListByDateAsync(
        DateOnly day, string schoolYear, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(schoolYear);
        using DbContextLease lease = _db.Lease();
        List<SystemTag> rows = await lease.Context.SystemTags.AsNoTracking()
            .Where(t => t.TagDate == day && t.SchoolYear == schoolYear)
            .OrderByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        return rows;
    }

    public async Task<IReadOnlyList<SystemTag>> ListByEntityNameAsync(
        string entityName, string schoolYear, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entityName);
        ArgumentNullException.ThrowIfNull(schoolYear);
        using DbContextLease lease = _db.Lease();
        List<SystemTag> rows = await lease.Context.SystemTags.AsNoTracking()
            .Where(t => t.EntityName == entityName && t.SchoolYear == schoolYear)
            .OrderByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        return rows;
    }

    public async Task AddGroupAsync(IReadOnlyList<SystemTag> group, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(group);
        if (group.Count == 0)
        {
            return;
        }

        using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        context.SystemTags.AddRange(group);
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task ReplaceGroupAsync(
        string noteGroup, IReadOnlyList<SystemTag> group, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(noteGroup);
        ArgumentNullException.ThrowIfNull(group);
        using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        List<SystemTag> stale = await context.SystemTags
            .Where(t => t.NoteGroup == noteGroup).ToListAsync(ct).ConfigureAwait(false);
        context.SystemTags.RemoveRange(stale);
        context.SystemTags.AddRange(group);
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task DeleteGroupAsync(string noteGroup, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(noteGroup);
        using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        List<SystemTag> stale = await context.SystemTags
            .Where(t => t.NoteGroup == noteGroup).ToListAsync(ct).ConfigureAwait(false);
        if (stale.Count == 0)
        {
            return;
        }

        context.SystemTags.RemoveRange(stale);
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
    }
}
