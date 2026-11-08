using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Infrastructure.Audit;

namespace Pencil2.Infrastructure.Data;

internal sealed class GradeCorrectionPlan : IDisposable
{
    private static readonly AsyncLocal<GradeCorrectionPlan?> Ambient = new();

    private readonly DbContext _context;
    private readonly GradeCorrectionRequest _request;
    private readonly ConfirmedCorrection _correction;
    private readonly CorrectionOperation _operation;
    private readonly long _actorUserId;
    private readonly string _reason;

    private bool _gradeValidated;
    private bool _auditValidated;
    private bool _completed;
    private int _closed;

    private GradeCorrectionPlan(
        DbContext context,
        GradeCorrectionRequest request,
        ConfirmedCorrection correction)
    {
        _context = context;
        _request = request;
        _correction = correction;
        _operation = correction.Operation;
        _actorUserId = correction.ActorId;
        _reason = correction.Reason;
    }

    public static GradeCorrectionPlan? Current => Ambient.Value;

    public static GradeCorrectionPlan Enter(
        DbContext context,
        GradeCorrectionRequest request,
        ConfirmedCorrection correction)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(correction);

        if (Ambient.Value is not null)
        {
            throw new InvalidOperationException("Another grade correction plan is already active.");
        }

        correction.RequireValid();
        if (!correction.Matches(GradeCorrection.For(request, correction.Operation.CycleCode))
            || request.Reason.Trim() != correction.Reason)
        {
            throw new InvalidOperationException("The confirmed correction does not match the grade correction request.");
        }

