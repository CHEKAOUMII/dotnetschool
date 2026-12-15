<#
.SYNOPSIS
    O08 (multi-school spec 3.5 / batch 11): rebuild roles, owners, grants and
    connection limits on a brand-new EMPTY PostgreSQL 19 cluster for the
    Windows lab, then prove grant parity and fail-closed routing.

.DESCRIPTION
    Synthetic lab data only. The cluster listens on 127.0.0.1 only; pg_hba
    contains loopback lines and nothing else. Generated role passwords are
    written once to secrets\lab-role-passwords.json under the lab root
    (outside the data directory and outside any archive), with the ACL
    restricted to the current user. Passwords are never printed, never put
    on a command line (SQL travels over stdin), and never written to the
    manifest or the log.

    Phase order is the contract (spec 3.1): roles are rebuilt FIRST, each
    database starts closed (PUBLIC revoked including CONNECT, no login role
    granted), objects and their grants are applied, and only then is CONNECT
    granted to the specific runtime role. For a real restored destination the
    same order applies: rebuild roles on the empty cluster, restore into a
    database that still has no runtime CONNECT grants, re-apply object
    grants, compare the parity manifest, and only then open routing.

    The schema created here is a lab skeleton (registry tenants/routing/
    audit plus school_identity and probe tables). Production schema comes
    from RegistrySchema.MigrateAsync and the EF migrations via Pencil2.Migrator;
    this script proves the role/grant/cluster rebuild around any schema.
    pg_dump --schema-only --no-owner --no-privileges files are emitted for
    diffing, but they are NOT the parity evidence: the manifest's parity
    section (roles, database ACLs, per-table ACLs, default ACLs, hashed) is.

.PARAMETER PgBin
    PostgreSQL 19 bin directory. Defaults to $env:PENCIL2_PG19_BIN, then the
    coordinator-verified temp install, then initdb.exe on PATH.

.PARAMETER LabRoot
    Lab directory. Must be inside the user temp directory and is refused
    otherwise. Contains data\, secrets\, manifests\ and work\.

.PARAMETER Port
    Loopback port for the lab cluster (default 55432).

.PARAMETER ReuseExisting
    Re-run every phase idempotently against the lab cluster this script
    already initialized (roles/objects/grants converge; secrets file is
    reused). Without it, an existing data directory is refused.

.PARAMETER StopAtEnd
    Stop the lab cluster when finished. Default leaves it running for
    coordinator probes (stop with pg_ctl -D <LabRoot>\data stop).
