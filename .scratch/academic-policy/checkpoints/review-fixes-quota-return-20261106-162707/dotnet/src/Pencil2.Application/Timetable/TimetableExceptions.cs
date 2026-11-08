namespace Pencil2.Application.Timetable;

/// <summary>
/// Thrown when a slot key cannot be normalized or is outside the supported range (H1..H4, legacy H1..H8).
/// </summary>
public class TimetableSlotException : Exception
{
    public TimetableSlotException(string message) : base(message)
    {
    }

    public TimetableSlotException(string message, Exception innerException) : base(message, innerException)
    {
    }
}

/// <summary>
/// Thrown when an activity span violates half-day constraints (duration &lt;= 0, overflow past H4, crossing midday, or jumping days).
/// </summary>
public class TimetableSpanException : Exception
{
    public TimetableSpanException(string message) : base(message)
    {
    }

    public TimetableSpanException(string message, Exception innerException) : base(message, innerException)
    {
    }
}

/// <summary>
/// Thrown when a timetable document cannot be parsed, deserialized, or validated.
/// </summary>
public class TimetableDocumentException : Exception
{
    public TimetableDocumentException(string message) : base(message)
    {
    }

    public TimetableDocumentException(string message, Exception innerException) : base(message, innerException)
    {
    }
}

/// <summary>
/// Thrown when optimistic concurrency checks fail on a timetable document (revision or generation ID mismatch).
/// </summary>
public class TimetableConcurrencyException : Exception
{
    public string? SchoolYear { get; }
    public string? CycleCode { get; }
    public int? ExpectedRevision { get; }
    public int? ActualRevision { get; }
    public string? ExpectedGenerationId { get; }
    public string? ActualGenerationId { get; }

    public TimetableConcurrencyException(string message) : base(message)
    {
    }

    public TimetableConcurrencyException(string message, Exception innerException) : base(message, innerException)
    {
    }

    public TimetableConcurrencyException(
        string message,
        string? schoolYear = null,
        string? cycleCode = null,
        int? expectedRevision = null,
        int? actualRevision = null,
        string? expectedGenerationId = null,
        string? actualGenerationId = null)
        : base(message)
    {
        SchoolYear = schoolYear;
        CycleCode = cycleCode;
        ExpectedRevision = expectedRevision;
        ActualRevision = actualRevision;
        ExpectedGenerationId = expectedGenerationId;
        ActualGenerationId = actualGenerationId;
    }
}

/// <summary>
/// Thrown when timetable audit recording fails inside a transaction, forcing rollback.
/// </summary>
public class TimetableAuditRollbackException : Exception
{
    public TimetableAuditRollbackException(string message) : base(message)
    {
    }

    public TimetableAuditRollbackException(string message, Exception innerException) : base(message, innerException)
    {
    }
}

/// <summary>
/// Thrown when grade reassignment preview re-validation fails inside the transaction
/// (e.g. record identities or expected teacher drifted since preview, requiring renewed review).
/// </summary>
public class GradeReassignmentConcurrencyException : TimetableConcurrencyException
{
    public GradeReassignmentConcurrencyException(string message) : base(message)
    {
    }

    public GradeReassignmentConcurrencyException(string message, Exception innerException) : base(message, innerException)
    {
    }
}

/// <summary>
/// Thrown when grade reassignment fails due to write failure or rule validation error,
/// forcing complete rollback of the timetable save transaction.
/// </summary>
public class GradeReassignmentRollbackException : Exception
{
    public GradeReassignmentRollbackException(string message) : base(message)
    {
    }

    public GradeReassignmentRollbackException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
