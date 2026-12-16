-- Stage 16 (beneficiaries dashboard): read indexes only.
-- No new tables: the dashboard reads the shared director.* registry tables
-- (school_profiles, school_requests, assignments, licenses, license_ledger,
-- trials, archives) owned by the parent core schema. Every statement here is
-- idempotent and backs the parameterized WHERE/GROUP BY shapes used by
-- BeneficiariesQueryService.

create index if not exists beneficiaries_profiles_geography_idx
    on director.school_profiles (academy, directorate, commune, school_name);
create index if not exists beneficiaries_profiles_code_idx
    on director.school_profiles (school_code);
create index if not exists beneficiaries_assignments_tenant_status_idx
    on director.assignments (tenant_id, status, director_id);
create index if not exists beneficiaries_trials_tenant_status_idx
    on director.trials (tenant_id, status, starts_at);
create index if not exists beneficiaries_archives_tenant_purge_idx
    on director.archives (tenant_id, purge_at);
create index if not exists beneficiaries_ledger_director_kind_idx
    on director.license_ledger (director_id, kind, starts_at);
create index if not exists beneficiaries_school_requests_tenant_created_idx
    on director.school_requests (tenant_id, created_at desc);
