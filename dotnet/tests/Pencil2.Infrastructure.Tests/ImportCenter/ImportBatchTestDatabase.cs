// Shared real-SQLCipher harness for the import-batch pipeline and crash tests.
// Every instance owns a fresh temporary encrypted database, so a test can reopen
// the file after a rolled-back transaction or a terminated child process.

using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Pencil2.Domain.Common;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;

namespace Pencil2.Infrastructure.Tests.ImportCenter;

internal sealed class ImportBatchTestDatabase : IAsyncDisposable
{
    private ImportBatchTestDatabase(string directoryPath, string dbPath, byte[] key)
    {
        DirectoryPath = directoryPath;
        DbPath = dbPath;
        Key = key;
        Factory = new Pencil2DbContextFactory(
            dbPath,
            () => (byte[])key.Clone(),
            encryptionEnabled: true,
            currentUser: new TestCurrentUser());
        Scope = new AmbientDbScope(Factory);
        Unit = new EfUnitOfWork(Scope);
        BatchStore = new EfImportBatchStore(Factory, Scope, Unit);
        AuditSink = new EfImportAuditSink(Factory, TimeProvider.System, Scope);
    }

    public string DirectoryPath { get; }

    public string DbPath { get; }

    public byte[] Key { get; }

    public Pencil2DbContextFactory Factory { get; }

    public AmbientDbScope Scope { get; }

    public EfUnitOfWork Unit { get; }

    public EfImportBatchStore BatchStore { get; }

    public EfImportAuditSink AuditSink { get; }

    public static async Task<ImportBatchTestDatabase> CreateAsync()
    {
        string directoryPath = Path.Combine(
            Path.GetTempPath(), $"pencil2-import-batch-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directoryPath);
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(directoryPath, "school.db");
        var database = new ImportBatchTestDatabase(directoryPath, dbPath, key);

        try
        {
            await using Pencil2DbContext context = database.Factory.CreateDbContext();
            await context.Database.MigrateAsync();
            context.Cycles.Add(new Cycle { Code = "qualifiant", LabelAr = "ثانوي تأهيلي" });
            await context.SaveChangesAsync();
            return database;
        }
        catch
        {
            await database.DisposeAsync();
            throw;
        }
    }

    public Pencil2DbContext Open() => Factory.CreateDbContext();

    public ValueTask DisposeAsync()
    {
        TestDb.ClearPool(DbPath);
        DeleteDatabaseFiles();
        DeleteDirectory(DirectoryPath);
        return ValueTask.CompletedTask;
    }

    private void DeleteDatabaseFiles()
    {
        DeleteFile(DbPath);
        DeleteFile(DbPath + "-wal");
        DeleteFile(DbPath + "-shm");
        DeleteFile(DbPath + "-journal");
    }

    private static void DeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best effort: SQLite may still hold a handle briefly.
        }
        catch (UnauthorizedAccessException)
        {
            // Best effort cleanup for a temporary directory.
        }
    }

    private static void DeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // Best effort: SQLite may still hold a handle briefly.
        }
        catch (UnauthorizedAccessException)
        {
            // Best effort cleanup for a temporary file.
        }
    }
}

internal sealed class TestCurrentUser : ICurrentUser
{
    public long? UserId => 7;

    public string? UserName => "import-batch-test";
}
