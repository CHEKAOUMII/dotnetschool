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
}
