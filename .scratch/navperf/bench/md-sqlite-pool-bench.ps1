# Throwaway pooling probe (pure PowerShell, no compilation): uses the app's own
# Microsoft.Data.Sqlite 10.0.12 + SQLitePCLRaw e_sqlcipher provider to measure
# whether ADO.NET connection pooling makes the ~650 ms SQLCipher KDF a one-time
# cost or a per-query cost, and whether OpenAsync/ExecuteScalarAsync are
# synchronous (already-completed) on the calling thread.
# Writes only under .scratch/navperf/bench/. No production edits, no .NET build.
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

$md = Join-Path $BinDir 'Microsoft.Data.Sqlite.dll'
$core = Join-Path $BinDir 'SQLitePCLRaw.core.dll'
$prov = Join-Path $BinDir 'SQLitePCLRaw.provider.e_sqlcipher.dll'
$prov3 = Join-Path $BinDir 'SQLitePCLRaw.provider.e_sqlite3.dll'
$batt = Join-Path $BinDir 'SQLitePCLRaw.batteries_v2.dll'
foreach ($a in @($core, $prov3, $prov, $batt, $md)) {
    if (-not (Test-Path $a)) { throw "missing $a" }
    [System.Reflection.Assembly]::LoadFrom($a) | Out-Null
}

New-Item -ItemType Directory -Force -Path $BenchDir | Out-Null
$BenchDir = (Resolve-Path $BenchDir).Path
$dbPath = Join-Path $BenchDir 'bench-encrypted.db'
if (-not (Test-Path $dbPath)) { throw "run sqlcipher-bench.ps1 first to create $dbPath" }
$key = [System.Text.Encoding]::UTF8.GetBytes('bench-passphrase-0123456789abcdef')

function Median($xs) {
    $s = @($xs | Sort-Object)
    return $s[[int]($s.Count / 2)]
}
function Format-List2($xs) {
    return ("median={0:F2} min={1:F2} max={2:F2}" -f (Median $xs), (($xs | Measure-Object -Minimum).Minimum), (($xs | Measure-Object -Maximum).Maximum))
}

# Make SQLCipher the active provider, mirroring SqliteConnectionFactory's static ctor:
# 1) pre-load both native modules by absolute path (LoadFrom assemblies do not probe
#    our directory for the native modules), 2) run Microsoft.Data.Sqlite's static
#    constructor first, 3) force the SQLCipher provider over the bundled stock one.
[System.Runtime.InteropServices.NativeLibrary]::Load((Join-Path $nativeDir 'e_sqlite3.dll')) | Out-Null
[System.Runtime.InteropServices.NativeLibrary]::Load((Join-Path $nativeDir 'e_sqlcipher.dll')) | Out-Null
[System.Runtime.CompilerServices.RuntimeHelpers]::RunClassConstructor([Microsoft.Data.Sqlite.SqliteConnection].TypeHandle)
[SQLitePCL.raw]::SetProvider([SQLitePCL.SQLite3Provider_e_sqlcipher]::new())
Write-Output "provider=SQLite3Provider_e_sqlcipher"

$sb = New-Object System.Text.StringBuilder
function W($s) { [void]$sb.AppendLine($s); Write-Output $s }

$b = [Microsoft.Data.Sqlite.SqliteConnectionStringBuilder]::new()
$b.DataSource = $dbPath
$cs = $b.ToString()
W "connection_string=$cs"
W "pooling_default=$($b.Pooling)"
W ""

# Exact interceptor sequence: Open -> sqlite3_key -> pragmas -> validate.
function Apply-Interceptor($c, $key) {
    $rc = [SQLitePCL.raw]::sqlite3_key($c.Handle, $key)
    if ($rc -ne 0) { throw "sqlite3_key rc=$rc" }
    $cmd = $c.CreateCommand()
    $cmd.CommandText = "PRAGMA journal_mode = WAL; PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000; PRAGMA synchronous = NORMAL; PRAGMA wal_autocheckpoint = 1000;"
    [void]$cmd.ExecuteNonQuery()
    $cmd.CommandText = "SELECT count(*) FROM sqlite_master;"
    [void]$cmd.ExecuteScalar()
    $cmd.Dispose()
}
function Exec-Scalar($c, $sql) {
    $cmd = $c.CreateCommand()
    $cmd.CommandText = $sql
    $v = $cmd.ExecuteScalar()
    $cmd.Dispose()
    return $v
}

