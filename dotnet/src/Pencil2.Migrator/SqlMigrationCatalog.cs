namespace Pencil2.Migrator;

/// <summary>Catalog expectations for DDL that EF exposes only as SqlOperation.</summary>
internal static class SqlMigrationCatalog
{
    internal const string OwnerMigration = "20261212003545_0005_StudentRecordOwnership";
    internal const string OperationalMigration = "20261212003639_0006_ServerOperationalSchema";
    internal const string FourSchoolRolesMigration = "20261212031322_0007_FourSchoolRoles";

    internal static void AddOwnerObjects(HashSet<SchemaObject> objects)
    {
        foreach (string table in new[] { "grades", "absences", "absence_days" })
        {
            objects.Add(new(SchemaObjectKind.Constraint, $"fk_{table}_annual_owner", table));
        }

        objects.Add(new(SchemaObjectKind.Function, "pencil2_grade_code_revision", null));
        objects.Add(new(SchemaObjectKind.Trigger, "grade_code_revision", "grades"));
    }

    internal static void AddOperationalObjects(HashSet<SchemaObject> objects)
    {
        AddTable(objects, "server_sessions",
            "token_hash user_id user_name email role allowed_cycles_json login_generation created_at_utc absolute_expires_at_utc sliding_expires_at_utc");
        AddTable(objects, "server_user_session_generations",
            "user_id latest_generation min_valid_generation updated_at_utc");
        AddTable(objects, "server_idempotency_outcomes",
            "user_id route_key operation_id request_hash is_in_flight status_code content_type response_body_json recorded_at_utc");
        AddTable(objects, "server_config_state",
            "id version updated_at_utc");
        AddTable(objects, "server_import_leases",
            "lease_id attempt_id fencing_token actor_user_id cycle_code school_year target_kind status acquired_at_utc last_heartbeat_at_utc expires_at_utc released_at_utc");
        AddTable(objects, "server_import_attempt_fences",
            "attempt_id highest_fencing_token marked_interrupted updated_at_utc");
        AddTable(objects, "server_staged_uploads",
            "upload_id actor_user_id session_token_hash cycle_code school_year target_kind original_file_name content_sha256 size_bytes storage_relative_path created_at_utc expires_at_utc consumed");

        objects.Add(new(SchemaObjectKind.Index, "ix_server_sessions_user_id", "server_sessions"));
        objects.Add(new(SchemaObjectKind.Index, "ix_server_import_leases_attempt_status", "server_import_leases"));
        objects.Add(new(SchemaObjectKind.Index, "ix_server_staged_uploads_actor_session", "server_staged_uploads"));
    }

    internal static void AddFourSchoolRolesObjects(HashSet<SchemaObject> objects)
    {
        // 0007 also adds these through EF operations; registering them here lets the
        // preflight/data-rewrite/session-invalidation SqlOperations stay catalogued
        // to this migration only. Unrelated SqlOperations remain unsupported.
        objects.Add(new(SchemaObjectKind.Column, "full_name", "users"));
        objects.Add(new(SchemaObjectKind.Column, "revision", "users"));
        objects.Add(new(SchemaObjectKind.Constraint, "CK_users_role", "users"));
    }

    internal static void AddTenantSessionObjects(HashSet<SchemaObject> objects)
    {
        objects.Add(new(SchemaObjectKind.Column, "tenant_id", "server_sessions"));
        objects.Add(new(SchemaObjectKind.Column, "access_generation", "server_sessions"));
        AddTable(objects, "server_password_change_references",
            "reference_hash tenant_id user_id created_at_utc expires_at_utc consumed_at_utc");
    }

    internal static void AddDirectorLicenseSessionObjects(HashSet<SchemaObject> objects)
    {
        objects.Add(new(SchemaObjectKind.Column, "assignment_id", "server_sessions"));
        objects.Add(new(SchemaObjectKind.Column, "assignment_version", "server_sessions"));
        objects.Add(new(SchemaObjectKind.Constraint, "ck_server_sessions_assignment_pair", "server_sessions"));
        objects.Add(new(SchemaObjectKind.Constraint, "ck_server_sessions_assignment_version", "server_sessions"));
        objects.Add(new(SchemaObjectKind.Index, "ix_server_sessions_assignment", "server_sessions"));

        objects.Add(new(SchemaObjectKind.Column, "director_account_id", "users"));
        objects.Add(new(SchemaObjectKind.Column, "is_personally_managed_director", "users"));
        objects.Add(new(SchemaObjectKind.Constraint, "CK_users_director_account_id", "users"));
        objects.Add(new(SchemaObjectKind.Constraint, "CK_users_personally_managed_director", "users"));
        objects.Add(new(SchemaObjectKind.Index, "ix_users_director_account_id", "users"));

        AddTable(objects, "office_binding_suspensions",
            "binding_id assignment_id assignment_version suspended_at_utc suspension_reason previous_status reapproved_at_utc reapproved_by_user_id reapproved_assignment_id");
        objects.Add(new(SchemaObjectKind.Constraint, "ck_office_binding_suspensions_assignment_version", "office_binding_suspensions"));
        objects.Add(new(SchemaObjectKind.Constraint, "ck_office_binding_suspensions_ids", "office_binding_suspensions"));
        objects.Add(new(SchemaObjectKind.Constraint, "ck_office_binding_suspensions_reason", "office_binding_suspensions"));
        objects.Add(new(SchemaObjectKind.Constraint, "ck_office_binding_suspensions_previous_status", "office_binding_suspensions"));
        objects.Add(new(SchemaObjectKind.Constraint, "ck_office_binding_suspensions_reapprove_pair", "office_binding_suspensions"));
        objects.Add(new(SchemaObjectKind.Constraint, "ck_office_binding_suspensions_reapprove_ids", "office_binding_suspensions"));
        objects.Add(new(SchemaObjectKind.Index, "ix_office_binding_suspensions_assignment", "office_binding_suspensions"));
        objects.Add(new(SchemaObjectKind.Index, "ix_office_binding_suspensions_pending", "office_binding_suspensions"));
    }

    private static void AddTable(HashSet<SchemaObject> objects, string table, string columns)
    {
        objects.Add(new(SchemaObjectKind.Table, table, null));
        objects.Add(new(SchemaObjectKind.Constraint, table + "_pkey", table));
        objects.Add(new(SchemaObjectKind.Index, table + "_pkey", table));
        foreach (string column in columns.Split(' '))
        {
            objects.Add(new(SchemaObjectKind.Column, column, table));
        }
    }
}
