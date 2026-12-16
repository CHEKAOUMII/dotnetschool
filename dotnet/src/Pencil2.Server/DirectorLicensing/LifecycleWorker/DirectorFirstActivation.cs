using Pencil2.Infrastructure.Data;
using Npgsql;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>
/// Links the first director of a newly provisioned database. Existing schools, rollovers
/// and successors require their separate reviewed workflows. No local credential is minted.
/// </summary>
internal static class DirectorFirstActivation
{
    private const string Candidates = """
        SELECT a.id, a.director_id, a.tenant_id, d.full_name, a.version, r.revision
        FROM director.assignments a
        JOIN director.accounts d ON d.id=a.director_id
        JOIN director.invitations i ON i.assignment_id=a.id AND i.tenant_id=a.tenant_id
          AND i.expected_director_id=a.director_id AND i.consumed_by=a.director_id AND i.status='Consumed'
        JOIN director.provisioning_operations o ON o.school_request_id=i.school_request_id
          AND o.tenant_id=a.tenant_id AND o.director_id=a.director_id AND o.status='Completed'
        JOIN director.school_requests q ON q.id=i.school_request_id AND q.kind='NewSchool'
          AND q.status='Completed' AND q.tenant_id=a.tenant_id AND q.director_id=a.director_id
        JOIN director.school_profiles p ON p.tenant_id=a.tenant_id AND p.school_code=q.school_code
        JOIN registry.routing r ON r.tenant_id=a.tenant_id AND r.status IN ('Provisioning','AwaitingActivation')
          AND r.school_code_normalized=p.school_code
        JOIN director.licenses l ON l.director_id=a.director_id
        WHERE a.status='Verified' AND a.local_user_id IS NULL AND a.ends_at IS NULL
          AND a.starts_at <= @now AND d.status='Active' AND d.verified_at IS NOT NULL
          AND l.kind='Paid' AND l.starts_at <= @now AND l.ends_at > @now
          AND NOT EXISTS (SELECT 1 FROM director.archives ar WHERE ar.tenant_id=a.tenant_id)
          AND NOT EXISTS (SELECT 1 FROM director.entitlement_sources s WHERE s.tenant_id=a.tenant_id)
          AND NOT EXISTS (SELECT 1 FROM registry.tenant_subscriptions s WHERE s.tenant_id=a.tenant_id)
          AND NOT EXISTS (SELECT 1 FROM director.assignments other
            WHERE other.id <> a.id AND (other.tenant_id=a.tenant_id OR
              (other.director_id=a.director_id AND other.status IN ('Active','Ending'))))
        """;

    private sealed record Candidate(Guid Assignment, Guid Director, Guid Tenant, string Name, long Version, long RouteRevision);

    internal static async Task<int> RunAsync(NpgsqlDataSource registry,
        Func<Guid, CancellationToken, Task<NpgsqlDataSource?>> resolve, TimeProvider clock, CancellationToken ct)
    {
        var rows = new List<Candidate>();
        await using (NpgsqlCommand scan = registry.CreateCommand(Candidates + " ORDER BY a.id LIMIT 100"))
        {
            scan.Parameters.AddWithValue("now", clock.GetUtcNow());
            await using NpgsqlDataReader reader = await scan.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                rows.Add(new(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetString(3),
                    reader.GetInt64(4), reader.GetInt64(5)));
            }
        }

        int activated = 0;
        foreach (Candidate row in rows)
        {
            NpgsqlDataSource school = await resolve(row.Tenant, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException("FirstActivationDestinationUnavailable");
            // A retry after a registry failure finds this same passwordless row. It
            // cannot open a session until the registry has committed the granting link.
            long user = await EnsurePasswordlessUserAsync(school, row.Assignment, row.Director,
                row.Name, clock.GetUtcNow(), ct).ConfigureAwait(false);
            await using NpgsqlConnection connection = await registry.OpenConnectionAsync(ct).ConfigureAwait(false);
            await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
            await using (var check = new NpgsqlCommand(Candidates + """
                 AND a.id=@assignment AND a.version=@version AND r.revision=@route
                 AND a.director_id=@director AND a.tenant_id=@tenant
                 FOR UPDATE OF a,d,l,r
                """, connection, transaction))
            {
                check.Parameters.AddWithValue("assignment", row.Assignment);
                check.Parameters.AddWithValue("director", row.Director);
                check.Parameters.AddWithValue("tenant", row.Tenant);
                check.Parameters.AddWithValue("route", row.RouteRevision);
                check.Parameters.AddWithValue("version", row.Version);
                check.Parameters.AddWithValue("now", clock.GetUtcNow());
                if (await check.ExecuteScalarAsync(ct).ConfigureAwait(false) is null)
                {
                    continue;
                }
            }

            await using var activate = new NpgsqlCommand("""
                INSERT INTO director.entitlement_sources(tenant_id, mode) VALUES (@tenant,'Shadow');
                UPDATE director.assignments SET local_user_id=@local, status='Active', version=version+1
                    WHERE id=@assignment;
                UPDATE director.entitlement_sources SET mode='Personal', switched_at=@now,
                    migration_operation_id=@assignment WHERE tenant_id=@tenant AND mode='Shadow';
                UPDATE registry.tenants SET status='Active' WHERE tenant_id=@tenant
                    AND status IN ('Provisioning','AwaitingActivation');
                INSERT INTO director.events(id, actor_id, resource_id, kind, occurred_at)
                    VALUES (@event,@director,@assignment,'FirstSchoolActivated',@now);
                """, connection, transaction);
            activate.Parameters.AddWithValue("assignment", row.Assignment);
            activate.Parameters.AddWithValue("director", row.Director);
            activate.Parameters.AddWithValue("tenant", row.Tenant);
            activate.Parameters.AddWithValue("local", user);
            activate.Parameters.AddWithValue("now", clock.GetUtcNow());
            activate.Parameters.AddWithValue("event", Guid.NewGuid());
            await activate.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            activated++;
        }

        return activated;
    }

    internal static async Task<long> EnsurePasswordlessUserAsync(NpgsqlDataSource school, Guid assignment, Guid director, string name,
        DateTimeOffset now, CancellationToken ct)
    {
        await using NpgsqlConnection connection = await school.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using var command = new NpgsqlCommand("""
            SELECT pg_advisory_xact_lock(hashtextextended(@name,0));
            INSERT INTO public.users(name, full_name, role, password_hash, disabled, must_change_password,
                    director_account_id, is_personally_managed_director, revision, created_at)
                SELECT @name,@full,'directeur',NULL,false,false,@director,true,1,@created
                WHERE NOT EXISTS (SELECT 1 FROM public.users);
            SELECT id FROM public.users
                WHERE director_account_id=@director AND name=@name AND role='directeur'
                  AND is_personally_managed_director AND NOT disabled AND password_hash IS NULL
                  AND NOT EXISTS (SELECT 1 FROM public.users WHERE name<>@name)
                FOR UPDATE;
            """, connection, transaction);
        command.Parameters.AddWithValue("name", "director-" + assignment.ToString("N"));
        command.Parameters.AddWithValue("full", name);
        command.Parameters.AddWithValue("director", director);
        command.Parameters.AddWithValue("created", UtcTextValueConverter.ToText(now.UtcDateTime));
        long user;
        await using (NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            if (!await reader.NextResultAsync(ct).ConfigureAwait(false) ||
                !await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                throw new InvalidOperationException("FirstActivationRequiresEmptySchool");
            }

            user = reader.GetInt64(0);
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return user;
    }
}
