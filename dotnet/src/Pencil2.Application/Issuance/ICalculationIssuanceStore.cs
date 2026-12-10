using Pencil2.Domain.Issuance;

namespace Pencil2.Application.Issuance;

/// <summary>
/// Persistence store for durable academic calculation issuance records.
/// </summary>
public interface ICalculationIssuanceStore
{
    /// <summary>
    /// Persists preparation of an issuance record before invoking the external printer.
    /// </summary>
    Task<CalculationIssuanceRecord> PrepareAsync(CalculationIssuanceRecord record, CancellationToken ct = default);

    /// <summary>
    /// Records submission after the printer queue accepts the document. An exact
    /// terminal repeat returns the stored outcome; a different terminal request conflicts.
    /// </summary>
    Task<CalculationIssuanceRecord> MarkSubmittedAsync(
        int id,
        string? destination,
        CancellationToken ct = default);

    /// <summary>
    /// Records cancellation when the user cancels the print dialog. An exact repeat
    /// returns the stored outcome.
    /// </summary>
    Task<CalculationIssuanceRecord> MarkCancelledAsync(int id, CancellationToken ct = default);

    /// <summary>
    /// Records a printer failure. An exact repeat with the same reason returns the
    /// stored outcome.
    /// </summary>
    Task<CalculationIssuanceRecord> MarkFailedAsync(
        int id,
        string failureReason,
        CancellationToken ct = default);

    Task<CalculationIssuanceRecord?> GetByIdAsync(int id, CancellationToken ct = default);

    Task<CalculationIssuanceRecord?> GetByIdAsync(int id, string? cycleCode, CancellationToken ct = default) =>
        GetByIdAsync(id, ct);

    Task<CalculationIssuanceRecord?> GetByKeyAsync(string issuanceKey, CancellationToken ct = default);

    Task<CalculationIssuanceRecord?> GetByKeyAsync(string issuanceKey, string? cycleCode, CancellationToken ct = default) =>
        GetByKeyAsync(issuanceKey, ct);

    /// <summary>
    /// Actor-authorized read by identifier. The actor's cycle scope is enforced;
    /// a non-null <paramref name="expectedCycleCode"/> must match the actor cycle
    /// and the stored record cycle. Unauthenticated or mismatched calls return null.
    /// </summary>
    Task<CalculationIssuanceRecord?> AuthorizedGetByIdAsync(
        int id,
        Auth.ActorContext? actor,
        string? expectedCycleCode = null,
        CancellationToken ct = default);

    /// <summary>
    /// Actor-authorized read by issuance key. Enforces the actor cycle boundary;
    /// returns null when the caller is not entitled to the record's cycle.
    /// </summary>
    Task<CalculationIssuanceRecord?> AuthorizedGetByKeyAsync(
        string issuanceKey,
        Auth.ActorContext? actor,
        string? expectedCycleCode = null,
        CancellationToken ct = default);

    /// <summary>
    /// Actor-authorized historical list. Enforces the actor cycle boundary;
    /// returns an empty list when the caller is not entitled.
    /// </summary>
    Task<IReadOnlyList<CalculationIssuanceRecord>> AuthorizedListByStudentAsync(
        string studentCode,
        Auth.ActorContext? actor,
        string? documentSchoolYear = null,
        CancellationToken ct = default);

    /// <summary>
    /// Returns historical issuance records for a student, ordered by preparation date descending.
    /// </summary>
    Task<IReadOnlyList<CalculationIssuanceRecord>> ListByStudentAsync(
        string studentCode,
        string? documentSchoolYear = null,
        CancellationToken ct = default);

    /// <summary>
    /// Returns historical issuance records for a student scoped to an authorized education cycle.
    /// </summary>
    Task<IReadOnlyList<CalculationIssuanceRecord>> ListByStudentAsync(
        string studentCode,
        string? cycleCode,
        string? documentSchoolYear,
        CancellationToken ct = default) =>
        ListByStudentAsync(studentCode, documentSchoolYear, ct);

    /// <summary>
    /// Prepares an issuance record only when the actor is entitled to write to the
    /// record's cycle. Delegates to <see cref="PrepareAsync"/> after the boundary check.
    /// </summary>
    Task<CalculationIssuanceRecord> AuthorizedPrepareAsync(
        CalculationIssuanceRecord record,
        Auth.ActorContext? actor,
        CancellationToken ct = default) =>
        PrepareAsync(record, ct);

    /// <summary>
    /// Marks submitted only when the actor is entitled to the record's cycle.
    /// </summary>
    Task<CalculationIssuanceRecord> AuthorizedMarkSubmittedAsync(
        int id,
        string? destination,
        Auth.ActorContext? actor,
        CancellationToken ct = default) =>
        MarkSubmittedAsync(id, destination, ct);

    /// <summary>
    /// Marks cancelled only when the actor is entitled to the record's cycle.
    /// </summary>
    Task<CalculationIssuanceRecord> AuthorizedMarkCancelledAsync(
        int id,
        Auth.ActorContext? actor,
        CancellationToken ct = default) =>
        MarkCancelledAsync(id, ct);

    /// <summary>
    /// Marks failed only when the actor is entitled to the record's cycle.
    /// </summary>
    Task<CalculationIssuanceRecord> AuthorizedMarkFailedAsync(
        int id,
        string failureReason,
        Auth.ActorContext? actor,
        CancellationToken ct = default) =>
        MarkFailedAsync(id, failureReason, ct);
}
