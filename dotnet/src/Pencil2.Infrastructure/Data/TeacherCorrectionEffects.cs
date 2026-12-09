using System.Collections.Immutable;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Pencil2.Application.Auth;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Audit;

namespace Pencil2.Infrastructure.Data;

internal static class TeacherCorrectionEffects
{
    private static readonly HashSet<string> EditableProperties = new(StringComparer.Ordinal)
    {
        nameof(Teacher.FullName), nameof(Teacher.Ppr), nameof(Teacher.Subject),
        nameof(Teacher.FunctionCode), nameof(Teacher.Phone), nameof(Teacher.Email),
    };

    public static ImmutableArray<string> Cycles(DbContext context, int teacherId, string year)
    {
        string[] affiliations = context.Set<TeacherCycleAffiliation>().AsNoTracking()
            .Where(row => row.TeacherId == teacherId && row.SchoolYear == year)
            .Select(row => row.CycleCode).ToArray();
        string[] assignments = context.Set<TeacherTeachingAssignment>().AsNoTracking()
            .Where(row => row.TeacherId == teacherId && row.SchoolYear == year)
            .Select(row => row.CycleCode).ToArray();
        return affiliations.Concat(assignments).Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal).ToImmutableArray();
    }

    public static bool IsConfirmed(DbContext context, EntityEntry entry, ConfirmedCorrection correction)
    {
        if (correction.Operation.Name != TeacherCorrection.Operation
            || correction.Operation.Capability != Capability.TeachersWrite)
        {
            return false;
        }

        if (entry.Entity is AuditLogEntry)
        {
            return AuditSaveChangesInterceptor.IsOwnedPassTwoAudit(context, entry, correction);
        }

        if (entry.Entity is not Teacher teacher || entry.State != EntityState.Modified)
        {
            return false;
        }

        string? originalCode = (string?)entry.Property(nameof(Teacher.FunctionCode)).OriginalValue;
        bool functionChanged = TeacherFunctionCatalog.HasCodeChanged(originalCode, teacher.FunctionCode);
        if (entry.Properties.Any(property => !AllowsProperty(context, property, functionChanged)
            && !Equals(property.OriginalValue, property.CurrentValue)))
        {
            return false;
        }

        TeacherFunctionMetadata? metadata = null;
        if (functionChanged)
        {
            string scope = MinistryFunctionClassifier.ToStoredScopeType(teacher.FunctionCode);
            if (teacher.ScopeType != scope)
            {
                return false;
            }

            metadata = new TeacherFunctionMetadata(teacher.FunctionTitle, scope);
        }

        var fields = new TeacherUpsert(teacher.FullName, teacher.SchoolYear, teacher.Ppr, teacher.Subject,
            teacher.FunctionCode, teacher.Phone, teacher.Email);
        var request = new TeacherCorrectionRequest(teacher.Id, fields,
            (DateTime)entry.Property(nameof(Teacher.UpdatedAt)).OriginalValue!,
            TeacherCorrection.CycleScope(Cycles(context, teacher.Id, teacher.SchoolYear)), correction.Reason)
        {
            FunctionMetadata = metadata
        };
        return correction.Matches(TeacherCorrection.For(request, correction.Operation.CycleCode));
    }

    private static bool AllowsProperty(DbContext context, PropertyEntry property, bool functionChanged)
    {
        string name = property.Metadata.Name;
        if (EditableProperties.Contains(name)
            || (functionChanged && name is nameof(Teacher.FunctionTitle) or nameof(Teacher.ScopeType)))
        {
            return true;
        }

        return name == nameof(Teacher.UpdatedAt)
            && AuditSaveChangesInterceptor.IsOwnedPassOneTimestamp(context, property.CurrentValue);
    }
}