#>
[CmdletBinding()]
param(
    [string]$PgBin,
    [string]$LabRoot,
    [int]$Port = 55432,
    [switch]$ReuseExisting,
    [switch]$StopAtEnd,
    [string]$ClusterId = 'pencil2-o08-lab'
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false

$script:AdminUser = 'pencil2_lab_admin'
$script:ProbeResults = [System.Collections.Generic.List[object]]::new()
$script:PreviousPgPassword = $env:PGPASSWORD

function Write-LabLog {
    param([Parameter(Mandatory)][string]$Message)
    Write-Host ("[{0}] {1}" -f (Get-Date -Format 'yyyy-MM-ddTHH:mm:ssZ'), $Message)
}

function New-LabPassword {
    $bytes = [System.Security.Cryptography.RandomNumberGenerator]::GetBytes(32)
    $text = [Convert]::ToBase64String($bytes).Replace('+', '-').Replace('/', '_').Replace('=', '')
    return $text.Substring(0, 40)
}

function Resolve-PgBin {
    param([string]$Requested)
    $candidates = @()
    if (-not [string]::IsNullOrWhiteSpace($Requested)) { $candidates += $Requested }
    if (-not [string]::IsNullOrWhiteSpace($env:PENCIL2_PG19_BIN)) { $candidates += $env:PENCIL2_PG19_BIN }
    $candidates += 'C:\Users\cheka\AppData\Local\Temp\pencil2-phase6-pg19-30252879f72d4f5fa252ed9a36f34a5d\pgsql\bin'
    $initdbOnPath = Get-Command 'initdb.exe' -ErrorAction SilentlyContinue
    if ($null -ne $initdbOnPath) { $candidates += (Split-Path -Parent $initdbOnPath.Source) }

    foreach ($candidate in $candidates) {
        if ([string]::IsNullOrWhiteSpace($candidate)) { continue }
        $ok = @('initdb.exe', 'pg_ctl.exe', 'psql.exe', 'pg_dump.exe', 'pg_isready.exe', 'postgres.exe') |
            ForEach-Object { Test-Path -LiteralPath (Join-Path $candidate $_) }
        if ($ok -notcontains $false) { return $candidate }
    }
    throw 'PostgreSQL 19 binaries not found. Pass -PgBin or set PENCIL2_PG19_BIN.'
}

function Invoke-LabPsql {
    param(
        [Parameter(Mandatory)][string]$User,
        [Parameter(Mandatory)][string]$Database,
        [string]$Sql,
        [string]$SqlFile,
        [Parameter(Mandatory)][string]$Password
    )
    $previous = $env:PGPASSWORD
    try {
        $env:PGPASSWORD = $Password
        $arguments = @('-X', '-h', '127.0.0.1', '-p', [string]$Port, '-U', $User, '-d', $Database,
            '-v', 'ON_ERROR_STOP=1', '-t', '-A', '-F', '|')
        if (-not [string]::IsNullOrWhiteSpace($SqlFile)) {
            $output = & $script:PsqlPath @arguments '-f' $SqlFile 2>&1
        }
        else {
            $output = $Sql | & $script:PsqlPath @arguments 2>&1
        }
        $exitCode = $LASTEXITCODE
        $text = (@($output) | ForEach-Object { [string]$_ }) -join "`n"
        return [pscustomobject]@{ ExitCode = $exitCode; Output = $text }
    }
    finally {
        $env:PGPASSWORD = $previous
    }
}

function Invoke-LabPsqlScalar {
    param(
        [Parameter(Mandatory)][string]$User,
        [Parameter(Mandatory)][string]$Database,
        [Parameter(Mandatory)][string]$Sql,
        [Parameter(Mandatory)][string]$Password
    )
    $result = Invoke-LabPsql -User $User -Database $Database -Sql $Sql -Password $Password
    if ($result.ExitCode -ne 0) {
        throw "psql failed for user $User on database $Database`: $($result.Output)"
    }
    $lines = @($result.Output -split "`n" | ForEach-Object { $_.Trim() } | Where-Object { $_ -ne '' })
    if ($lines.Count -eq 0) { return '' }
    return $lines[0]
}

function Invoke-LabPsqlLines {
    param(
        [Parameter(Mandatory)][string]$User,
        [Parameter(Mandatory)][string]$Database,
        [Parameter(Mandatory)][string]$Sql,
        [Parameter(Mandatory)][string]$Password
    )
    $result = Invoke-LabPsql -User $User -Database $Database -Sql $Sql -Password $Password
    if ($result.ExitCode -ne 0) {
        throw "psql failed for user $User on database $Database`: $($result.Output)"
    }
    return @($result.Output -split "`n" | ForEach-Object { $_.Trim() } | Where-Object { $_ -ne '' })
}

function Invoke-LabPsqlScript {
    param(
        [Parameter(Mandatory)][string]$User,
        [Parameter(Mandatory)][string]$Database,
        [Parameter(Mandatory)][string]$SqlText,
        [Parameter(Mandatory)][string]$Password
    )
    $result = Invoke-LabPsql -User $User -Database $Database -Sql $SqlText -Password $Password
    if ($result.ExitCode -ne 0) {
        throw "psql script failed for user $User on database $Database`: $($result.Output)"
    }
}

function Test-LabProbe {
    param(
        [Parameter(Mandatory)][string]$Role,
        [Parameter(Mandatory)][string]$Database,
        [Parameter(Mandatory)][string]$Description,
        [Parameter(Mandatory)][string]$Sql,
        [Parameter(Mandatory)][string]$Password,
        [switch]$ExpectDenied
    )
    $result = Invoke-LabPsql -User $Role -Database $Database -Sql $Sql -Password $Password
    if ($ExpectDenied) {
        $passed = ($result.ExitCode -ne 0) -and ($result.Output -match '42501|permission denied')
    }
    else {
        $passed = ($result.ExitCode -eq 0)
    }
    $script:ProbeResults.Add([pscustomobject]@{
            role       = $Role
            database   = $Database
            probe      = $Description
            expect     = $(if ($ExpectDenied) { 'denied-42501' } else { 'success' })
            passed     = [bool]$passed
        })
    if (-not $passed) {
        Write-LabLog "PROBE FAIL: $Role -> $Database : $Description"
    }
}

function Get-TextSha256 {
    param([Parameter(Mandatory)][AllowEmptyCollection()][string[]]$Lines)
    $joined = [string]::Join("`n", $Lines)
    $bytes = [System.Text.Encoding]::UTF8.GetBytes($joined)
    $hash = [System.Security.Cryptography.SHA256]::HashData($bytes)
    return [Convert]::ToHexString($hash).ToLowerInvariant()
}

# ---------------------------------------------------------------------------
# Paths, binaries, role and database specifications
# ---------------------------------------------------------------------------
if ([string]::IsNullOrWhiteSpace($LabRoot)) {
    $LabRoot = Join-Path ([System.IO.Path]::GetTempPath()) 'pencil2-o08-empty-cluster'
}
$labFull = [System.IO.Path]::GetFullPath($LabRoot)
$tempFull = [System.IO.Path]::GetFullPath([System.IO.Path]::GetTempPath())
if (-not $labFull.StartsWith($tempFull, [System.StringComparison]::OrdinalIgnoreCase)) {
    throw "LabRoot must be inside the temp directory; refusing '$labFull'."
}
if ($Port -lt 1024 -or $Port -gt 65535) { throw "Port must be between 1024 and 65535." }
if ($ClusterId -notmatch '^[A-Za-z0-9][A-Za-z0-9._-]*$') {
    throw 'ClusterId may contain only letters, digits, dot, underscore and dash, starting alphanumeric.'
}

$PgBin = Resolve-PgBin -Requested $PgBin
$script:PsqlPath = Join-Path $PgBin 'psql.exe'
$pgCtlPath = Join-Path $PgBin 'pg_ctl.exe'
$pgDumpPath = Join-Path $PgBin 'pg_dump.exe'
$pgIsReadyPath = Join-Path $PgBin 'pg_isready.exe'
$initdbPath = Join-Path $PgBin 'initdb.exe'
$postgresPath = Join-Path $PgBin 'postgres.exe'

$versionText = (& $postgresPath --version 2>&1 | Out-String).Trim()
if ($versionText -notmatch '\b19\.') {
    throw "Expected PostgreSQL 19 binaries, got: $versionText"
}

$dataDir = Join-Path $labFull 'data'
$secretsDir = Join-Path $labFull 'secrets'
$manifestDir = Join-Path $labFull 'manifests'
$workDir = Join-Path $labFull 'work'
$secretsPath = Join-Path $secretsDir 'lab-role-passwords.json'
foreach ($dir in @($labFull, $secretsDir, $manifestDir, $workDir)) {
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
}

$ownerRoles = @('p2_registry_owner', 'p2_schoola_owner', 'p2_schoolb_owner')
$loginRoleSpecs = @(
    @{ Name = 'p2_registry_router'; Limit = 4; CreateDb = $false },
    @{ Name = 'p2_registry_appender'; Limit = 4; CreateDb = $false },
    @{ Name = 'p2_registry_support'; Limit = 4; CreateDb = $false },
    @{ Name = 'p2_schoola_runtime'; Limit = 5; CreateDb = $false },
    @{ Name = 'p2_schoolb_runtime'; Limit = 5; CreateDb = $false },
    @{ Name = 'p2_provisioner'; Limit = 2; CreateDb = $true },
    @{ Name = 'p2_backup'; Limit = 2; CreateDb = $false },
    @{ Name = 'p2_monitor'; Limit = 2; CreateDb = $false }
)
$loginRoles = @($loginRoleSpecs | ForEach-Object { $_.Name })
$databaseSpecs = @(
    @{ Name = 'pencil2_lab_registry'; Owner = 'p2_registry_owner'; Kind = 'registry' },
    @{ Name = 'pencil2_lab_school_a'; Owner = 'p2_schoola_owner'; Kind = 'school'; Runtime = 'p2_schoola_runtime'; LoginCode = 'O08-LAB-A'; CredentialRef = 'o08-lab-cred-a' },
    @{ Name = 'pencil2_lab_school_b'; Owner = 'p2_schoolb_owner'; Kind = 'school'; Runtime = 'p2_schoolb_runtime'; LoginCode = 'O08-LAB-B'; CredentialRef = 'o08-lab-cred-b' }
)

# Secrets: load-or-create, stored only in secrets\, never printed.
$secrets = [ordered]@{}
if (Test-Path -LiteralPath $secretsPath) {
    $existing = Get-Content -LiteralPath $secretsPath -Raw | ConvertFrom-Json
    foreach ($property in $existing.PSObject.Properties) {
        $secrets[$property.Name] = [string]$property.Value
    }
}
foreach ($roleName in @($script:AdminUser) + $loginRoles) {
    if (-not $secrets.Contains($roleName) -or [string]::IsNullOrWhiteSpace([string]$secrets[$roleName])) {
        $secrets[$roleName] = New-LabPassword
    }
}
$secrets | ConvertTo-Json -Depth 2 | Set-Content -LiteralPath $secretsPath -Encoding UTF8
try {
    & icacls.exe $secretsPath /inheritance:r /grant:r "$($env:COMPUTERNAME)\$env:USERNAME`:(R,W)" | Out-Null
}
catch {
    Write-LabLog 'WARNING: could not restrict the secrets file ACL; keep the lab root private.'
}
$adminPassword = [string]$secrets[$script:AdminUser]

# ---------------------------------------------------------------------------
# Phase 0: fresh cluster (or reuse) - loopback only, scram-sha-256
# ---------------------------------------------------------------------------
Write-LabLog "Phase 0: cluster skeleton (PostgreSQL 19, 127.0.0.1:$Port)"
$clusterInitialized = Test-Path -LiteralPath (Join-Path $dataDir 'PG_VERSION')
if ($clusterInitialized -and -not $ReuseExisting) {
    throw "A cluster already exists at $dataDir. Re-run with -ReuseExisting (idempotent rebuild) or choose a new -LabRoot."
}
if (-not $clusterInitialized -and $ReuseExisting) {
    throw "-ReuseExisting was given but no cluster exists at $dataDir. Run without it for a fresh build."
}

if (-not $clusterInitialized) {
    $pwFile = Join-Path $secretsDir 'initdb-pwfile.tmp'
    try {
        [System.IO.File]::WriteAllText($pwFile, $adminPassword)
        $initdbOutput = & $initdbPath -D $dataDir -U $script:AdminUser "--pwfile=$pwFile" `
            --encoding=UTF8 --locale=C --auth-local=scram-sha-256 --auth-host=scram-sha-256 2>&1
        if ($LASTEXITCODE -ne 0) {
            throw "initdb failed: $($initdbOutput -join ' ')"
        }
    }
    finally {
        Remove-Item -LiteralPath $pwFile -Force -ErrorAction SilentlyContinue
    }
}

$pgHba = @"
# Pencil2 O08 lab pg_hba: loopback only, scram-sha-256, no network lines.
local   all   all                     scram-sha-256
host    all   all   127.0.0.1/32      scram-sha-256
host    all   all   ::1/128           scram-sha-256
"@
Set-Content -LiteralPath (Join-Path $dataDir 'pg_hba.conf') -Value $pgHba -Encoding ASCII

$confPath = Join-Path $dataDir 'postgresql.conf'
$confBlock = @"

# --- Pencil2 O08 lab overrides (appended last; later settings win) ---
listen_addresses = '127.0.0.1'
port = $Port
max_connections = 100
password_encryption = 'scram-sha-256'
log_connections = 'receipt,authentication,authorization'
log_disconnections = on
"@
Add-Content -LiteralPath $confPath -Value $confBlock -Encoding ASCII

$readyOutput = & $pgIsReadyPath -h 127.0.0.1 -p $Port 2>&1
if ($LASTEXITCODE -eq 0) {
    $pidFile = Join-Path $dataDir 'postmaster.pid'
    if (-not (Test-Path -LiteralPath $pidFile)) { throw 'Port already in use outside the lab.' }
    $instance = Get-Content -LiteralPath $pidFile
    if ([IO.Path]::GetFullPath($instance[1]) -ne $dataDir -or [int]$instance[3] -ne $Port) { throw 'Lab identity mismatch.' }
    & $pgCtlPath -D $dataDir reload | Out-Null
    Write-LabLog 'Cluster already running; pg_hba reloaded.'
}
else {
    $launcher = Start-Process -FilePath $pgCtlPath -ArgumentList @('-D', ('"{0}"' -f $dataDir), '-l', ('"{0}"' -f (Join-Path $labFull 'postgres.log')), '-w', '-t', '120', 'start') -WindowStyle Hidden -PassThru
    if (-not $launcher.WaitForExit(130000) -or $launcher.ExitCode -ne 0) { throw 'pg_ctl start failed; see postgres.log in the lab root.' }

    $ready = $false
    for ($attempt = 0; $attempt -lt 60 -and -not $ready; $attempt++) {
        Start-Sleep -Seconds 1
        & $pgIsReadyPath -h 127.0.0.1 -p $Port | Out-Null
        $ready = ($LASTEXITCODE -eq 0)
    }
    if (-not $ready) { throw 'Cluster did not become ready on loopback within 60 seconds.' }
}

$serverVersionNum = [int](Invoke-LabPsqlScalar -User $script:AdminUser -Database 'postgres' -Password $adminPassword `
    -Sql "SELECT current_setting('server_version_num')::integer;")
if ($serverVersionNum -lt 190000 -or $serverVersionNum -gt 199999) {
    throw "Expected PostgreSQL 19 (server_version_num 190000-199999), got $serverVersionNum."
}

# ---------------------------------------------------------------------------
# Phase 1: roles first (before any database destination is opened)
# ---------------------------------------------------------------------------
Write-LabLog 'Phase 1: roles (NOLOGIN owners, limited logins, secrets outside the cluster)'
foreach ($ownerRole in $ownerRoles) {
    $exists = Invoke-LabPsqlScalar -User $script:AdminUser -Database 'postgres' -Password $adminPassword `
        -Sql "SELECT count(*) FROM pg_roles WHERE rolname = '$ownerRole';"
    if ([int]$exists -eq 0) {
        Invoke-LabPsqlScript -User $script:AdminUser -Database 'postgres' -Password $adminPassword `
            -SqlText "CREATE ROLE `"$ownerRole`" NOLOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT;"
    }
    Invoke-LabPsqlScript -User $script:AdminUser -Database 'postgres' -Password $adminPassword `
        -SqlText "ALTER ROLE `"$ownerRole`" WITH NOLOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT CONNECTION LIMIT 0;"
}
foreach ($spec in $loginRoleSpecs) {
    $roleName = [string]$spec.Name
    $limit = [int]$spec.Limit
    $createDb = if ($spec.CreateDb) { 'CREATEDB' } else { 'NOCREATEDB' }
    $exists = Invoke-LabPsqlScalar -User $script:AdminUser -Database 'postgres' -Password $adminPassword `
        -Sql "SELECT count(*) FROM pg_roles WHERE rolname = '$roleName';"
    if ([int]$exists -eq 0) {
        Invoke-LabPsqlScript -User $script:AdminUser -Database 'postgres' -Password $adminPassword `
            -SqlText "CREATE ROLE `"$roleName`" LOGIN $createDb NOSUPERUSER NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT CONNECTION LIMIT $limit;"
    }
    $passwordLiteral = ([string]$secrets[$roleName]).Replace("'", "''")
    Invoke-LabPsqlScript -User $script:AdminUser -Database 'postgres' -Password $adminPassword `
        -SqlText "ALTER ROLE `"$roleName`" WITH LOGIN $createDb NOSUPERUSER NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT CONNECTION LIMIT $limit PASSWORD '$passwordLiteral';"
}
Invoke-LabPsqlScript -User $script:AdminUser -Database 'postgres' -Password $adminPassword `
    -SqlText 'GRANT pg_monitor TO p2_monitor;'

# ---------------------------------------------------------------------------
# Phase 2: databases start closed (PUBLIC revoked incl. CONNECT, no logins)
# ---------------------------------------------------------------------------
Write-LabLog 'Phase 2: databases created closed (PUBLIC has no CONNECT anywhere)'
$allLoginRolesQuoted = ($loginRoles | ForEach-Object { "`"$_`"" }) -join ', '
foreach ($spec in $databaseSpecs) {
    $dbName = [string]$spec.Name
    $exists = Invoke-LabPsqlScalar -User $script:AdminUser -Database 'postgres' -Password $adminPassword `
        -Sql "SELECT count(*) FROM pg_database WHERE datname = '$dbName';"
    if ([int]$exists -eq 0) {
        Invoke-LabPsqlScript -User $script:AdminUser -Database 'postgres' -Password $adminPassword `
            -SqlText "CREATE DATABASE `"$dbName`" WITH OWNER `"$($spec.Owner)`" ENCODING 'UTF8' LC_COLLATE 'C' LC_CTYPE 'C' TEMPLATE template0;"
    }
    Invoke-LabPsqlScript -User $script:AdminUser -Database 'postgres' -Password $adminPassword `
        -SqlText "REVOKE ALL ON DATABASE `"$dbName`" FROM PUBLIC, $allLoginRolesQuoted;"
}
Invoke-LabPsqlScript -User $script:AdminUser -Database 'postgres' -Password $adminPassword `
    -SqlText "REVOKE ALL ON DATABASE postgres FROM PUBLIC; GRANT CONNECT ON DATABASE postgres TO p2_provisioner, p2_monitor;"

# ---------------------------------------------------------------------------
# Phase 3: lab skeleton objects (owned by the NOLOGIN owner roles)
# ---------------------------------------------------------------------------
Write-LabLog 'Phase 3: skeleton objects under NOLOGIN owners'
$registryObjectSql = @'
CREATE SCHEMA IF NOT EXISTS registry AUTHORIZATION p2_registry_owner;
ALTER SCHEMA registry OWNER TO p2_registry_owner;
REVOKE ALL ON SCHEMA registry FROM PUBLIC;

CREATE TABLE IF NOT EXISTS registry.tenants (
    tenant_id uuid PRIMARY KEY,
    login_code_normalized text NOT NULL UNIQUE,
    tenant_kind text NOT NULL,
    school_code_normalized text NULL,
    display_name text NOT NULL,
    status text NOT NULL DEFAULT 'Provisioning'
        CHECK (status IN ('Provisioning','Active','Suspended','Maintenance','AwaitingActivation','Archived')),
    cluster_id text NOT NULL,
    database_name text NOT NULL,
    credential_ref text NOT NULL,
    credential_version bigint NOT NULL DEFAULT 1,
    schema_version text NULL,
    verified_at timestamptz NULL,
    access_generation bigint NOT NULL DEFAULT 1,
    revision bigint NOT NULL DEFAULT 1,
    created_at_utc timestamptz NOT NULL DEFAULT now(),
    updated_at_utc timestamptz NOT NULL DEFAULT now()
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_tenants_cluster_database
    ON registry.tenants (cluster_id, database_name);

CREATE TABLE IF NOT EXISTS registry.audit_events (
    operation_id uuid NOT NULL,
    tenant_id uuid NOT NULL,
    actor text NOT NULL,
    action text NOT NULL,
    reason text NOT NULL,
    outcome text NOT NULL,
    error_code text NULL,
    occurred_at_utc timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS ix_audit_events_operation_id ON registry.audit_events (operation_id);

CREATE OR REPLACE VIEW registry.routing AS
SELECT tenant_id, login_code_normalized, tenant_kind, status, cluster_id, database_name,
       credential_ref, credential_version, revision, access_generation
FROM registry.tenants;

CREATE OR REPLACE FUNCTION registry.audit_events_append_only_guard()
RETURNS trigger LANGUAGE plpgsql AS $guard$
BEGIN
    RAISE EXCEPTION 'registry.audit_events is append-only' USING ERRCODE = '42501';
END
$guard$;

DROP TRIGGER IF EXISTS audit_events_no_update ON registry.audit_events;
CREATE TRIGGER audit_events_no_update BEFORE UPDATE ON registry.audit_events
    FOR EACH ROW EXECUTE FUNCTION registry.audit_events_append_only_guard();
DROP TRIGGER IF EXISTS audit_events_no_delete ON registry.audit_events;
CREATE TRIGGER audit_events_no_delete BEFORE DELETE ON registry.audit_events
    FOR EACH ROW EXECUTE FUNCTION registry.audit_events_append_only_guard();
DROP TRIGGER IF EXISTS audit_events_no_truncate ON registry.audit_events;
CREATE TRIGGER audit_events_no_truncate BEFORE TRUNCATE ON registry.audit_events
    FOR EACH STATEMENT EXECUTE FUNCTION registry.audit_events_append_only_guard();

ALTER TABLE registry.tenants OWNER TO p2_registry_owner;
ALTER TABLE registry.audit_events OWNER TO p2_registry_owner;
ALTER VIEW registry.routing OWNER TO p2_registry_owner;
ALTER FUNCTION registry.audit_events_append_only_guard() OWNER TO p2_registry_owner;
REVOKE ALL ON registry.tenants, registry.routing, registry.audit_events FROM PUBLIC;
'@
Invoke-LabPsqlScript -User $script:AdminUser -Database 'pencil2_lab_registry' -Password $adminPassword -SqlText $registryObjectSql

function Get-SchoolObjectSql {
    param([Parameter(Mandatory)][string]$Owner)
    $sql = @'
CREATE SCHEMA IF NOT EXISTS school_identity AUTHORIZATION OWNER_PLACEHOLDER;
ALTER SCHEMA school_identity OWNER TO OWNER_PLACEHOLDER;
REVOKE ALL ON SCHEMA school_identity FROM PUBLIC;

CREATE TABLE IF NOT EXISTS school_identity.identity (
    tenant_id uuid PRIMARY KEY
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_school_identity_singleton
    ON school_identity.identity ((1));

CREATE OR REPLACE FUNCTION school_identity.identity_immutable_guard()
RETURNS trigger LANGUAGE plpgsql AS $guard$
BEGIN
    RAISE EXCEPTION 'school_identity.identity is immutable once written' USING ERRCODE = '42501';
END
$guard$;

DROP TRIGGER IF EXISTS identity_no_update ON school_identity.identity;
CREATE TRIGGER identity_no_update BEFORE UPDATE ON school_identity.identity
    FOR EACH ROW EXECUTE FUNCTION school_identity.identity_immutable_guard();
DROP TRIGGER IF EXISTS identity_no_delete ON school_identity.identity;
CREATE TRIGGER identity_no_delete BEFORE DELETE ON school_identity.identity
    FOR EACH ROW EXECUTE FUNCTION school_identity.identity_immutable_guard();
DROP TRIGGER IF EXISTS identity_no_truncate ON school_identity.identity;
CREATE TRIGGER identity_no_truncate BEFORE TRUNCATE ON school_identity.identity
    FOR EACH STATEMENT EXECUTE FUNCTION school_identity.identity_immutable_guard();

CREATE TABLE IF NOT EXISTS public."__EFMigrationsHistory" (
    "MigrationId" text PRIMARY KEY,
    "ProductVersion" text NOT NULL
);
INSERT INTO public."__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('0000_O08LabSkeleton', '0.0.0')
ON CONFLICT ("MigrationId") DO NOTHING;

CREATE TABLE IF NOT EXISTS public.audit_log (
    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    action text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE IF NOT EXISTS public.cycles (
    code text PRIMARY KEY,
    label_ar text NOT NULL
);

ALTER TABLE school_identity.identity OWNER TO OWNER_PLACEHOLDER;
ALTER FUNCTION school_identity.identity_immutable_guard() OWNER TO OWNER_PLACEHOLDER;
ALTER TABLE public."__EFMigrationsHistory" OWNER TO OWNER_PLACEHOLDER;
ALTER TABLE public.audit_log OWNER TO OWNER_PLACEHOLDER;
ALTER TABLE public.cycles OWNER TO OWNER_PLACEHOLDER;
REVOKE ALL ON public."__EFMigrationsHistory", public.audit_log, public.cycles FROM PUBLIC;
'@
    return $sql.Replace('OWNER_PLACEHOLDER', $Owner)
}

$schoolSpecs = @($databaseSpecs | Where-Object { $_.Kind -eq 'school' })
foreach ($spec in $schoolSpecs) {
    Invoke-LabPsqlScript -User $script:AdminUser -Database ([string]$spec.Name) -Password $adminPassword `
        -SqlText (Get-SchoolObjectSql -Owner ([string]$spec.Owner))
}

