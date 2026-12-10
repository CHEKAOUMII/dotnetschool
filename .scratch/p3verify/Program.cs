using Microsoft.EntityFrameworkCore;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Encryption;
using System.Security.Cryptography;
using System.Data.Common;
using System.Globalization;
using System.Text;

var backup = Path.GetFullPath(args[0]);
bool live = args.Length == 3 && args[2] == "live";
if (!File.Exists(Path.Combine(backup,"keys.json"))) throw new Exception("No backup key");
string source=Path.Combine(backup,"pencil2.db"), target=Path.GetFullPath(args[1]);
if (source.Equals(target,StringComparison.OrdinalIgnoreCase)) throw new Exception("Backup must remain intact");
if (!live) { Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(source,target,false); }
else if (!File.Exists(target) || new[]{"-wal","-journal"}.Any(s=>File.Exists(target+s))) throw new Exception("Target unavailable for offline migration");
static string FileDigest(string p) { using var f=File.OpenRead(p); return Convert.ToHexString(SHA256.HashData(f)); }
if(FileDigest(target)!=FileDigest(source)) throw new Exception("Backup and target differ");
byte[] key=DatabaseKeyManager.UnlockKeyFileWithDpapi(Path.Combine(backup,"keys.json"));
try {
var factory=new Pencil2DbContextFactory(target,()=>(byte[])key.Clone(),true);
await using var db=factory.CreateDbContext();
await db.Database.OpenConnectionAsync();
var conn=db.Database.GetDbConnection();
string[] Query(string sql){using var cmd=conn.CreateCommand();cmd.CommandText=sql;using var r=cmd.ExecuteReader();var list=new List<string>();while(r.Read())list.Add(r.GetString(0)); return list.ToArray();}
void Check(){if(!Query("PRAGMA integrity_check").SequenceEqual(new[]{"ok"})||Query("SELECT 'invalid' FROM pragma_foreign_key_check LIMIT 1").Length!=0) throw new Exception("Integrity verification failed");}
static string Id(string s)=>"\""+s.Replace("\"","\"\"")+"\"";
string Snapshot(){
using var h=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
void Add(string s){byte[] bytes=Encoding.UTF8.GetBytes(s);h.AppendData(BitConverter.GetBytes(bytes.Length));h.AppendData(bytes);}
foreach(var t in Query("SELECT name FROM sqlite_schema WHERE type='table' AND name NOT LIKE 'sqlite_%' AND name NOT LIKE '__EFMigrations%' ORDER BY name")){
Add(t);var cols=Query("SELECT name FROM pragma_table_info("+Id(t)+") ORDER BY lower(replace(name,'_',''))");
using var cmd=conn.CreateCommand();cmd.CommandText="SELECT "+string.Join(",",cols.Select(Id))+" FROM "+Id(t)+" ORDER BY rowid";
using var r=cmd.ExecuteReader();while(r.Read()){for(int i=0;i<r.FieldCount;i++){var v=r.GetValue(i);Add(v.GetType().Name);Add(v is byte[] b?Convert.ToHexString(b):Convert.ToString(v,CultureInfo.InvariantCulture)??"");}}
}
foreach(var s in Query("SELECT name||':'||seq FROM sqlite_sequence WHERE seq>0 AND name NOT LIKE '__EFMigrations%' ORDER BY name")) Add(s);
return Convert.ToHexString(h.GetHashAndReset());}
Check();var before=Snapshot();var old=(await db.Database.GetAppliedMigrationsAsync()).Last();
if(!old.Contains("0032_")) throw new Exception("Expected 0032");
async Task Up(){await SqliteMigrationRunner.MigrateAsync(db);Check();if(Snapshot()!=before) throw new Exception("Stored data changed");if(!(await db.Database.GetAppliedMigrationsAsync()).Last().Contains("0033_"))throw new Exception("Migration history mismatch");}
await Up();await Up();
Console.WriteLine("0033 applied twice; integrity, FK, retained rows and sequences verified");
Console.WriteLine(string.Join("\n",Query("SELECT 'plan' WHERE 0")));
using(var cmd=conn.CreateCommand()){cmd.CommandText="EXPLAIN QUERY PLAN SELECT student_code,subject,semester FROM grades WHERE school_year='2026/2027' AND cycle_code='primary' AND section='A' AND deleted_at IS NULL ORDER BY student_code,subject,semester";using var r=cmd.ExecuteReader();while(r.Read()) Console.WriteLine(r.GetString(3));}
if(!live){await SqliteMigrationRunner.MigrateToAsync(db,old);Check();if(Snapshot()!=before)throw new Exception("Rollback changed data");await Up();Console.WriteLine("0032 downgrade and re-upgrade verified");}
} finally { CryptographicOperations.ZeroMemory(key); }
