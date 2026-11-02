# Throwaway probe: separate the three fixed EF costs on first use of a query shape
# (EF plan compile vs EF internal-service-provider init vs SQLCipher KDF on a new
# physical connection) and check whether the ~650-850 ms KDF ever recurs on the
# normal warm-pool path. Uses the app's production assemblies only.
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
if (-not (Test-Path $dbPath)) { throw "run sqlcipher-bench.ps1 first" }
$key = [System.Text.Encoding]::UTF8.GetBytes('bench-passphrase-0123456789abcdef')

$load = @(
    'SQLitePCLRaw.core.dll','SQLitePCLRaw.provider.e_sqlite3.dll','SQLitePCLRaw.provider.e_sqlcipher.dll',
    'SQLitePCLRaw.batteries_v2.dll','Microsoft.Data.Sqlite.dll',
    'Microsoft.EntityFrameworkCore.Abstractions.dll','Microsoft.EntityFrameworkCore.dll',
    'Microsoft.EntityFrameworkCore.Relational.dll','Microsoft.EntityFrameworkCore.Sqlite.dll',
    'Microsoft.Extensions.DependencyInjection.Abstractions.dll','Microsoft.Extensions.DependencyInjection.dll',
    'Microsoft.Extensions.Logging.Abstractions.dll','Microsoft.Extensions.Logging.dll',
    'Microsoft.Extensions.Options.dll','Microsoft.Extensions.Primitives.dll',
    'Microsoft.Extensions.Caching.Abstractions.dll',
    'Pencil2.Domain.dll','Pencil2.Application.dll','Pencil2.Infrastructure.dll'
)
foreach ($name in $load) {
    $p = Join-Path $BinDir $name
    if (-not (Test-Path $p)) { throw "missing $name" }
    try { [System.Reflection.Assembly]::LoadFrom($p) | Out-Null } catch { Write-Output "load-skip $name : $($_.Exception.Message)" }
}
[System.Runtime.InteropServices.NativeLibrary]::Load((Join-Path $nativeDir 'e_sqlite3.dll')) | Out-Null
[System.Runtime.InteropServices.NativeLibrary]::Load((Join-Path $nativeDir 'e_sqlcipher.dll')) | Out-Null
[System.Runtime.CompilerServices.RuntimeHelpers]::RunClassConstructor([Microsoft.Data.Sqlite.SqliteConnection].TypeHandle)
[SQLitePCL.raw]::SetProvider([SQLitePCL.SQLite3Provider_e_sqlcipher]::new())

function Median($xs) { $s = @($xs | Sort-Object); return $s[[int]($s.Count / 2)] }
function Fmt($xs) { return ("median={0:F2} min={1:F2} max={2:F2}" -f (Median $xs), (($xs | Measure-Object -Minimum).Minimum), (($xs | Measure-Object -Maximum).Maximum)) }
$sb = New-Object System.Text.StringBuilder
function W($s) { [void]$sb.AppendLine($s); Write-Output $s }

$keyBuffer = $key
$keyProvider = [System.Func[byte[]]]{ return $keyBuffer }
$factory = [Pencil2.Infrastructure.Data.Pencil2DbContextFactory]::new($dbPath, $keyProvider, $true, $null, $null, $null, $null)

function Timed($scriptblock, $label) {
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    & $scriptblock
    $sw.Stop()
    $ms = $sw.Elapsed.TotalMilliseconds
    W ("{0} = {1:F1} ms" -f $label, $ms)
    return $ms
}

# --- A. cold process: context, then first query (model build + options/provider + KDF)
Timed { $c = $factory.CreateDbContext(); $c.Dispose() } "A1 first_CreateDbContext"
$store = [Pencil2.Infrastructure.Repositories.EfSettingsStore]::new($factory, $null)
Timed { $t = $store.GetAsync('school_year'); [void]$t.GetAwaiter().GetResult() } "A2 first_query_EfSettingsStore_GetAsync"
W ""

# --- B. warm-pool: first execution of a NEW query shape (plan compile only?)
$identity = [Pencil2.Infrastructure.Repositories.EfSchoolIdentityStore]::new($factory, $null)
Timed { $t = $identity.GetAsync(); [void]$t.GetAwaiter().GetResult() } "B1 first_ever_EfSchoolIdentityStore_GetAsync (new query shape, warm pool)"
$warmIdentity = @()
for ($i = 0; $i -lt 10; $i++) { $sw=[System.Diagnostics.Stopwatch]::StartNew(); $t=$identity.GetAsync(); [void]$t.GetAwaiter().GetResult(); $warmIdentity += $sw.Elapsed.TotalMilliseconds }
W ("B2 same_shape_warm " + (Fmt $warmIdentity))
W ""

# --- C. cold pool with a CACHED plan: is ~650-850 ms KDF or plan compile? ------
[Microsoft.Data.Sqlite.SqliteConnection]::ClearAllPools()
Timed { $t = $identity.GetAsync(); [void]$t.GetAwaiter().GetResult() } "C1 cached_shape_after_ClearAllPools (new physical connection = KDF expected)"
Timed { $t = $identity.GetAsync(); [void]$t.GetAwaiter().GetResult() } "C2 same_shape_right_after (pool warm again)"
W ""

