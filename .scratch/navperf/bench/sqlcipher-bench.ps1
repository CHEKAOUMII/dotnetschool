# Throwaway read-only measurement bench for the Pencil2 navigation perf audit.
# Loads the PRODUCTION SQLCipher native DLL (e_sqlcipher.dll from the app's build
# output) via P/Invoke and times:
#   * SQLCipher KDF cost when a NEW physical connection is opened + keyed
#     (what Pencil2DbContextFactory's SqlitePragmaInterceptor does on ConnectionOpened)
#   * the cost of calling sqlite3_key AGAIN on an already-keyed live handle
#     (what the interceptor does when EF re-opens a POOLED Microsoft.Data.Sqlite connection)
#   * the per-open pragma + "SELECT count(*) FROM sqlite_master" validation cost
#   * representative page queries against a 2k-row encrypted database
# Writes only under .scratch/navperf/bench/. Does NOT touch production code or run a build.

param(
    [string]$BenchDir = (Join-Path $PSScriptRoot '.'),
    [string]$NativeDll = ''
)

$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($NativeDll)) {
    $repoRoot = Resolve-Path (Join-Path $PSScriptRoot '..\..\..')
    $NativeDll = Join-Path $repoRoot 'dotnet\src\Pencil2.App\bin\Debug\net10.0-windows\runtimes\win-x64\native\e_sqlcipher.dll'
}
if (-not (Test-Path $NativeDll)) { throw "SQLCipher native DLL not found: $NativeDll" }
$nativeDir = Split-Path -Parent $NativeDll
$env:PATH = "$nativeDir;$env:PATH"
Write-Output "Native SQLCipher: $NativeDll"

New-Item -ItemType Directory -Force -Path $BenchDir | Out-Null
$BenchDir = (Resolve-Path $BenchDir).Path

$csharp = @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

public static class SqlCipherBench
{
    private const int SQLITE_OK = 0;
    private const int SQLITE_OPEN_READWRITE = 0x00000002;
    private const int SQLITE_OPEN_CREATE = 0x00000004;

    // Add-Type assemblies have no Location, so PowerShell's DllImport resolver
    // cannot find the native library. Load it explicitly by absolute path.
    public static string DllPath;
    private static IntPtr lib;
    private static bool initialized;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ExecCallback(IntPtr arg, int ncol, IntPtr values, IntPtr names);

    private delegate int OpenV2Fn([MarshalAs(UnmanagedType.LPUTF8Str)] string filename, out IntPtr db, int flags, IntPtr vfs);
    private delegate int KeyFn(IntPtr db, byte[] pKey, int nKey);
    private delegate int ExecCbFn(IntPtr arg, int ncol, IntPtr values, IntPtr names);
    private delegate int ExecFn(IntPtr db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, IntPtr callback, IntPtr arg, out IntPtr errmsg);
    private delegate int ExecCb2Fn(IntPtr db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, ExecCbFn callback, IntPtr arg, out IntPtr errmsg);
    private delegate int CloseFn(IntPtr db);
    private delegate IntPtr ErrMsgFn(IntPtr db);
    private delegate void FreeFn(IntPtr p);

    private static OpenV2Fn open_v2;
    private static KeyFn key_fn;
    private static ExecFn exec_fn;
    private static ExecCb2Fn exec_cb_fn;
    private static CloseFn close_fn;
    private static ErrMsgFn errmsg_fn;
    private static FreeFn free_fn;

    private static void Init()
    {
        if (initialized) return;
        lib = NativeLibrary.Load(DllPath);
        open_v2 = Marshal.GetDelegateForFunctionPointer<OpenV2Fn>(NativeLibrary.GetExport(lib, "sqlite3_open_v2"));
        key_fn = Marshal.GetDelegateForFunctionPointer<KeyFn>(NativeLibrary.GetExport(lib, "sqlite3_key"));
        exec_fn = Marshal.GetDelegateForFunctionPointer<ExecFn>(NativeLibrary.GetExport(lib, "sqlite3_exec"));
        exec_cb_fn = Marshal.GetDelegateForFunctionPointer<ExecCb2Fn>(NativeLibrary.GetExport(lib, "sqlite3_exec"));
        close_fn = Marshal.GetDelegateForFunctionPointer<CloseFn>(NativeLibrary.GetExport(lib, "sqlite3_close"));
        errmsg_fn = Marshal.GetDelegateForFunctionPointer<ErrMsgFn>(NativeLibrary.GetExport(lib, "sqlite3_errmsg"));
        free_fn = Marshal.GetDelegateForFunctionPointer<FreeFn>(NativeLibrary.GetExport(lib, "sqlite3_free"));
        initialized = true;
    }

