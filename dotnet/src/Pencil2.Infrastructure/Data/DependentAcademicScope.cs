using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Pencil2.Domain.Students;
using Pencil2.Domain.Teachers;

namespace Pencil2.Infrastructure.Data;

internal static class DependentAcademicScope
{
    internal static bool HasOwner(object entity) =>
        entity is SchoolFileLetter or TeacherQualification or TeacherPostingRecord;

    internal static string? OwnerYear(DbContext context, EntityEntry entry, bool current)
    {
        if (entry.Entity is SchoolFileLetter)
        {
            return TransferScope(context, entry, current)?.SchoolYear;
        }

        int id = (int)Value(entry, nameof(TeacherQualification.TeacherProfileDetailsId), current)!;
        EntityEntry<TeacherProfileDetails>? tracked = context.ChangeTracker.Entries<TeacherProfileDetails>()
            .FirstOrDefault(e => Equals(e.Property(p => p.Id).CurrentValue, id));
        return tracked is null
            ? context.Set<TeacherProfileDetails>().IgnoreQueryFilters().Where(p => p.Id == id)
                .Select(p => p.SchoolYear).SingleOrDefault()
            : (string?)Value(tracked, nameof(TeacherProfileDetails.SchoolYear), current);
    }

    internal static string LetterCycle(DbContext context, EntityEntry entry) =>
        TransferScope(context, entry, current: true)?.CycleCode
        ?? throw new InvalidOperationException("The school-file letter needs an existing transfer owner.");

    private static TransferContext? TransferScope(DbContext context, EntityEntry entry, bool current)
    {
        int id = (int)Value(entry, nameof(SchoolFileLetter.TransferId), current)!;
        EntityEntry<StudentTransfer>? tracked = context.ChangeTracker.Entries<StudentTransfer>()
            .FirstOrDefault(e => Equals(e.Property(t => t.Id).CurrentValue, id));
        if (tracked is null)
        {
            return context.Set<StudentTransfer>().IgnoreQueryFilters().Where(t => t.Id == id)
                .Select(t => new TransferContext(t.SchoolYear, t.CycleCode)).SingleOrDefault();
        }

        return new TransferContext((string)Value(tracked, nameof(StudentTransfer.SchoolYear), current)!,
            (string)Value(tracked, nameof(StudentTransfer.CycleCode), current)!);
    }

    private static object? Value(EntityEntry entry, string property, bool current) =>
        current || entry.State == EntityState.Added ? entry.Property(property).CurrentValue : entry.Property(property).OriginalValue;

    private sealed record TransferContext(string SchoolYear, string CycleCode);
}
