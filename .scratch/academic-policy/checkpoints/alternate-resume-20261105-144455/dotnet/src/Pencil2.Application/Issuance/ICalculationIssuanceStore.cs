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
    /// Updates status to submitted after successful submission to the printer queue.
    /// </summary>
    Task MarkSubmittedAsync(int id, string? destination, CancellationToken ct = default);

    /// <summary>
    /// Updates status to cancelled when user cancels the print dialog.
    /// </summary>
    Task MarkCancelledAsync(int id, CancellationToken ct = default);

    /// <summary>
    /// Updates status to failed when printer throws or prints fails.
    /// </summary>
    Task MarkFailedAsync(int id, string failureReason, CancellationToken ct = default);

    Task<CalculationIssuanceRecord?> GetByIdAsync(int id, CancellationToken ct = default);

    Task<CalculationIssuanceRecord?> GetByIdAsync(int id, string? cycleCode, CancellationToken ct = default) =>
        GetByIdAsync(id, ct);

    Task<CalculationIssuanceRecord?> GetByKeyAsync(string issuanceKey, CancellationToken ct = default);

    Task<CalculationIssuanceRecord?> GetByKeyAsync(string issuanceKey, string? cycleCode, CancellationToken ct = default) =>
        GetByKeyAsync(issuanceKey, ct);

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
}