    private static int sqlite3_open_v2(string filename, out IntPtr db, int flags, IntPtr vfs)
    {
        Init();
        return open_v2(filename, out db, flags, vfs);
    }

    private static int sqlite3_key(IntPtr db, byte[] pKey, int nKey)
    {
        Init();
        return key_fn(db, pKey, nKey);
    }

    private static int sqlite3_exec(IntPtr db, string sql, IntPtr callback, IntPtr arg, out IntPtr errmsg)
    {
        Init();
        return exec_fn(db, sql, callback, arg, out errmsg);
    }

    private static int sqlite3_exec(IntPtr db, string sql, ExecCallback callback, IntPtr arg, out IntPtr errmsg)
    {
        Init();
        IntPtr fn = Marshal.GetFunctionPointerForDelegate(callback);
        return exec_fn(db, sql, fn, arg, out errmsg);
    }

    private static int sqlite3_close(IntPtr db)
    {
        Init();
        return close_fn(db);
    }

    private static IntPtr sqlite3_errmsg(IntPtr db)
    {
        Init();
        return errmsg_fn(db);
    }

    private static void sqlite3_free(IntPtr p)
    {
        Init();
        free_fn(p);
    }

    public sealed class Timing
    {
        public string Name;
        public List<double> Ms = new List<double>();
        public double Median { get { var s = Ms.OrderBy(x => x).ToList(); return s.Count == 0 ? 0 : s[s.Count / 2]; } }
        public double Min { get { return Ms.Count == 0 ? 0 : Ms.Min(); } }
        public double Max { get { return Ms.Count == 0 ? 0 : Ms.Max(); } }
        public double Mean { get { return Ms.Count == 0 ? 0 : Ms.Average(); } }
    }

    private static IntPtr Open(string path)
    {
        IntPtr db;
        int rc = sqlite3_open_v2(path, out db, SQLITE_OPEN_READWRITE | SQLITE_OPEN_CREATE, IntPtr.Zero);
        if (rc != SQLITE_OK) throw new InvalidOperationException("open rc=" + rc);
        return db;
    }

    private static void Must(int rc, IntPtr db, string what)
    {
        if (rc != SQLITE_OK)
        {
            string msg = Marshal.PtrToStringUTF8(sqlite3_errmsg(db)) ?? "?";
            throw new InvalidOperationException(what + " rc=" + rc + " " + msg);
        }
    }

    private static void Exec(IntPtr db, string sql)
    {
        IntPtr err;
        int rc = sqlite3_exec(db, sql, IntPtr.Zero, IntPtr.Zero, out err);
        if (err != IntPtr.Zero) sqlite3_free(err);
        Must(rc, db, "exec");
    }

    private static void Key(IntPtr db, byte[] key)
    {
        Must(sqlite3_key(db, key, key.Length), db, "sqlite3_key");
    }

    // The exact SQL batch SqlitePragmaInterceptor runs after the key.
    private const string StandardPragmas =
        "PRAGMA journal_mode = WAL; PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000; " +
        "PRAGMA synchronous = NORMAL; PRAGMA wal_autocheckpoint = 1000;";

    // The validation statement SqliteConnectionFactory.Validate runs on every open.
    private const string ValidateSql = "SELECT count(*) FROM sqlite_master;";