# Seed synthetic tenant identities (persisted via the rows themselves on reuse)
$tenantIds = @{}
foreach ($spec in $schoolSpecs) {
    $existingId = Invoke-LabPsqlScalar -User $script:AdminUser -Database ([string]$spec.Name) -Password $adminPassword `
        -Sql 'SELECT tenant_id::text FROM school_identity.identity LIMIT 1;'
    if ([string]::IsNullOrWhiteSpace($existingId)) {
        $existingId = [guid]::NewGuid().ToString()
        Invoke-LabPsqlScript -User $script:AdminUser -Database ([string]$spec.Name) -Password $adminPassword `
            -SqlText "INSERT INTO school_identity.identity (tenant_id) VALUES ('$existingId');"
    }
    $tenantIds[[string]$spec.Name] = $existingId
    $loginCode = [string]$spec.LoginCode
    $credentialRef = [string]$spec.CredentialRef
    Invoke-LabPsqlScript -User $script:AdminUser -Database 'pencil2_lab_registry' -Password $adminPassword `
        -SqlText "INSERT INTO registry.tenants (tenant_id, login_code_normalized, tenant_kind, display_name, status, cluster_id, database_name, credential_ref) VALUES ('$existingId', '$loginCode', 'Training', 'Synthetic O08 lab school', 'Provisioning', '$ClusterId', '$($spec.Name)', '$credentialRef') ON CONFLICT (tenant_id) DO NOTHING;"
}

# ---------------------------------------------------------------------------
# Phase 4: object grants (still no runtime CONNECT anywhere)
# ---------------------------------------------------------------------------
Write-LabLog 'Phase 4: object grants (protected tables carved out of broad grants)'
$registryGrantSql = @'
REVOKE ALL ON SCHEMA registry FROM PUBLIC, p2_registry_router, p2_registry_appender, p2_registry_support, p2_backup, p2_provisioner, p2_monitor, p2_schoola_runtime, p2_schoolb_runtime;
REVOKE ALL ON registry.tenants, registry.routing, registry.audit_events FROM PUBLIC, p2_registry_router, p2_registry_appender, p2_registry_support, p2_backup, p2_provisioner, p2_monitor, p2_schoola_runtime, p2_schoolb_runtime;

GRANT USAGE ON SCHEMA registry TO p2_registry_router;
GRANT SELECT ON registry.routing TO p2_registry_router;

GRANT USAGE ON SCHEMA registry TO p2_registry_appender;
GRANT INSERT ON registry.audit_events TO p2_registry_appender;

GRANT USAGE ON SCHEMA registry TO p2_registry_support;
GRANT SELECT (tenant_id, status, revision, access_generation) ON registry.routing TO p2_registry_support;
GRANT SELECT ON registry.audit_events TO p2_registry_support;

GRANT USAGE ON SCHEMA registry TO p2_backup;
GRANT SELECT ON registry.tenants, registry.routing, registry.audit_events TO p2_backup;

ALTER DEFAULT PRIVILEGES FOR ROLE p2_registry_owner IN SCHEMA registry GRANT SELECT ON TABLES TO p2_backup;
'@
Invoke-LabPsqlScript -User $script:AdminUser -Database 'pencil2_lab_registry' -Password $adminPassword -SqlText $registryGrantSql

foreach ($spec in $schoolSpecs) {
    $runtime = [string]$spec.Runtime
    $otherRuntime = if ($runtime -eq 'p2_schoola_runtime') { 'p2_schoolb_runtime' } else { 'p2_schoola_runtime' }
    $grantSql = @"
REVOKE ALL ON SCHEMA public FROM PUBLIC, $otherRuntime, p2_registry_router, p2_registry_appender, p2_registry_support, p2_provisioner, p2_monitor;
REVOKE ALL ON ALL TABLES IN SCHEMA public FROM PUBLIC;
REVOKE ALL ON ALL SEQUENCES IN SCHEMA public FROM PUBLIC;

GRANT USAGE ON SCHEMA public TO $runtime, p2_backup;
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO $runtime;
GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO $runtime;
REVOKE INSERT, UPDATE, DELETE ON public."__EFMigrationsHistory" FROM $runtime;
GRANT SELECT ON public."__EFMigrationsHistory" TO $runtime;
REVOKE UPDATE, DELETE ON public.audit_log FROM $runtime;

GRANT SELECT ON ALL TABLES IN SCHEMA public TO p2_backup;

REVOKE ALL ON SCHEMA school_identity FROM PUBLIC, $otherRuntime, p2_registry_router, p2_registry_appender, p2_registry_support, p2_provisioner, p2_monitor;
GRANT USAGE ON SCHEMA school_identity TO $runtime, p2_backup;
REVOKE ALL ON school_identity.identity FROM PUBLIC;
GRANT SELECT ON school_identity.identity TO $runtime, p2_backup;

ALTER DEFAULT PRIVILEGES FOR ROLE $($spec.Owner) IN SCHEMA public GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO $runtime;
ALTER DEFAULT PRIVILEGES FOR ROLE $($spec.Owner) IN SCHEMA public GRANT USAGE, SELECT ON SEQUENCES TO $runtime;
ALTER DEFAULT PRIVILEGES FOR ROLE $($spec.Owner) IN SCHEMA public GRANT SELECT ON TABLES TO p2_backup;
"@
    Invoke-LabPsqlScript -User $script:AdminUser -Database ([string]$spec.Name) -Password $adminPassword -SqlText $grantSql
}

# ---------------------------------------------------------------------------
# Phase 5: CONNECT grants last, per database, named roles only
# ---------------------------------------------------------------------------
Write-LabLog 'Phase 5: CONNECT grants (only after objects and object grants)'
$connectSql = @"
REVOKE ALL ON DATABASE pencil2_lab_registry FROM PUBLIC, $allLoginRolesQuoted;
GRANT CONNECT ON DATABASE pencil2_lab_registry TO p2_registry_router, p2_registry_appender, p2_registry_support, p2_backup;
REVOKE ALL ON DATABASE pencil2_lab_school_a FROM PUBLIC, $allLoginRolesQuoted;
GRANT CONNECT ON DATABASE pencil2_lab_school_a TO p2_schoola_runtime, p2_backup;
REVOKE ALL ON DATABASE pencil2_lab_school_b FROM PUBLIC, $allLoginRolesQuoted;
GRANT CONNECT ON DATABASE pencil2_lab_school_b TO p2_schoolb_runtime, p2_backup;
"@
Invoke-LabPsqlScript -User $script:AdminUser -Database 'postgres' -Password $adminPassword -SqlText $connectSql

# ---------------------------------------------------------------------------
# Phase 6: probes (both directions, PUBLIC, append-only audit, closed routing)
# ---------------------------------------------------------------------------
Write-LabLog 'Phase 6: connection and privilege probes'
$pw = @{
    router    = [string]$secrets['p2_registry_router']
    appender  = [string]$secrets['p2_registry_appender']
    support   = [string]$secrets['p2_registry_support']
    runtimeA  = [string]$secrets['p2_schoola_runtime']
    runtimeB  = [string]$secrets['p2_schoolb_runtime']
    backup    = [string]$secrets['p2_backup']
    monitor   = [string]$secrets['p2_monitor']
    provision = [string]$secrets['p2_provisioner']
}
$auditProbeId = [guid]::NewGuid().ToString()

Test-LabProbe -Role 'p2_schoola_runtime' -Database 'pencil2_lab_school_a' -Password $pw.runtimeA `
    -Description 'runtime A connects to its own school' -Sql 'SELECT current_database();'
