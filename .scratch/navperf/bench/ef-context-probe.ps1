# Throwaway EF-layer probe: loads the app's PRODUCTION Pencil2 assemblies from the
# build output and measures, against the scratch SQLCipher DB created by
# sqlcipher-bench.ps1:
#   * Pencil2DbContextFactory.CreateDbContext() cost (cold and warm)
#   * a real repository read (EfSettingsStore.GetAsync) cold vs warm, through the
#     production AmbientDbScope lease + SqlitePragmaInterceptor + SQLCipher connection
# This shows whether EF adds per-context/per-query fixed cost on top of the measured
# ADO.NET numbers (model build, options/service-provider cache, interceptor setup).
# No production edits, no .NET build. Writes only under .scratch/navperf/bench/.
param(
    [string]$BenchDir = (Join-Path $PSScriptRoot '.'),
    [string]$BinDir = ''
)

$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($BinDir)) {
    $repoRoot = Resolve-Path (Join-Path $PSScriptRoot '..\..\..')
    $BinDir = Join-Path $repoRoot 'dotnet\src\Pencil2.App\bin\Debug\net10.0-windows'
}
$nativeDir = Join-Path $BinDir 'runtimes\win-x64\native'
$env:PATH = "$nativeDir;$BinDir;$env:PATH"

New-Item -ItemType Directory -Force -Path $BenchDir | Out-Null
$BenchDir = (Resolve-Path $BenchDir).Path
$dbPath = Join-Path $BenchDir 'bench-encrypted.db'
if (-not (Test-Path $dbPath)) { throw "run sqlcipher-bench.ps1 first to create $dbPath" }
$key = [System.Text.Encoding]::UTF8.GetBytes('bench-passphrase-0123456789abcdef')

# --- load the production data stack from the build output ----------------------
$load = @(
    'SQLitePCLRaw.core.dll',
    'SQLitePCLRaw.provider.e_sqlite3.dll',
    'SQLitePCLRaw.provider.e_sqlcipher.dll',
    'SQLitePCLRaw.batteries_v2.dll',
    'Microsoft.Data.Sqlite.dll',
    'Microsoft.EntityFrameworkCore.Abstractions.dll',
    'Microsoft.EntityFrameworkCore.dll',
    'Microsoft.EntityFrameworkCore.Relational.dll',
    'Microsoft.EntityFrameworkCore.Sqlite.dll',
    'Microsoft.Extensions.DependencyInjection.Abstractions.dll',
    'Microsoft.Extensions.DependencyInjection.dll',
    'Microsoft.Extensions.Logging.Abstractions.dll',
    'Microsoft.Extensions.Logging.dll',
    'Microsoft.Extensions.Options.dll',
    'Microsoft.Extensions.Primitives.dll',
    'Microsoft.Extensions.Caching.Abstractions.dll',
    'Pencil2.Domain.dll',
    'Pencil2.Application.dll',
    'Pencil2.Infrastructure.dll'
)
foreach ($name in $load) {
    $p = Join-Path $BinDir $name
    if (-not (Test-Path $p)) { throw "missing $name" }
    try { [System.Reflection.Assembly]::LoadFrom($p) | Out-Null } catch { Write-Output "load-skip $name : $($_.Exception.Message)" }
}

# Native modules by absolute path (LoadFrom assemblies do not probe our directory).
[System.Runtime.InteropServices.NativeLibrary]::Load((Join-Path $nativeDir 'e_sqlite3.dll')) | Out-Null
[System.Runtime.InteropServices.NativeLibrary]::Load((Join-Path $nativeDir 'e_sqlcipher.dll')) | Out-Null
[System.Runtime.CompilerServices.RuntimeHelpers]::RunClassConstructor([Microsoft.Data.Sqlite.SqliteConnection].TypeHandle)
[SQLitePCL.raw]::SetProvider([SQLitePCL.SQLite3Provider_e_sqlcipher]::new())
Write-Output "provider=SQLite3Provider_e_sqlcipher"

function Median($xs) {
    $s = @($xs | Sort-Object)
    return $s[[int]($s.Count / 2)]
}
function Fmt($xs) {
    return ("median={0:F2} min={1:F2} max={2:F2}" -f (Median $xs), (($xs | Measure-Object -Minimum).Minimum), (($xs | Measure-Object -Maximum).Maximum))
}

$sb = New-Object System.Text.StringBuilder
function W($s) { [void]$sb.AppendLine($s); Write-Output $s }

# --- production objects -------------------------------------------------------
$keyBuffer = $key
$keyProvider = [System.Func[byte[]]]{ return $keyBuffer }
$factory = [Pencil2.Infrastructure.Data.Pencil2DbContextFactory]::new($dbPath, $keyProvider, $true, $null, $null, $null, $null)
W "factory_created=$($factory -ne $null)"

# --- 1. cold: first context + first real query (model build + first physical conn KDF)
$sw = [System.Diagnostics.Stopwatch]::StartNew()
$ctx = $factory.CreateDbContext()
$createColdMs = $sw.Elapsed.TotalMilliseconds
$ctx.Dispose()
W ("cold_CreateDbContext_ms={0:F2}" -f $createColdMs)