    public static string Run(string benchDir, byte[] key)
    {
        StringBuilder report = new StringBuilder();
        report.AppendLine("bench_dir=" + benchDir);
        report.AppendLine("utc=" + DateTime.UtcNow.ToString("O"));
        report.AppendLine("sqlcipher_version=" + Scalar(OpenKeyedInMemory(), "PRAGMA cipher_version;"));
        report.AppendLine();

        string encPath = Path.Combine(benchDir, "bench-encrypted.db");
        string plainPath = Path.Combine(benchDir, "bench-plain.db");

        BuildEncrypted(encPath, key);
        BuildPlain(plainPath);

        var longFile = new FileInfo(encPath);
        report.AppendLine("encrypted_db_bytes=" + longFile.Length);
        report.AppendLine("plain_db_bytes=" + new FileInfo(plainPath).Length);
        report.AppendLine();

        // ---- 1. open + key + validate on a FRESH physical connection ----------
        var freshOpenKey = new Timing { Name = "fresh_connection_open_key_validate" };
        for (int i = 0; i < 8; i++)
        {
            var sw = Stopwatch.StartNew();
            IntPtr db = Open(encPath);
            Key(db, key);
            Exec(db, ValidateSql);
            sw.Stop();
            sqlite3_close(db);
            freshOpenKey.Ms.Add(sw.Elapsed.TotalMilliseconds);
        }
        Add(report, freshOpenKey);

        // ---- 2. sqlite3_key AGAIN on an already-keyed live handle ------------
        // This is what happens when EF re-opens a POOLED Microsoft.Data.Sqlite
        // connection: same native handle, interceptor runs ApplyKeyAndPragmas again.
        var repeatKey = new Timing { Name = "repeat_sqlite3_key_on_live_keyed_handle" };
        var repeatKeyNoQuery = new Timing { Name = "repeat_sqlite3_key_only" };
        {
            IntPtr db = Open(encPath);
            Key(db, key);
            Exec(db, "SELECT count(*) FROM students;");
            for (int i = 0; i < 8; i++)
            {
                var sw = Stopwatch.StartNew();
                Key(db, key);
                sw.Stop();
                repeatKeyNoQuery.Ms.Add(sw.Elapsed.TotalMilliseconds);

                sw.Restart();
                Key(db, key);
                Exec(db, ValidateSql);
                sw.Stop();
                repeatKey.Ms.Add(sw.Elapsed.TotalMilliseconds);
            }
            sqlite3_close(db);
        }
        Add(report, repeatKey);
        Add(report, repeatKeyNoQuery);

        // ---- 3. full per-query cycle with a fresh handle (pool disabled) -----
        // open -> key -> pragmas -> validate -> roster query -> close
        var fullCycle = new Timing { Name = "per_query_cycle_fresh_handle(key+pragmas+validate+roster)" };
        var perQueryOpenClose = new Timing { Name = "per_query_open_key_pragmas_validate(no data query)" };
        for (int i = 0; i < 8; i++)
        {
            var sw = Stopwatch.StartNew();
            IntPtr db = Open(encPath);
            Key(db, key);
            Exec(db, StandardPragmas);
            Exec(db, ValidateSql);
            sw.Stop();
            perQueryOpenClose.Ms.Add(sw.Elapsed.TotalMilliseconds);

            sw.Restart();
            Exec(db, RosterSql);
            sw.Stop();
            fullCycle.Ms.Add(sw.Elapsed.TotalMilliseconds + perQueryOpenClose.Ms[perQueryOpenClose.Ms.Count - 1]);
            sqlite3_close(db);
        }
        Add(report, perQueryOpenClose);
        Add(report, fullCycle);

        // ---- 4. pooled-handle per-query cycle --------------------------------
        // same handle kept alive: per query the interceptor still runs key+pragmas+validate
        var pooledCycle = new Timing { Name = "per_query_cycle_pooled_handle(key+pragmas+validate+roster)" };
        var pooledNoKey = new Timing { Name = "per_query_pooled_no_key(pragmas+validate+roster)" };
        {
            IntPtr db = Open(encPath);
            Key(db, key);
            Exec(db, StandardPragmas);
            for (int i = 0; i < 8; i++)
            {
                var sw = Stopwatch.StartNew();
                Key(db, key);
                Exec(db, StandardPragmas);
                Exec(db, ValidateSql);
                Exec(db, RosterSql);
                sw.Stop();
                pooledCycle.Ms.Add(sw.Elapsed.TotalMilliseconds);

                sw.Restart();
                Exec(db, StandardPragmas);
                Exec(db, ValidateSql);
                Exec(db, RosterSql);
                sw.Stop();
                pooledNoKey.Ms.Add(sw.Elapsed.TotalMilliseconds);
            }
            sqlite3_close(db);
        }
        Add(report, pooledCycle);
        Add(report, pooledNoKey);

        // ---- 5. individual page queries on a warm pooled handle -------------
        IntPtr warm = Open(encPath);
        Key(warm, key);
        Exec(warm, StandardPragmas);
        Exec(warm, ValidateSql);
        Add(report, Measure(warm, "q_students_roster_2000_rows", RosterSql, 10));
        Add(report, Measure(warm, "q_students_count_year_cycle", "SELECT count(*) FROM students WHERE school_year='2025/2026' AND cycle_code='collegial';", 10));
        Add(report, Measure(warm, "q_students_by_code", "SELECT * FROM students WHERE code='M000123' AND school_year='2025/2026' AND cycle_code='collegial';", 10));
        Add(report, Measure(warm, "q_school_identity_all", "SELECT * FROM school_identity;", 10));
        Add(report, Measure(warm, "q_users_all", "SELECT * FROM users ORDER BY id;", 10));
        Add(report, Measure(warm, "q_audit_recent", "SELECT * FROM audit_log WHERE entity_type IN ('Student','Grade','Absence','ImportRun') ORDER BY utc_at DESC LIMIT 15;", 10));
        Add(report, Measure(warm, "q_ruleset_active", "SELECT * FROM stage_rule_sets WHERE school_year='2025/2026' AND status='active' ORDER BY revision DESC LIMIT 1;", 10));
        Add(report, Measure(warm, "q_coefficients_by_ruleset_cycle", "SELECT * FROM subject_coefficients WHERE ruleset_id=1 AND cycle_code='collegial' ORDER BY level_code, stream_code, subject_code;", 10));
        Add(report, Measure(warm, "q_profile_tabs", "SELECT * FROM student_profile_data WHERE student_code='M000123' AND school_year='2025/2026';", 10));
        Add(report, Measure(warm, "q_pragmas_only", StandardPragmas, 10));
        Add(report, Measure(warm, "q_validate_sqlite_master", ValidateSql, 10));
        sqlite3_close(warm);

        // ---- 6. plaintext equivalent (isolate crypto cost) ------------------
        IntPtr plain = Open(plainPath);
        Exec(plain, StandardPragmas);
        Add(report, Measure(plain, "plain_q_students_roster_2000_rows", RosterSql, 10));
        sqlite3_close(plain);

        // ---- 7. plaintext open/validate cycle ------------------------------
        var plainCycle = new Timing { Name = "plain_per_query_cycle_fresh_handle(pragmas+validate+roster)" };
        for (int i = 0; i < 8; i++)
        {
            var sw = Stopwatch.StartNew();
            IntPtr db = Open(plainPath);
            Exec(db, StandardPragmas);
            Exec(db, ValidateSql);
            Exec(db, RosterSql);
            sw.Stop();
            plainCycle.Ms.Add(sw.Elapsed.TotalMilliseconds);
            sqlite3_close(db);
        }
        Add(report, plainCycle);

        // ---- 8. scaling: 10k-row roster query on encrypted db ---------------
        // build once (2k -> 10k) in a separate file to show data-dependent cost.
        string enc10k = Path.Combine(benchDir, "bench-encrypted-10k.db");
        if (!File.Exists(enc10k) || new FileInfo(enc10k).Length < 1_000_000)
        {
            BuildEncrypted(enc10k, key, 10000);
        }
        IntPtr big = Open(enc10k);
        Key(big, key);
        Exec(big, StandardPragmas);
        Exec(big, ValidateSql);
        Add(report, Measure(big, "q_students_roster_10000_rows", RosterSql, 5));
        Add(report, Measure(big, "q_students_count_10000", "SELECT count(*) FROM students WHERE school_year='2025/2026' AND cycle_code='collegial';", 5));
        sqlite3_close(big);
        report.AppendLine("encrypted_10k_db_bytes=" + new FileInfo(enc10k).Length);

        return report.ToString();
    }