Test-LabProbe -Role 'p2_schoola_runtime' -Database 'pencil2_lab_school_b' -ExpectDenied -Password $pw.runtimeA `
    -Description 'runtime A refused in school B (42501)' -Sql 'SELECT 1;'
Test-LabProbe -Role 'p2_schoolb_runtime' -Database 'pencil2_lab_school_a' -ExpectDenied -Password $pw.runtimeB `
    -Description 'runtime B refused in school A (42501)' -Sql 'SELECT 1;'
Test-LabProbe -Role 'p2_schoolb_runtime' -Database 'pencil2_lab_school_b' -Password $pw.runtimeB `
    -Description 'runtime B connects to its own school' -Sql 'SELECT current_database();'
Test-LabProbe -Role 'p2_schoola_runtime' -Database 'pencil2_lab_registry' -ExpectDenied -Password $pw.runtimeA `
    -Description 'runtime A refused in registry (42501)' -Sql 'SELECT 1;'
Test-LabProbe -Role 'p2_registry_router' -Database 'pencil2_lab_registry' -Password $pw.router `
    -Description 'router reads registry routing' -Sql 'SELECT count(*) FROM registry.routing;'
Test-LabProbe -Role 'p2_registry_router' -Database 'pencil2_lab_registry' -ExpectDenied -Password $pw.router `
    -Description 'router cannot read registry.tenants directly' -Sql 'SELECT count(*) FROM registry.tenants;'
