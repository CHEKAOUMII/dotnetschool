using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

internal static class TeacherPprConstraint
{
    private const int UniqueConstraint = 2067;

    public const string ConcurrentChangeCode = "CONCURRENT_CHANGE";
    public const string ConcurrentChangeMessage = "تم تعديل بيانات الأستاذ في جلسة أخرى";

    public static bool IsViolation(DbUpdateException error)
    {
        ArgumentNullException.ThrowIfNull(error);

        if (error.InnerException is SqliteException { SqliteExtendedErrorCode: UniqueConstraint } sqlite)
        {
            return sqlite.Message.Contains("UNIQUE constraint failed: teachers.ppr, teachers.school_year", StringComparison.Ordinal);
        }

        if (error.InnerException is PostgresException { SqlState: "23505" } pg)
        {
            if (!string.IsNullOrEmpty(pg.ConstraintName))
            {
                return pg.ConstraintName.Contains("ppr", StringComparison.OrdinalIgnoreCase);
            }

            return pg.Message.Contains("ppr", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    public static BusinessRuleException ToBusinessRule(DbUpdateException error)
    {
        TeacherFailure failure = TeacherFailure.DuplicatePpr;
        return new BusinessRuleException(failure.Message, failure.Code, error);
    }

    public static BusinessRuleException CreateConcurrentChange(Exception? inner = null) =>
        inner is null
            ? new BusinessRuleException(ConcurrentChangeMessage, ConcurrentChangeCode)
            : new BusinessRuleException(ConcurrentChangeMessage, ConcurrentChangeCode, inner);

    public static void SaveChanges(Pencil2DbContext context)
    {
        try
        {
            context.SaveChanges();
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw CreateConcurrentChange(ex);
        }
        catch (DbUpdateException ex) when (IsViolation(ex))
        {
            throw ToBusinessRule(ex);
        }
    }

    public static async Task SaveChangesAsync(Pencil2DbContext context, CancellationToken ct)
    {
        try
        {
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw CreateConcurrentChange(ex);
        }
        catch (DbUpdateException ex) when (IsViolation(ex))
        {
            throw ToBusinessRule(ex);
        }
    }
}
