using Pencil2.Infrastructure.Encryption;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Encryption;

/// <summary>M33: the database key never leaves the source by reference.</summary>
public sealed class DatabaseKeySourceTests
{
    private static byte[] Key() => Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();

    [Fact]
    public void GetterReturnsACopy()
    {
        var source = new DatabaseKeySource();
        byte[] key = Key();
        source.Provision(key);

        byte[] first = source.Key!;
        first[0] = 0xFF;

        Assert.Equal(key[0], source.Key![0]);
    }

    [Fact]
    public void SetterStoresACopy()
    {
        var source = new DatabaseKeySource();
        byte[] key = Key();
        source.Key = key;
        key[0] = 0xFF;

        Assert.Equal(1, source.Key![0]);
    }

    [Fact]
    public void ClearZeroesAndDropsTheKey()
    {
        var source = new DatabaseKeySource();
        source.Provision(Key());

        source.Clear();

        Assert.Null(source.Key);
        Assert.False(source.IsProvisioned);
    }
}