Test-LabProbe -Role 'p2_registry_router' -Database 'pencil2_lab_school_a' -ExpectDenied -Password $pw.router `
    -Description 'router refused in school A (42501)' -Sql 'SELECT 1;'
Test-LabProbe -Role 'p2_registry_appender' -Database 'pencil2_lab_registry' -Password $pw.appender `
    -Description 'appender inserts one audit row' `
    -Sql "INSERT INTO registry.audit_events (operation_id, tenant_id, actor, action, reason, outcome) VALUES ('$auditProbeId', '$($tenantIds['pencil2_lab_school_a'])', 'o08-lab-probe', 'probe.insert', 'empty cluster rebuild probe', 'ok');"
Test-LabProbe -Role 'p2_registry_appender' -Database 'pencil2_lab_registry' -ExpectDenied -Password $pw.appender `
    -Description 'appender cannot read audit events' -Sql 'SELECT count(*) FROM registry.audit_events;'
Test-LabProbe -Role 'p2_registry_appender' -Database 'pencil2_lab_registry' -ExpectDenied -Password $pw.appender `
    -Description 'appender cannot update audit events' -Sql "UPDATE registry.audit_events SET outcome = 'x' WHERE operation_id = '$auditProbeId';"
Test-LabProbe -Role 'p2_registry_support' -Database 'pencil2_lab_registry' -Password $pw.support `
    -Description 'support reads audit events' -Sql 'SELECT count(*) FROM registry.audit_events;'