    private const string RosterSql =
        "SELECT id, code, full_name, family_name, normalized_full_name, birth_date, birth_place, gender, " +
        "section, level, school_name, school_year, status, registration_type, cycle_code, created_at, updated_at, deleted_at " +
        "FROM students WHERE school_year='2025/2026' AND cycle_code='collegial' ORDER BY section, full_name;";

    private static Timing Measure(IntPtr db, string name, string sql, int iterations)
    {
        var t = new Timing { Name = name };
        // one warm-up
        Exec(db, sql);
        for (int i = 0; i < iterations; i++)
        {
            var sw = Stopwatch.StartNew();
            Exec(db, sql);
            sw.Stop();
            t.Ms.Add(sw.Elapsed.TotalMilliseconds);
        }
        return t;
    }

    private static void Add(StringBuilder report, Timing t)
    {
        report.AppendLine(string.Format(
            "TIMING\t{0}\tn={1}\tmedian_ms={2:F3}\tmin_ms={3:F3}\tmax_ms={4:F3}\tmean_ms={5:F3}",
            t.Name, t.Ms.Count, t.Median, t.Min, t.Max, t.Mean));
    }

    private static IntPtr OpenKeyedInMemory()
    {
        IntPtr db;
        sqlite3_open_v2(":memory:", out db, SQLITE_OPEN_READWRITE | SQLITE_OPEN_CREATE, IntPtr.Zero);
        return db;
    }

