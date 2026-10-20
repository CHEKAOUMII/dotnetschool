using Pencil2.Infrastructure.Encryption;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Encryption;

/// <summary>
/// Recovery key: the last-resort unlock path (H21). Format/TryParse were only
/// read, never tested, and no test unlocked with a recovery key end to end.
/// </summary>
public sealed class RecoveryKeyTests
{
    [Fact]
    public void FormatAndTryParseRoundTripRandomKeys()
    {
        for (int i = 0; i < 50; i++)
        {
            byte[] raw = RecoveryKey.Generate();
            string formatted = RecoveryKey.Format(raw);

            Assert.Matches("^[0-9A-HJKMNP-TV-Z]{4}(-[0-9A-HJKMNP-TV-Z]{4}){7}$", formatted);
            Assert.True(RecoveryKey.TryParse(formatted, out byte[] parsed));
            Assert.Equal(raw, parsed);
        }
    }

    [Fact]
    public void TryParseNormalizesCaseSpacesAndMissingDashes()
    {
        byte[] raw = RecoveryKey.Generate();
        string formatted = RecoveryKey.Format(raw);
        string sloppy = formatted.Replace("-", string.Empty, StringComparison.Ordinal).ToLowerInvariant();

        Assert.True(RecoveryKey.TryParse(sloppy, out byte[] parsed));
        Assert.Equal(raw, parsed);
        Assert.True(RecoveryKey.TryParse(" " + formatted + " ", out _));
    }

    [Theory]
    [InlineData("")]
    [InlineData("0000")]
    [InlineData("0000-0000-0000-0000-0000-0000-0000-000I")] // I is not in the alphabet
    [InlineData("0000-0000-0000-0000-0000-0000-0000-0000-0000")]
    public void TryParseRejectsMalformedKeys(string value) =>
        Assert.False(RecoveryKey.TryParse(value, out _));

    [Fact]
    public void FormatRejectsWrongEntropyLength() =>
        Assert.Throws<ArgumentException>(() => RecoveryKey.Format(new byte[19]));

    [Fact]
    public void UnlockWithRecoveryKeyReturnsTheSameDatabaseKey()
    {
        string dir = NewDataDir();
        try
        {
            DatabaseKeyManager keys = new(dir);
            string recoveryKey = keys.Initialize("First-passw0rd!");
            byte[] expected = keys.UnlockWithDpapi();

            byte[] viaRecovery = keys.UnlockWithRecoveryKey(recoveryKey);

            Assert.Equal(expected, viaRecovery);
            Assert.Throws<KeyUnlockException>(() =>
                keys.UnlockWithRecoveryKey(RecoveryKey.Format(RecoveryKey.Generate())));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    internal static string NewDataDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "p2-keys-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }
}
