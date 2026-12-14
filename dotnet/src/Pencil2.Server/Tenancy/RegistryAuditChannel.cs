using Npgsql;

namespace Pencil2.Server.Tenancy;

/// <summary>
/// Audits denied administrative commands on a separate append-only connection.
/// The caller retains its own database permissions. Never copy SQL or error
/// details into the audit trail, or enlist the writer in the rejected transaction.
/// </summary>
internal sealed class RegistryAuditChannel(NpgsqlDataSource appender)
{
    internal enum Change { Update, Delete, Truncate }

    internal async Task<int> ExecuteAsync(NpgsqlCommand command, Guid operationId, Guid tenantId,
        Change change, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        var connection = command.Connection ?? throw new InvalidOperationException("Missing registry session.");
        await using var identify = connection.CreateCommand();
        identify.CommandText = "SELECT session_user::text";
        identify.Transaction = command.Transaction;
        string actor = await identify.ExecuteScalarAsync(ct).ConfigureAwait(false) as string
            ?? throw new InvalidOperationException("Missing registry actor.");
        try
        {
            return await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.InsufficientPrivilege)
        {
            using var independent = new System.Transactions.TransactionScope(
                System.Transactions.TransactionScopeOption.Suppress, System.Transactions.TransactionScopeAsyncFlowOption.Enabled);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await using var append = appender.CreateCommand("""
                INSERT INTO registry.audit_events
                    (operation_id, tenant_id, actor, action, reason, outcome, error_code)
                VALUES ($1, $2, $3, $4, 'RegistryAccessDenied', 'Denied', $5)
                """);
            append.Parameters.AddWithValue(operationId);
            append.Parameters.AddWithValue(tenantId);
            append.Parameters.AddWithValue(actor);
            append.Parameters.AddWithValue(change.ToString());
            append.Parameters.AddWithValue(error.SqlState);
            await append.ExecuteNonQueryAsync(deadline.Token).ConfigureAwait(false);
            independent.Complete();
            throw;
        }
    }
}