    private static string Scalar(IntPtr db, string sql)
    {
        // Use a tiny wrapper: exec with a callback is overkill; use sqlite3_exec and
        // rely on a prepared-free approach is not available here, so emulate via
        // count of rows using exec (value not needed for version since we print
        // a dummy marker). Instead, use sqlite3_exec with a static callback.
        IntPtr err;
        var sb = new StringBuilder();
        int rc = sqlite3_exec(db, sql, Callback, IntPtr.Zero, out err);
        if (err != IntPtr.Zero) sqlite3_free(err);
        if (rc != SQLITE_OK) return "<error rc=" + rc + ">";
        return LastScalar;
    }

    private static string LastScalar = string.Empty;

    private static int Callback(IntPtr arg, int ncol, IntPtr values, IntPtr names)
    {
        if (ncol > 0)
        {
            string v = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(values));
            if (v != null) LastScalar = v;
        }
        return 0;
    }

    private static void BuildEncrypted(string path, byte[] key, int studentCount = 2000)
    {
        if (File.Exists(path)) File.Delete(path);
        IntPtr db = Open(path);
        Key(db, key);
        Exec(db, SchemaSql);
        Exec(db, SeedSql(studentCount));
        Exec(db, "PRAGMA wal_checkpoint(TRUNCATE);");
        sqlite3_close(db);
        // close leaves no WAL; remove sidecars just in case
        foreach (string side in new[] { path + "-wal", path + "-shm" })
        {
            if (File.Exists(side)) File.Delete(side);
        }
    }

    private static void BuildPlain(string path)
    {
        if (File.Exists(path)) File.Delete(path);
        IntPtr db = Open(path);
        Exec(db, SchemaSql);
        Exec(db, SeedSql(2000));
        Exec(db, "PRAGMA wal_checkpoint(TRUNCATE);");
        sqlite3_close(db);
        foreach (string side in new[] { path + "-wal", path + "-shm" })
        {
            if (File.Exists(side)) File.Delete(side);
        }
    }

    private const string SchemaSql = @"
CREATE TABLE students (
  id INTEGER PRIMARY KEY AUTOINCREMENT, code TEXT NOT NULL, full_name TEXT NOT NULL, family_name TEXT,
  normalized_full_name TEXT, birth_date TEXT, birth_place TEXT, gender TEXT, section TEXT, level TEXT,
  school_name TEXT, school_year TEXT, status TEXT, registration_type TEXT, cycle_code TEXT,
  created_at TEXT, updated_at TEXT, deleted_at TEXT);
CREATE UNIQUE INDEX ux_students_code_year ON students(code, school_year) WHERE deleted_at IS NULL;
CREATE INDEX ix_students_year_cycle_section ON students(school_year, cycle_code, section);
CREATE INDEX ix_students_year_cycle_status ON students(school_year, cycle_code, status);
CREATE INDEX ix_students_year_cycle_name ON students(school_year, cycle_code, normalized_full_name);
CREATE TABLE users (id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL, email TEXT, role TEXT,
  password_hash TEXT, disabled INTEGER, must_change_password INTEGER, last_login_at TEXT, created_at TEXT);