Test-LabProbe -Role 'p2_registry_support' -Database 'pencil2_lab_registry' -ExpectDenied -Password $pw.support `
    -Description 'support cannot delete audit events' -Sql "DELETE FROM registry.audit_events WHERE operation_id = '$auditProbeId';"
Test-LabProbe -Role 'p2_registry_support' -Database 'pencil2_lab_school_b' -ExpectDenied -Password $pw.support `
    -Description 'support refused in school B (42501)' -Sql 'SELECT 1;'
Test-LabProbe -Role 'p2_backup' -Database 'pencil2_lab_school_a' -Password $pw.backup `
    -Description 'backup reads school A objects' -Sql 'SELECT count(*) FROM public.cycles;'
Test-LabProbe -Role 'p2_backup' -Database 'pencil2_lab_school_a' -ExpectDenied -Password $pw.backup `
    -Description 'backup cannot write school rows' -Sql "INSERT INTO public.cycles (code, label_ar) VALUES ('O08-PROBE', 'probe');"
Test-LabProbe -Role 'p2_monitor' -Database 'postgres' -Password $pw.monitor `
    -Description 'monitor connects to maintenance database' -Sql 'SELECT count(*) FROM pg_stat_database;'
Test-LabProbe -Role 'p2_monitor' -Database 'pencil2_lab_school_a' -ExpectDenied -Password $pw.monitor `
    -Description 'monitor refused in school A (42501)' -Sql 'SELECT 1;'
