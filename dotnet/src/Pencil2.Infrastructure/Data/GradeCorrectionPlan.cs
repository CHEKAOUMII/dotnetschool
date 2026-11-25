using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Domain.Grading;
using Pencil2.Infrastructure.Audit;

namespace Pencil2.Infrastructure.Data;

internal sealed class GradeCorrectionPlan : IDisposable
{
    private static readonly AsyncLocal<GradeCorrectionPlan?> Ambient = new();
    private readonly Pencil2DbContext context;
    private readonly GradeRecord grade;
    private readonly PropertyValues before;
    private readonly GradeCorrectionRequest request;
    private readonly ConfirmedCorrection confirmation;
    private readonly DateTime writeTime;
    private bool gradeValidated;
    private bool auditValidated;

    private GradeCorrectionPlan(Pencil2DbContext context, GradeRecord grade, PropertyValues before,
        GradeCorrectionRequest request, ConfirmedCorrection confirmation)
    {
        this.context = context;
        this.grade = grade;
        this.before = before.Clone();
        this.request = request;
        this.confirmation = confirmation;
        writeTime = context.UtcNow;
        Audit = new AuditLogEntry
        {
            UtcAt = writeTime,
            ActorUserId = confirmation.ActorId,
            Action = Pencil2.Domain.Common.AuditAction.Updated,
            EntityType = nameof(GradeRecord),
            EntityId = grade.Id.ToString(CultureInfo.InvariantCulture),
            CycleCode = request.CycleCode,
            Reason = confirmation.Reason,
            BeforeJson = AuditJson(request.ExpectedGrade, request.ExpectedAbsence),
            AfterJson = AuditJson(request.ProposedGrade, request.ProposedAbsence),
        };
    }

    internal AuditLogEntry Audit { get; }
    internal DateTime WriteTime => writeTime;

    internal static GradeCorrectionPlan Enter(Pencil2DbContext context, GradeRecord grade,
        PropertyValues persisted, GradeCorrectionRequest request, ConfirmedCorrection confirmation)
    {
        if (Ambient.Value is not null)
        {
            throw new InvalidOperationException("The grade correction does not match its confirmation.");
        }

        ConfirmedCorrectionMatching.RequireExactMatch(
            confirmation,
            GradeCorrection.For(request, request.CycleCode),
            request.Reason,
            "The grade correction does not match its confirmation.");

        var plan = new GradeCorrectionPlan(context, grade, persisted, request, confirmation);
        Ambient.Value = plan;
        return plan;
    }

    public static bool IsConfirmed(DbContext db, EntityEntry entry, ConfirmedCorrection correction)
    {
        GradeCorrectionPlan? plan = Ambient.Value;
        return plan is not null && ReferenceEquals(db, plan.context)
            && ReferenceEquals(correction, plan.confirmation)
            && ConfirmedCorrectionMatching.MatchesOperation(
                correction, GradeCorrection.For(plan.request, plan.request.CycleCode))
            && plan.Allows(entry);
    }

    private bool Allows(EntityEntry entry)
    {
        if (ReferenceEquals(entry.Entity, grade) && entry.State == EntityState.Modified)
        {
            foreach (var property in before.Properties)
            {
                if (!Equals(entry.OriginalValues[property.Name], before[property.Name]))
                {
                    return false;
                }
                object? expected = Expected(property.Name, writeTime);
                if (!Equals(entry.CurrentValues[property.Name], expected))
                {
                    return false;
                }
            }
            gradeValidated = true;
            return true;
        }

        if (ReferenceEquals(entry.Entity, Audit) && entry.State == EntityState.Added
            && entry.Property(nameof(AuditLogEntry.Id)).IsTemporary && Audit.Id == 0
            && MatchesAudit(Audit))
        {
            auditValidated = true;
            return true;
        }
        return false;
    }

    internal async Task RequireCompletedAsync(CancellationToken ct)
    {
        confirmation.RequireValid();
        if (!gradeValidated || !auditValidated)
        {
            throw new InvalidOperationException("The grade correction requires exactly one grade and audit effect.");
        }

        PropertyValues? storedGrade = await context.Entry(grade).GetDatabaseValuesAsync(ct);
        PropertyValues? storedAudit = await context.Entry(Audit).GetDatabaseValuesAsync(ct);
        if (storedGrade is null || storedAudit?.ToObject() is not AuditLogEntry audit
            || audit.Id != Audit.Id || !MatchesAudit(audit))
        {
            throw new InvalidOperationException("The grade correction evidence was not persisted exactly.");
        }
        DateTime stamped = (DateTime)storedGrade[nameof(GradeRecord.UpdatedAt)]!;
        if (stamped < writeTime || stamped > context.UtcNow)
        {
            throw new InvalidOperationException("The grade correction timestamp is invalid.");
        }
        foreach (var property in before.Properties)
        {
            if (!Equals(storedGrade[property.Name], Expected(property.Name, stamped)))
            {
                throw new InvalidOperationException("The persisted grade exceeds the confirmed correction.");
            }
        }
        confirmation.RequireValid();
    }

    private object? Expected(string property, DateTime timestamp) => property switch
    {
        nameof(GradeRecord.Grade) => request.ProposedGrade,
        nameof(GradeRecord.Absence) => request.ProposedAbsence,
        nameof(GradeRecord.UpdatedAt) => timestamp,
        _ => before[property],
    };

    private bool MatchesAudit(AuditLogEntry audit) =>
        audit.UtcAt == writeTime && audit.ActorUserId == confirmation.ActorId
        && audit.Action == Pencil2.Domain.Common.AuditAction.Updated
        && audit.EntityType == nameof(GradeRecord)
        && audit.EntityId == request.GradeId.ToString(CultureInfo.InvariantCulture)
        && audit.CycleCode == request.CycleCode && audit.Reason == confirmation.Reason
        && audit.BeforeJson == AuditJson(request.ExpectedGrade, request.ExpectedAbsence)
        && audit.AfterJson == AuditJson(request.ProposedGrade, request.ProposedAbsence);

    private string AuditJson(double? mark, string? absence) => JsonSerializer.Serialize(new
    {
        operation = GradeCorrection.Operation, request.SchoolYear, request.CycleCode, request.GradeId,
        request.StudentCode, request.Subject, request.SubjectCode, request.Assessment,
        request.Semester, request.Section, Grade = mark, Absence = absence,
    });

    public void Dispose()
    {
        if (ReferenceEquals(Ambient.Value, this))
        {
            Ambient.Value = null;
        }
    }
}