CREATE UNIQUE INDEX ux_users_email ON users(email);
CREATE INDEX ix_users_name ON users(name);
CREATE TABLE school_identity (key TEXT PRIMARY KEY, value TEXT NOT NULL);
CREATE TABLE settings (key TEXT PRIMARY KEY, value TEXT);
CREATE TABLE audit_log (id INTEGER PRIMARY KEY AUTOINCREMENT, utc_at TEXT NOT NULL, actor_user_id INTEGER,
  action TEXT, entity_type TEXT, entity_id TEXT, cycle_code TEXT, before_json TEXT, after_json TEXT, reason TEXT);
CREATE INDEX ix_audit_entity ON audit_log(entity_type, entity_id);
CREATE INDEX ix_audit_utc ON audit_log(utc_at);
CREATE TABLE stage_rule_sets (id INTEGER PRIMARY KEY AUTOINCREMENT, school_year TEXT, revision INTEGER,
  status TEXT, created_by TEXT, reason TEXT, created_at TEXT);
CREATE UNIQUE INDEX ux_rule_sets_year_rev ON stage_rule_sets(school_year, revision);
CREATE TABLE subject_coefficients (id INTEGER PRIMARY KEY AUTOINCREMENT, ruleset_id INTEGER, cycle_code TEXT,
  level_code TEXT, stream_code TEXT, subject_code TEXT, coefficient REAL, source TEXT, updated_by TEXT, reason TEXT);
CREATE INDEX ix_coefficients ON subject_coefficients(ruleset_id, cycle_code, level_code, stream_code, subject_code, source);
CREATE TABLE exam_count_rules (id INTEGER PRIMARY KEY AUTOINCREMENT, ruleset_id INTEGER, cycle_code TEXT,
  level_code TEXT, subject_code TEXT, exam_count INTEGER, source TEXT, updated_by TEXT, reason TEXT);
CREATE INDEX ix_exam_count ON exam_count_rules(ruleset_id, cycle_code, level_code, subject_code, source);
CREATE TABLE subject_weight_rules (id INTEGER PRIMARY KEY AUTOINCREMENT, ruleset_id INTEGER, cycle_code TEXT,
  subject_code TEXT, exam_weight_bps INTEGER, activity_weight_bps INTEGER, source TEXT, updated_by TEXT, reason TEXT);
CREATE INDEX ix_weights ON subject_weight_rules(ruleset_id, cycle_code, subject_code, source);
CREATE TABLE student_profile_data (id INTEGER PRIMARY KEY AUTOINCREMENT, student_code TEXT, tab_key TEXT,
  school_year TEXT, data_json TEXT, updated_by TEXT, created_at TEXT, updated_at TEXT, deleted_at TEXT);