Test-LabProbe -Role 'p2_provisioner' -Database 'postgres' -Password $pw.provision `
    -Description 'provisioner connects to maintenance database' -Sql 'SELECT 1;'
Test-LabProbe -Role 'p2_provisioner' -Database 'pencil2_lab_school_a' -ExpectDenied -Password $pw.provision `
    -Description 'provisioner refused in school A (42501)' -Sql 'SELECT 1;'
Test-LabProbe -Role 'p2_schoola_runtime' -Database 'pencil2_lab_school_a' -ExpectDenied -Password $pw.runtimeA `
    -Description 'runtime A cannot update its tenant identity' -Sql "UPDATE school_identity.identity SET tenant_id = gen_random_uuid();"
Test-LabProbe -Role 'p2_schoola_runtime' -Database 'pencil2_lab_school_a' -ExpectDenied -Password $pw.runtimeA `
    -Description 'runtime A cannot update the school audit log' -Sql "UPDATE public.audit_log SET action = 'x' WHERE false;"

# Identity and routing facts (routing stays closed: both tenants Provisioning)
$identityA = Invoke-LabPsqlScalar -User 'p2_schoola_runtime' -Database 'pencil2_lab_school_a' -Password $pw.runtimeA `
    -Sql 'SELECT tenant_id::text FROM school_identity.identity;'
$identityB = Invoke-LabPsqlScalar -User 'p2_schoolb_runtime' -Database 'pencil2_lab_school_b' -Password $pw.runtimeB `
    -Sql 'SELECT tenant_id::text FROM school_identity.identity;'
$registryIdA = Invoke-LabPsqlScalar -User 'p2_registry_router' -Database 'pencil2_lab_registry' -Password $pw.router `
    -Sql "SELECT tenant_id::text FROM registry.routing WHERE login_code_normalized = 'O08-LAB-A';"
$statusA = Invoke-LabPsqlScalar -User 'p2_registry_router' -Database 'pencil2_lab_registry' -Password $pw.router `
    -Sql "SELECT status FROM registry.routing WHERE login_code_normalized = 'O08-LAB-A';"
$statusB = Invoke-LabPsqlScalar -User 'p2_registry_router' -Database 'pencil2_lab_registry' -Password $pw.router `
    -Sql "SELECT status FROM registry.routing WHERE login_code_normalized = 'O08-LAB-B';"
$identityMatches = ($identityA -eq $tenantIds['pencil2_lab_school_a']) -and ($identityB -eq $tenantIds['pencil2_lab_school_b']) -and ($registryIdA -eq $identityA) -and ($identityA -ne $identityB)
$routingClosed = ($statusA -eq 'Provisioning') -and ($statusB -eq 'Provisioning') -and $identityMatches
$script:ProbeResults.Add([pscustomobject]@{
        role = 'p2_registry_router'; database = 'pencil2_lab_registry'
        probe = 'school identities match registry rows and routing is still Provisioning (closed)'
        expect = 'match-and-closed'; passed = [bool]$routingClosed
    })

# ---------------------------------------------------------------------------
# Phase 7: parity manifest (no secrets) + schema-only dumps for diffing
# ---------------------------------------------------------------------------
Write-LabLog 'Phase 7: grant-parity manifest'
$rolesLines = Invoke-LabPsqlLines -User $script:AdminUser -Database 'postgres' -Password $adminPassword `
    -Sql "SELECT rolname || '|' || rolcanlogin || '|' || rolsuper || '|' || rolcreatedb || '|' || rolcreaterole || '|' || rolbypassrls || '|' || rolinherit || '|' || rolconnlimit FROM pg_roles WHERE rolname LIKE 'p2\_%' ESCAPE '\' OR rolname = '$($script:AdminUser)' ORDER BY rolname;"