        var plan = new GradeCorrectionPlan(context, request, correction);
        Ambient.Value = plan;
        return plan;
    }

    public static bool IsConfirmed(DbContext context, EntityEntry entry, ConfirmedCorrection correction)
    {
        GradeCorrectionPlan? plan = Ambient.Value;
        if (plan is null)
        {
            // Core hook without a trusted plan must refuse, never fall back to matching a row ID/digest alone.
            return false;
        }

        if (!ReferenceEquals(context, plan._context)
            || !correction.Matches(plan._operation)
            || correction.Reason != plan._reason)
        {
            return false;
        }

        return plan.Allows(entry);
    }

    public void RequireCompleted()
    {
        if (!_gradeValidated)
        {
            throw new InvalidOperationException("The grade record was not validated in the correction plan.");
        }

        if (!_auditValidated)
        {
            throw new InvalidOperationException("The audit log entry was not validated in the correction plan.");
        }

        _completed = true;
    }

    public bool IsCompleted => _completed;

    private bool Allows(EntityEntry entry)
    {
        if (entry.Entity is GradeRecord grade)
        {
            return AllowsGrade(entry, grade);
        }

        if (entry.Entity is AuditLogEntry audit)
        {
            return AllowsAudit(entry, audit);
        }

        return false;
    }

    private bool AllowsGrade(EntityEntry entry, GradeRecord grade)
    {
        if (entry.State != EntityState.Modified)
        {
            return false;
        }

        if (grade.Id != _request.GradeId)
        {
            return false;
        }

        // Compare all original values against expected request values to prevent forged OriginalValues
        if (!Equals(entry.Property(nameof(GradeRecord.Id)).OriginalValue, _request.GradeId)
            || !Equals(entry.Property(nameof(GradeRecord.SchoolYear)).OriginalValue, _request.SchoolYear)
            || !Equals(entry.Property(nameof(GradeRecord.CycleCode)).OriginalValue, _request.CycleCode)
            || !Equals(entry.Property(nameof(GradeRecord.StudentCode)).OriginalValue, _request.StudentCode)
            || !Equals(entry.Property(nameof(GradeRecord.Subject)).OriginalValue, _request.Subject)
            || !Equals(entry.Property(nameof(GradeRecord.SubjectCode)).OriginalValue, _request.SubjectCode)
            || !Equals(entry.Property(nameof(GradeRecord.Assessment)).OriginalValue, _request.Assessment)
            || !Equals(entry.Property(nameof(GradeRecord.Semester)).OriginalValue, _request.Semester)
            || !Equals(entry.Property(nameof(GradeRecord.Section)).OriginalValue, _request.Section)
            || !Equals(entry.Property(nameof(GradeRecord.Grade)).OriginalValue, _request.ExpectedGrade)
            || !Equals(entry.Property(nameof(GradeRecord.Absence)).OriginalValue, _request.ExpectedAbsence)
            || !Equals(entry.Property(nameof(GradeRecord.UpdatedAt)).OriginalValue, _request.ExpectedUpdatedAt)
            || entry.Property(nameof(GradeRecord.DeletedAt)).OriginalValue is not null)
        {
            return false;
        }

        // Compare current values
        if (grade.Id != _request.GradeId
            || grade.SchoolYear != _request.SchoolYear
            || grade.CycleCode != _request.CycleCode
            || grade.StudentCode != _request.StudentCode
            || grade.Subject != _request.Subject
            || grade.SubjectCode != _request.SubjectCode
            || grade.Assessment != _request.Assessment
            || grade.Semester != _request.Semester
            || grade.Section != _request.Section
            || !Equals(grade.Grade, _request.ProposedGrade)
            || !Equals(grade.Absence, _request.ProposedAbsence)
            || grade.DeletedAt is not null)
        {
            return false;
        }

        // Check provenance, teacher, and ownership fields: NONE of these may be modified
        string[] preservedProperties =
        [
            nameof(GradeRecord.Id),
            nameof(GradeRecord.SchoolYear),
            nameof(GradeRecord.CycleCode),
            nameof(GradeRecord.StudentCode),
            nameof(GradeRecord.StudentId),
            nameof(GradeRecord.Subject),
            nameof(GradeRecord.SubjectCode),
            nameof(GradeRecord.Assessment),
            nameof(GradeRecord.Semester),
            nameof(GradeRecord.Section),
            nameof(GradeRecord.TeacherId),
            nameof(GradeRecord.TeacherName),
            nameof(GradeRecord.TeacherResolution),
            nameof(GradeRecord.SourceFileName),
            nameof(GradeRecord.SourceSha256),
            nameof(GradeRecord.ImportBatchId),
            nameof(GradeRecord.MassarStudentId),
            nameof(GradeRecord.CreatedAt),
            nameof(GradeRecord.DeletedAt),
        ];

        foreach (string propName in preservedProperties)
        {
            PropertyEntry prop = entry.Property(propName);
            if (!Equals(prop.OriginalValue, prop.CurrentValue))
            {
                return false;
            }
        }

        // Ensure ONLY Grade, Absence, and UpdatedAt are allowed to be modified
        foreach (PropertyEntry prop in entry.Properties)
        {
            if (prop.IsModified
                && prop.Metadata.Name != nameof(GradeRecord.Grade)
                && prop.Metadata.Name != nameof(GradeRecord.Absence)
                && prop.Metadata.Name != nameof(GradeRecord.UpdatedAt))
            {
                return false;
            }
        }

        _gradeValidated = true;
        return true;
    }

    private bool AllowsAudit(EntityEntry entry, AuditLogEntry audit)
    {
        if (entry.State != EntityState.Added)
        {
            return false;
        }

        if (audit.EntityType != "GradeRecord"
            || audit.EntityId != _request.GradeId.ToString(CultureInfo.InvariantCulture)
            || audit.Action != AuditAction.Updated
            || audit.ActorUserId != _actorUserId
            || audit.CycleCode != _request.CycleCode)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(audit.Reason)
            || !audit.Reason.Contains(_reason, StringComparison.Ordinal)
            || !audit.Reason.Contains(_request.SchoolYear, StringComparison.Ordinal))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(audit.BeforeJson) || string.IsNullOrWhiteSpace(audit.AfterJson))
        {
            return false;
        }

        _auditValidated = true;
        return true;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _closed, 1) == 0)
        {
            if (ReferenceEquals(Ambient.Value, this))
            {
                Ambient.Value = null;
            }
        }
    }
}
