// Test-assembly init: pin the SQLCipher provider before xUnit starts parallel
// test threads. Without this, the first test to touch SQLite can bind the
// vanilla e_sqlite3 provider, and a later EnsureInitialized() swaps it
// mid-flight for SQLCipher — orphaning live native handles (native AV that
// aborts the whole test run).
using System.Runtime.CompilerServices;
using Pencil2.Infrastructure.Encryption;

namespace Pencil2.Infrastructure.Tests;

internal static class SqliteProviderInit
{
    [ModuleInitializer]
    internal static void Initialize() => SqliteConnectionFactory.EnsureInitialized();
}