$store = [Pencil2.Infrastructure.Repositories.EfSettingsStore]::new($factory, $null)
$sw = [System.Diagnostics.Stopwatch]::StartNew()
$t = $store.GetAsync('school_year')
[void]$t.GetAwaiter().GetResult()
$coldQueryMs = $sw.Elapsed.TotalMilliseconds
W ("cold_first_query_EfSettingsStore.GetAsync_ms={0:F2}  (model build + first new physical connection KDF)" -f $coldQueryMs)
W ""

# --- 2. warm: CreateDbContext alone x10 --------------------------------------
$create = @()
for ($i = 0; $i -lt 10; $i++) {
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $c = $factory.CreateDbContext()
    $sw.Stop()
    $create += $sw.Elapsed.TotalMilliseconds
    $c.Dispose()
}
W ("warm_CreateDbContext " + (Fmt $create))
W ""

# --- 3. warm: one repository read (lease -> context -> query -> dispose) x10 --
$warmQuery = @()
for ($i = 0; $i -lt 10; $i++) {
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $t = $store.GetAsync('school_year')
    [void]$t.GetAwaiter().GetResult()
    $warmQuery += $sw.Elapsed.TotalMilliseconds
}
W ("warm_EfSettingsStore.GetAsync " + (Fmt $warmQuery))
W ""

# --- 4. warm: one repository read that returns several rows (school identity) --
$identityStore = [Pencil2.Infrastructure.Repositories.EfSchoolIdentityStore]::new($factory, $null)
$warmIdentity = @()
for ($i = 0; $i -lt 10; $i++) {
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $t = $identityStore.GetAsync()
    [void]$t.GetAwaiter().GetResult()
    $warmIdentity += $sw.Elapsed.TotalMilliseconds
}
W ("warm_EfSchoolIdentityStore.GetAsync " + (Fmt $warmIdentity))
W ""

# --- 5. simulate a settings/imports-style activation: N sequential repository ops
#        (each is its own lease/context outside a unit of work) -------------------
$activation = @()
for ($i = 0; $i -lt 5; $i++) {
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    for ($j = 0; $j -lt 10; $j++) {
        $t = $store.GetAsync('school_year'); [void]$t.GetAwaiter().GetResult()
    }
    [void]$identityStore.GetAsync().GetAwaiter().GetResult()
    $activation += $sw.Elapsed.TotalMilliseconds
}
W ("simulated_11_op_activation " + (Fmt $activation))
W ""

# --- 6. pooled ADO.NET reference: same 11 ops without EF ---------------------
$b = [Microsoft.Data.Sqlite.SqliteConnectionStringBuilder]::new()
$b.DataSource = $dbPath
$cs = $b.ToString()
function Intercept($c) {
    $rc = [SQLitePCL.raw]::sqlite3_key($c.Handle, $keyBuffer)
    if ($rc -ne 0) { throw "key rc=$rc" }
    $cmd = $c.CreateCommand()
    $cmd.CommandText = "PRAGMA journal_mode = WAL; PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000; PRAGMA synchronous = NORMAL; PRAGMA wal_autocheckpoint = 1000;"
    [void]$cmd.ExecuteNonQuery()
    $cmd.CommandText = "SELECT count(*) FROM sqlite_master;"
    [void]$cmd.ExecuteScalar()
    $cmd.Dispose()
}
$raw = @()
for ($i = 0; $i -lt 5; $i++) {
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    for ($j = 0; $j -lt 11; $j++) {
        $c = [Microsoft.Data.Sqlite.SqliteConnection]::new($cs)
        $c.Open()
        Intercept $c
        $cmd = $c.CreateCommand(); $cmd.CommandText = "SELECT value FROM settings WHERE key='school_year';"; [void]$cmd.ExecuteScalar(); $cmd.Dispose()
        $c.Dispose()
    }
    $raw += $sw.Elapsed.TotalMilliseconds
}
W ("simulated_11_op_activation_ADO_only " + (Fmt $raw))

# --- 7. does the EF internal service provider / model get rebuilt? count how many
#        distinct model instances are surfaced through the context metadata cache -----
$ctx1 = $factory.CreateDbContext(); $m1 = $ctx1.Model; $ctx1.Dispose()
$ctx2 = $factory.CreateDbContext(); $m2 = $ctx2.Model; $ctx2.Dispose()
$ctx3 = $factory.CreateDbContext(); $m3 = $ctx3.Model; $ctx3.Dispose()
W ("model_instance_same_ref_1_2=" + [object]::ReferenceEquals($m1, $m2) + " 2_3=" + [object]::ReferenceEquals($m2, $m3))

$out = Join-Path $BenchDir 'ef-context-results.txt'
$text = "# Throwaway EF-layer probe using the app's production assemblies (Pencil2DbContextFactory,`r`n# SqlitePragmaInterceptor, AmbientDbScope, EfSettingsStore) against a scratch SQLCipher DB.`r`n# No production edits, no .NET build.`r`n`r`n" + $sb.ToString()
Set-Content -Path $out -Value $text -Encoding UTF8
Write-Output "Written: $out"