# --- D. another brand-new shape, warm pool (plan compile cost on this model) ---
# Make the scratch DB carry every table the probe touches.
$c = [Microsoft.Data.Sqlite.SqliteConnection]::new("Data Source=$dbPath")
$c.Open()
[void][SQLitePCL.raw]::sqlite3_key($c.Handle, $key)
$cmd = $c.CreateCommand()
$cmd.CommandText = "PRAGMA key = 'bench-passphrase-0123456789abcdef';"
[void]$cmd.ExecuteNonQuery()
$cmd.CommandText = "CREATE TABLE IF NOT EXISTS user_cycle_access (user_id INTEGER, cycle_code TEXT, PRIMARY KEY(user_id, cycle_code));"
[void]$cmd.ExecuteNonQuery()
$cmd.CommandText = "ALTER TABLE students ADD COLUMN normalizer_version TEXT;"
try { [void]$cmd.ExecuteNonQuery() } catch { }
foreach ($t in @('stage_rule_sets','subject_coefficients','exam_count_rules','subject_weight_rules')) {
    foreach ($col in @('updated_at TEXT','deleted_at TEXT','updated_by TEXT')) {
        $cmd.CommandText = "ALTER TABLE $t ADD COLUMN $col;"
        try { [void]$cmd.ExecuteNonQuery() } catch { }
    }
}
$cmd.Dispose()
$c.Dispose()

$users = [Pencil2.Infrastructure.Repositories.EfUserAdminStore]::new($factory, $null, $null, $null)
Timed { $t = $users.ListAsync(); [void]$t.GetAwaiter().GetResult() } "D1 first_ever_EfUserAdminStore_ListAsync (new shape, 2 queries, warm pool)"
$warmUsers = @()
for ($i = 0; $i -lt 10; $i++) { $sw=[System.Diagnostics.Stopwatch]::StartNew(); $t=$users.ListAsync(); [void]$t.GetAwaiter().GetResult(); $warmUsers += $sw.Elapsed.TotalMilliseconds }
W ("D2 same_shape_warm " + (Fmt $warmUsers))
W ""

# --- D3/D4. students roster: the query the profile page loads on the UI thread --
$students = [Pencil2.Infrastructure.Repositories.EfStudentRepository]::new($factory, $null, $null)
Timed { $t = $students.ListByYearAsync('2025/2026', 'collegial'); [void]$t.GetAwaiter().GetResult() } "D3 first_ever_EfStudentRepository.ListByYearAsync (new shape, 2k rows, warm pool)"
$warmStudents = @()
for ($i = 0; $i -lt 5; $i++) { $sw=[System.Diagnostics.Stopwatch]::StartNew(); $t=$students.ListByYearAsync('2025/2026','collegial'); [void]$t.GetAwaiter().GetResult(); $warmStudents += $sw.Elapsed.TotalMilliseconds }
W ("D4 same_shape_warm_2k_rows " + (Fmt $warmStudents))
$rows = $students.ListByYearAsync('2025/2026','collegial').GetAwaiter().GetResult()
W ("D5 roster_row_count=" + $rows.Count)
W ""

# --- E. rule set store: first ever call (4 queries / 4 shapes) warm pool -------
try {
    $rules = [Pencil2.Infrastructure.Data.StageRules.EfStageRuleSetStore]::new($factory, $null)
    Timed { $t = $rules.GetActiveAsync('2025/2026', 'collegial'); [void]$t.GetAwaiter().GetResult() } "E1 first_ever_EfStageRuleSetStore_GetActiveAsync (4 query shapes, warm pool)"
    $warmRules = @()
    for ($i = 0; $i -lt 10; $i++) { $sw=[System.Diagnostics.Stopwatch]::StartNew(); $t=$rules.GetActiveAsync('2025/2026','collegial'); [void]$t.GetAwaiter().GetResult(); $warmRules += $sw.Elapsed.TotalMilliseconds }
    W ("E2 same_shape_warm " + (Fmt $warmRules))
} catch { W ("E_skipped: " + $_.Exception.Message) }

W ""

# --- F. does the KDF ever come back on the normal path? 100 sequential reads ---
$hundred = @()
for ($i = 0; $i -lt 100; $i++) {
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $t = $store.GetAsync('school_year'); [void]$t.GetAwaiter().GetResult()
    $hundred += $sw.Elapsed.TotalMilliseconds
}
$spikes = @($hundred | Where-Object { $_ -gt 50 })
W ("F1 100_sequential_EfSettingsStore.GetAsync " + (Fmt $hundred) + "  spikes_over_50ms=" + $spikes.Count)
if ($spikes.Count -gt 0) { W ("   spike_values=" + (($spikes | ForEach-Object { "{0:F1}" -f $_ }) -join ',')) }
W ""

$out = Join-Path $BenchDir 'ef-shape-results.txt'
$text = "# Throwaway EF query-shape / KDF-recurrence probe (production assemblies, scratch SQLCipher DB).`r`n# No production edits, no .NET build.`r`n`r`n" + $sb.ToString()
Set-Content -Path $out -Value $text -Encoding UTF8
Write-Output "Written: $out"