CREATE UNIQUE INDEX ux_profile ON student_profile_data(student_code, tab_key, school_year) WHERE deleted_at IS NULL;
";

    private static string SeedSql(int students)
    {
        var sb = new StringBuilder();
        sb.Append("BEGIN;");
        for (int i = 0; i < students; i++)
        {
            string year = i % 4 == 0 ? "2024/2025" : "2025/2026";
            string cycle = i % 4 == 1 ? "qualifiant" : "collegial";
            string section = "S" + (i % 24).ToString("D2");
            string status = i % 11 == 0 ? "inactive" : "active";
            string code = "M" + i.ToString("D6");
            string name = "التلميذ رقم " + i;
            sb.Append("INSERT INTO students(code, full_name, family_name, normalized_full_name, birth_date, birth_place, gender, section, level, school_name, school_year, status, registration_type, cycle_code, created_at, updated_at) VALUES('")
              .Append(code).Append("','").Append(name).Append("','").Append("عائلة ").Append(i).Append("','")
              .Append("التلميذ رقم ").Append(i).Append("','2010-0").Append((i % 9) + 1).Append("-1").Append((i % 9) + 1)
              .Append("','Casablanca','").Append(i % 2 == 0 ? "M" : "F").Append("','").Append(section).Append("','")
              .Append("L").Append(i % 6).Append("','مؤسسة الاختبار','").Append(year).Append("','").Append(status)
              .Append("','new','").Append(cycle).Append("','2025-09-01T00:00:00.000Z','2025-09-01T00:00:00.000Z');");
        }
        for (int i = 1; i <= 19; i++)
        {
            sb.Append("INSERT INTO users(name,email,role,password_hash,disabled,must_change_password,last_login_at,created_at) VALUES('user")
              .Append(i).Append("','user").Append(i).Append("@school.ma','").Append(i % 7 == 0 ? "admin" : "teacher")
              .Append("','hash',0,0,NULL,'2025-09-01T00:00:00.000Z');");
        }
        string[] keys = { "country", "ministry", "academy", "directorate", "school_name", "school_code", "director_name", "director_title", "city", "commune", "school_year", "logo_scale", "seal_scale", "signature_scale", "footer_text" };
        foreach (string k in keys) sb.Append("INSERT INTO school_identity(key,value) VALUES('").Append(k).Append("','value');");
        for (int i = 1; i <= 4; i++)
        {
            sb.Append("INSERT INTO stage_rule_sets(school_year,revision,status,created_by,reason,created_at) VALUES('2025/2026',")
              .Append(i).Append(",'").Append(i == 4 ? "active" : "archived").Append("','admin','seed','2025-09-01T00:00:00.000Z');");
        }
        for (int i = 0; i < 250; i++)
        {
            sb.Append("INSERT INTO subject_coefficients(ruleset_id,cycle_code,level_code,stream_code,subject_code,coefficient,source,updated_by,reason) VALUES(4,'collegial','L")
              .Append(i % 6).Append("','S").Append(i % 10).Append("','MAT").Append(i % 20).Append("',").Append((i % 5) + 1).Append(".0,'official','admin','seed');");
            sb.Append("INSERT INTO exam_count_rules(ruleset_id,cycle_code,level_code,subject_code,exam_count,source,updated_by,reason) VALUES(4,'collegial','L")
              .Append(i % 6).Append("','MAT").Append(i % 20).Append("',2,'official','admin','seed');");
            if (i < 100)
            {
                sb.Append("INSERT INTO subject_weight_rules(ruleset_id,cycle_code,subject_code,exam_weight_bps,activity_weight_bps,source,updated_by,reason) VALUES(4,'collegial','MAT")
                  .Append(i % 20).Append("',7500,2500,'official','admin','seed');");
            }
        }
        for (int i = 0; i < 1200; i++)
        {
            string entity = i % 4 == 0 ? "Grade" : i % 4 == 1 ? "Student" : i % 4 == 2 ? "Absence" : "ImportRun";
            sb.Append("INSERT INTO audit_log(utc_at,actor_user_id,action,entity_type,entity_id,cycle_code,before_json,after_json,reason) VALUES('2026-0")
              .Append((i % 9) + 1).Append("-1").Append((i % 9) + 1).Append("T10:00:00.000Z',1,'update','")
              .Append(entity).Append("','").Append(i).Append("','collegial','{}','{}',NULL);");
        }
        for (int i = 0; i < 10; i++)
        {
            sb.Append("INSERT INTO student_profile_data(student_code,tab_key,school_year,data_json,updated_by,created_at,updated_at) VALUES('M000123','")
              .Append(new[] { "economic", "social", "health", "followup", "guidance" }[i % 5]).Append("_").Append(i)
              .Append("','2025/2026','{}','admin','2025-09-01T00:00:00.000Z','2025-09-01T00:00:00.000Z');");
        }
        sb.Append("COMMIT;");
        return sb.ToString();
    }
}
'@

Add-Type -TypeDefinition $csharp -Language CSharp

$keyBytes = [System.Text.Encoding]::UTF8.GetBytes('bench-passphrase-0123456789abcdef')
[SqlCipherBench]::DllPath = $NativeDll
try {
    $report = [SqlCipherBench]::Run($BenchDir, $keyBytes)
} catch {
    Write-Output $_.Exception.ToString()
    throw
}

$outPath = Join-Path $BenchDir 'bench-results.txt'
$header = @"
# Pencil2 navigation perf audit - SQLCipher micro-benchmark
# Throwaway measurement: loads the app's production e_sqlcipher.dll directly,
# builds a scratch encrypted DB (2k students / 10k variant), and times KDF +
# per-connection pragma/validation + representative page queries.
# No production code was modified and no .NET build/run was performed.
"@
$text = $header + "`r`n`r`n" + $report
Set-Content -Path $outPath -Value $text -Encoding UTF8
Write-Output $report
Write-Output "`r`nWritten: $outPath"
