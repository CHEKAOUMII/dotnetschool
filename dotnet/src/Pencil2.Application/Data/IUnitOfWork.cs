namespace Pencil2.Application.Data;

/// <summary>
/// Application-level transaction boundary. Repositories lease the unit's context
/// while work runs inside <see cref="ExecuteAsync"/>, so several writes commit or
/// roll back together. Nested calls join the outer unit.
/// </summary>
public interface IUnitOfWork
{
    /// <summary>
    /// Runs <paramref name="work"/> in a transaction and commits when it completes.
    /// The transaction rolls back when the work throws. A nested call runs in the
    /// outer transaction and never commits it.
    /// </summary>
    Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default);

    /// <summary>Result-returning overload of <see cref="ExecuteAsync(Func{CancellationToken, Task}, CancellationToken)"/>.</summary>
    Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default);

    /// <summary>
    /// Reserves a SQLite write transaction (<c>BEGIN IMMEDIATE</c>) before <paramref name="work"/> runs.
    /// A nested call joins the transaction already open. Other implementations may run the ordinary unit.
    /// </summary>
    Task<T> ExecuteImmediateAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default)
        => ExecuteAsync(work, ct);
}

/// <summary>
/// Reports whether the latest top-level <see cref="IUnitOfWork.ExecuteAsync"/> rolled
/// its data transaction back. A unit that does not implement this leaves a save
/// failure unverified: the attempt stays <c>Started</c> and its outcome is unconfirmed.
/// The flag is meaningful only after <c>ExecuteAsync</c> has thrown and returned.
/// </summary>
public interface IDataTransactionObservation
{
    bool LastDataTransactionRolledBack { get; }
}