# 1. Real per-operation sequence (new SqliteConnection -> Open -> interceptor -> query -> Dispose).
W "== 8 sequential operations: new connection -> Open -> key -> pragmas -> validate -> roster query -> Dispose =="
$totals = @()
for ($i = 0; $i -lt 8; $i++) {
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $c = [Microsoft.Data.Sqlite.SqliteConnection]::new($cs)
    $c.Open()
    $openMs = $sw.Elapsed.TotalMilliseconds
    Apply-Interceptor $c $key
    $keyedMs = $sw.Elapsed.TotalMilliseconds
    [void](Exec-Scalar $c "SELECT count(*) FROM students WHERE school_year='2025/2026' AND cycle_code='collegial';")
    $totalMs = $sw.Elapsed.TotalMilliseconds
    $c.Dispose()
    W ("op={0} open_ms={1:F2} open+key+pragmas+validate_ms={2:F2} full_op_ms={3:F2}" -f $i, $openMs, $keyedMs, $totalMs)
    $totals += $totalMs
}
W ("full_op " + (Format-List2 $totals))
W ""

# 2. Pool-warm bare Open (does Open itself re-run KDF? no key applied).
$warm = @()
for ($i = 0; $i -lt 20; $i++) {
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $c = [Microsoft.Data.Sqlite.SqliteConnection]::new($cs)
    $c.Open()
    [void](Exec-Scalar $c "SELECT count(*) FROM sqlite_master;")
    $c.Dispose()
    $warm += $sw.Elapsed.TotalMilliseconds
}
W ("pool_warm open+validate " + (Format-List2 $warm))
W ""

# 3. Is OpenAsync / ExecuteScalarAsync synchronous (already completed on return)?
[Microsoft.Data.Sqlite.SqliteConnection]::ClearAllPools()
$c = [Microsoft.Data.Sqlite.SqliteConnection]::new($cs)
$sw = [System.Diagnostics.Stopwatch]::StartNew()
$t = $c.OpenAsync()
$returnedComplete = $t.IsCompleted
$callMs = $sw.Elapsed.TotalMilliseconds
$t.GetAwaiter().GetResult()
$fullMs = $sw.Elapsed.TotalMilliseconds
$c.Dispose()
W ("cold_OpenAsync: returned_completed_sync=$returnedComplete call_ms={0:F2} total_ms={1:F2}" -f $callMs, $fullMs)

$c = [Microsoft.Data.Sqlite.SqliteConnection]::new($cs)
$c.Open()
Apply-Interceptor $c $key
$cmd = $c.CreateCommand()
$cmd.CommandText = "SELECT count(*) FROM students;"
$sw = [System.Diagnostics.Stopwatch]::StartNew()
$task = $cmd.ExecuteScalarAsync()
$returnedComplete2 = $task.IsCompleted
$callMs2 = $sw.Elapsed.TotalMilliseconds
[void]$task.GetAwaiter().GetResult()
$totalMs2 = $sw.Elapsed.TotalMilliseconds
$cmd.Dispose()
$c.Dispose()
W ("pooled_ExecuteScalarAsync: returned_completed_sync=$returnedComplete2 call_ms={0:F3} total_ms={1:F3}" -f $callMs2, $totalMs2)
W ""

# 4. After ClearAllPools (what backup/rekey does), the next operation pays KDF again.
[Microsoft.Data.Sqlite.SqliteConnection]::ClearAllPools()
$sw = [System.Diagnostics.Stopwatch]::StartNew()
$c = [Microsoft.Data.Sqlite.SqliteConnection]::new($cs)
$c.Open()
Apply-Interceptor $c $key
[void](Exec-Scalar $c "SELECT count(*) FROM students;")
$c.Dispose()
W ("after_ClearAllPools_first_op_ms={0:F2}" -f $sw.Elapsed.TotalMilliseconds)
W ""

# 5. What a single pooled query costs including the interceptor after warm-up.
$c = [Microsoft.Data.Sqlite.SqliteConnection]::new($cs)
$c.Open()
Apply-Interceptor $c $key
$c.Dispose()
$pooled = @()
for ($i = 0; $i -lt 20; $i++) {
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $c = [Microsoft.Data.Sqlite.SqliteConnection]::new($cs)
    $c.Open()
    Apply-Interceptor $c $key
    [void](Exec-Scalar $c "SELECT count(*) FROM students WHERE school_year='2025/2026' AND cycle_code='collegial';")
    $c.Dispose()
    $pooled += $sw.Elapsed.TotalMilliseconds
}
W ("warm_pooled_full_op " + (Format-List2 $pooled))

$out = Join-Path $BenchDir 'pool-results.txt'
$text = "# Throwaway pooling probe (Microsoft.Data.Sqlite 10.0.12 + SQLitePCLRaw e_sqlcipher, production native DLL)`r`n# No production edits, no .NET build.`r`n`r`n" + $sb.ToString()
Set-Content -Path $out -Value $text -Encoding UTF8
Write-Output "Written: $out"