$databaseLines = Invoke-LabPsqlLines -User $script:AdminUser -Database 'postgres' -Password $adminPassword `
    -Sql "SELECT datname || '|' || pg_get_userbyid(datdba) || '|' || coalesce(datacl::text, '') FROM pg_database WHERE datname IN ('postgres', 'pencil2_lab_registry', 'pencil2_lab_school_a', 'pencil2_lab_school_b') ORDER BY datname;"

$parityByDatabase = [ordered]@{}
foreach ($spec in $databaseSpecs) {
    $dbName = [string]$spec.Name
    $previous = $env:PGPASSWORD
    try {
        $env:PGPASSWORD = $adminPassword
        $dumpPath = Join-Path $manifestDir "$dbName.schema.sql"
        & $pgDumpPath -h 127.0.0.1 -p $Port -U $script:AdminUser -d $dbName `
            --schema-only --no-owner --no-privileges -f $dumpPath | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "pg_dump schema-only failed for $dbName" }
    }
    finally {
        $env:PGPASSWORD = $previous
    }

    $aclLines = Invoke-LabPsqlLines -User $script:AdminUser -Database $dbName -Password $adminPassword `
        -Sql @"
SELECT n.nspname || '.' || c.relname || '|' || (CASE WHEN a.grantee = 0 THEN 'PUBLIC' ELSE pg_get_userbyid(a.grantee) END) || '|' || a.privilege_type || '|' || a.is_grantable
FROM pg_class c
JOIN pg_namespace n ON n.oid = c.relnamespace
JOIN aclexplode(c.relacl) a ON TRUE
WHERE c.relkind IN ('r', 'v', 'S')
  AND n.nspname NOT IN ('pg_catalog', 'information_schema')
ORDER BY n.nspname, c.relname, a.grantee, a.privilege_type;
"@
    $defaultAclLines = Invoke-LabPsqlLines -User $script:AdminUser -Database $dbName -Password $adminPassword `
        -Sql @"
SELECT pg_get_userbyid(d.defaclrole) || '|' || coalesce(n.nspname, '(all)') || '|' || d.defaclobjtype::text || '|' || coalesce(d.defaclacl::text, '')
FROM pg_default_acl d
LEFT JOIN pg_namespace n ON n.oid = d.defaclnamespace
ORDER BY pg_get_userbyid(d.defaclrole), n.nspname, d.defaclobjtype;
"@
    $parityByDatabase[$dbName] = [ordered]@{
        grants            = @($aclLines)
        grantsSha256      = Get-TextSha256 -Lines @($aclLines)
        defaultPrivileges = @($defaultAclLines)
        defaultsSha256    = Get-TextSha256 -Lines @($defaultAclLines)
    }
}

$failedProbes = @($script:ProbeResults | Where-Object { -not $_.passed })
$manifest = [ordered]@{
    schema           = 'pencil2.o08.empty-cluster-rebuild.v1'
    generatedAtUtc   = (Get-Date).ToUniversalTime().ToString('o')
    clusterId        = $ClusterId
    host             = '127.0.0.1'
    port             = $Port
    postgres         = $versionText
    serverVersionNum = $serverVersionNum
    labRoot          = $labFull
    clusterRunning   = (-not $StopAtEnd)
    stopCommand      = "pg_ctl -D `"$dataDir`" stop"
    reusedExisting   = [bool]$ReuseExisting
    phases           = @('roles', 'databases-closed', 'objects', 'object-grants', 'connect-grants', 'probes', 'parity-manifest')
    databases        = @($databaseSpecs | ForEach-Object { @{ name = $_.Name; owner = $_.Owner } })
    tenants          = @(
        @{ tenantId = $tenantIds['pencil2_lab_school_a']; databaseName = 'pencil2_lab_school_a'; loginCode = 'O08-LAB-A'; statusAtBuild = $statusA },
        @{ tenantId = $tenantIds['pencil2_lab_school_b']; databaseName = 'pencil2_lab_school_b'; loginCode = 'O08-LAB-B'; statusAtBuild = $statusB }
    )
    identitiesMatchRegistry = [bool]$identityMatches
    routingClosed           = [bool]$routingClosed
    roles                = @(
        @{ name = 'p2_registry_owner'; login = $false; connectionLimit = 0 },
        @{ name = 'p2_schoola_owner'; login = $false; connectionLimit = 0 },
        @{ name = 'p2_schoolb_owner'; login = $false; connectionLimit = 0 }
    ) + @($loginRoleSpecs | ForEach-Object { @{ name = $_.Name; login = $true; connectionLimit = $_.Limit; credentialRef = "secrets/lab-role-passwords.json#$($_.Name)" } })
    parity = [ordered]@{
        note           = 'Authoritative parity source. Schema-only dumps use --no-owner --no-privileges and therefore cannot prove grants by themselves.'
        roles          = @($rolesLines)
        rolesSha256    = Get-TextSha256 -Lines @($rolesLines)
        databases      = @($databaseLines)
        databasesSha256 = Get-TextSha256 -Lines @($databaseLines)
        byDatabase     = $parityByDatabase
    }
    probes  = @($script:ProbeResults)
    overall = $(if ($failedProbes.Count -eq 0 -and $routingClosed) { 'PASS' } else { 'FAIL' })
}
$manifestPath = Join-Path $manifestDir 'grant-parity-manifest.json'
$manifest | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $manifestPath -Encoding UTF8

# Remove every password this process exported into its own environment.
$env:PGPASSWORD = $script:PreviousPgPassword

if ($StopAtEnd) {
    & $pgCtlPath -D $dataDir stop | Out-Null
}

Write-LabLog "Manifest written to $manifestPath (overall $($manifest.overall), probes $($script:ProbeResults.Count), failed $($failedProbes.Count))"
Write-LabLog "Secrets file (never copied into archives): $secretsPath"
if ($failedProbes.Count -gt 0 -or -not $routingClosed) {
    throw "O08 lab rebuild finished with $($failedProbes.Count) failed probe(s); see the parity manifest probes section."
}
Write-LabLog 'O08 empty-cluster rebuild PASS. Cluster left running on loopback unless -StopAtEnd was given.'
