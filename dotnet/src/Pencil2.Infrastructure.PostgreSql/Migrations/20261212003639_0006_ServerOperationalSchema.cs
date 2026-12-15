using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pencil2.Infrastructure.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class _0006_ServerOperationalSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                -- Frozen definitions from initdb/02. Build a temporary reference table to
                -- compare existing bootstrap tables without modifying their rows or grants.
                DO $adopt$
                DECLARE
                    spec record;
                    actual regclass;
                    expected regclass;
                BEGIN
                    FOR spec IN SELECT * FROM (VALUES
                        ('server_sessions', $ddl$
                            token_hash TEXT PRIMARY KEY,
                            user_id BIGINT NOT NULL,
                            user_name TEXT NOT NULL,
                            email TEXT NULL,
                            role TEXT NOT NULL,
                            allowed_cycles_json TEXT NOT NULL,
                            login_generation BIGINT NOT NULL,
                            created_at_utc TEXT NOT NULL,
                            absolute_expires_at_utc TEXT NOT NULL,
                            sliding_expires_at_utc TEXT NOT NULL
                        $ddl$),
                        ('server_user_session_generations', $ddl$
                            user_id BIGINT PRIMARY KEY,
                            latest_generation BIGINT NOT NULL,
                            min_valid_generation BIGINT NOT NULL,
                            updated_at_utc TEXT NOT NULL
                        $ddl$),
                        ('server_idempotency_outcomes', $ddl$
                            user_id BIGINT NOT NULL,
                            route_key TEXT NOT NULL,
                            operation_id TEXT NOT NULL,
                            request_hash TEXT NOT NULL,
                            is_in_flight BOOLEAN NOT NULL DEFAULT FALSE,
                            status_code INTEGER NOT NULL,
                            content_type TEXT NOT NULL,
                            response_body_json TEXT NOT NULL,
                            recorded_at_utc TEXT NOT NULL,
                            PRIMARY KEY (user_id, route_key, operation_id)
                        $ddl$),
                        ('server_config_state', $ddl$
                            id INTEGER PRIMARY KEY,
                            version BIGINT NOT NULL,
                            updated_at_utc TEXT NOT NULL
                        $ddl$),
                        ('server_import_leases', $ddl$
                            lease_id TEXT PRIMARY KEY,
                            attempt_id BIGINT NOT NULL,
                            fencing_token BIGINT NOT NULL,
                            actor_user_id BIGINT NOT NULL,
                            cycle_code TEXT NOT NULL,
                            school_year TEXT NOT NULL,
                            target_kind TEXT NOT NULL,
                            status TEXT NOT NULL,
                            acquired_at_utc TEXT NOT NULL,
                            last_heartbeat_at_utc TEXT NOT NULL,
                            expires_at_utc TEXT NOT NULL,
                            released_at_utc TEXT NULL
                        $ddl$),
                        ('server_import_attempt_fences', $ddl$
                            attempt_id BIGINT PRIMARY KEY,
                            highest_fencing_token BIGINT NOT NULL,
                            marked_interrupted BOOLEAN NOT NULL DEFAULT FALSE,
                            updated_at_utc TEXT NOT NULL
                        $ddl$),
                        ('server_staged_uploads', $ddl$
                            upload_id TEXT PRIMARY KEY,
                            actor_user_id BIGINT NOT NULL,
                            session_token_hash TEXT NOT NULL,
                            cycle_code TEXT NOT NULL,
                            school_year TEXT NOT NULL,
                            target_kind TEXT NOT NULL,
                            original_file_name TEXT NOT NULL,
                            content_sha256 TEXT NOT NULL,
                            size_bytes BIGINT NOT NULL,
                            storage_relative_path TEXT NOT NULL,
                            created_at_utc TEXT NOT NULL,
                            expires_at_utc TEXT NOT NULL,
                            consumed BOOLEAN NOT NULL DEFAULT FALSE
                        $ddl$)
                    ) AS definitions(table_name, columns_sql)
                    LOOP
                        EXECUTE format('CREATE TEMP TABLE %I (%s) ON COMMIT DROP',
                                       'expected_' || spec.table_name, spec.columns_sql);
                        expected := to_regclass('pg_temp.expected_' || spec.table_name);
                        EXECUTE format('CREATE TABLE IF NOT EXISTS public.%I (%s)',
                                       spec.table_name, spec.columns_sql);
                        actual := to_regclass('public.' || spec.table_name);

                        IF NOT EXISTS (SELECT FROM pg_class WHERE oid = actual AND relkind = 'r' AND relpersistence = 'p')
                           OR EXISTS (
                               SELECT 1
                               FROM pg_attribute a
                               LEFT JOIN pg_attrdef d ON d.adrelid = a.attrelid AND d.adnum = a.attnum
                               WHERE a.attrelid IN (actual, expected) AND a.attnum > 0 AND NOT a.attisdropped
                               GROUP BY a.attname, a.atttypid, a.atttypmod, a.attnotnull, a.attcollation,
                                        a.attidentity, a.attgenerated, pg_get_expr(d.adbin, d.adrelid)
                               HAVING count(*) <> 2
                           )
                           OR (SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = actual AND contype = 'p')
                              IS DISTINCT FROM
                              (SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = expected AND contype = 'p')
                        THEN
                            RAISE EXCEPTION 'Incompatible operational table: %', spec.table_name;
                        END IF;
                    END LOOP;
                END
                $adopt$;

                CREATE INDEX IF NOT EXISTS ix_server_sessions_user_id ON public.server_sessions (user_id);
                CREATE INDEX IF NOT EXISTS ix_server_import_leases_attempt_status ON public.server_import_leases (attempt_id, status);
                CREATE INDEX IF NOT EXISTS ix_server_staged_uploads_actor_session ON public.server_staged_uploads (actor_user_id, session_token_hash);

                DO $indexes$
                DECLARE
                    spec record;
                BEGIN
                    FOR spec IN SELECT * FROM (VALUES
                        ('ix_server_sessions_user_id', 'server_sessions', 'user_id'),
                        ('ix_server_import_leases_attempt_status', 'server_import_leases', 'attempt_id, status'),
                        ('ix_server_staged_uploads_actor_session', 'server_staged_uploads', 'actor_user_id, session_token_hash')
                    ) AS definitions(index_name, table_name, keys)
                    LOOP
                        IF NOT EXISTS (
                            SELECT FROM pg_index i
                            WHERE i.indexrelid = to_regclass('public.' || spec.index_name)
                              AND i.indrelid = to_regclass('public.' || spec.table_name)
                              AND i.indisvalid AND i.indisready AND NOT i.indisunique
                              AND pg_get_indexdef(i.indexrelid) LIKE '% USING btree (' || spec.keys || ')'
                        ) THEN
                            RAISE EXCEPTION 'Incompatible operational index: %', spec.index_name;
                        END IF;
                    END LOOP;
                END
                $indexes$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // These tables may predate migration history. A downgrade relinquishes
            // version tracking but must never remove sessions, outcomes or leases.
        }
    }
}
