using Pencil2.Migrator.Schools.Director;
using Xunit;

namespace Pencil2.Migrator.Tests;

public sealed class SchoolDirectorDeliveryTests
{
    private static readonly Guid TenantId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly DateTimeOffset IssuedAt = new(2026, 12, 14, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task SyntheticChannelDeliversOnceAndRefusesSecondExposure()
    {
        var channel = new SyntheticSchoolDirectorDeliveryChannel();
        SchoolDirectorDelivery delivery = Delivery("secret-one");

        SchoolDirectorDeliveryReceipt first = await channel.DeliverOnceAsync(delivery);
        SchoolDirectorDeliveryReceipt second = await channel.DeliverOnceAsync(Delivery("secret-two"));

        Assert.Equal(SchoolDirectorDeliveryStatus.Delivered, first.Status);
        Assert.Equal(SchoolDirectorDeliveryStatus.AlreadyDelivered, second.Status);
        Assert.Equal(1, channel.DeliveryCount);
        Assert.True(channel.TryGetCapturedSecret(TenantId, 7, "op-1", out string? captured));
        Assert.False(channel.TryGetCapturedSecret(TenantId, 7, "op-1", out _));
        Assert.Equal("secret-one", captured);
        Assert.DoesNotContain("secret-one", first.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("secret-one", second.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SyntheticChannelCapturesDifferentOperationsIndependently()
    {
        var channel = new SyntheticSchoolDirectorDeliveryChannel();

        await channel.DeliverOnceAsync(Delivery("secret-a", operationId: "op-a"));
        SchoolDirectorDeliveryReceipt other = await channel.DeliverOnceAsync(Delivery("secret-b", operationId: "op-b"));

        Assert.Equal(SchoolDirectorDeliveryStatus.Delivered, other.Status);
        Assert.True(channel.TryGetCapturedSecret(TenantId, 7, "op-a", out string? a));
        Assert.True(channel.TryGetCapturedSecret(TenantId, 7, "op-b", out string? b));
        Assert.Equal("secret-a", a);
        Assert.Equal("secret-b", b);
    }

    [Fact]
    public void DeliveryToStringRedactsTheSecret()
    {
        string text = Delivery("do-not-print-me").ToString();

        Assert.DoesNotContain("do-not-print-me", text, StringComparison.Ordinal);
        Assert.Contains("<redacted>", text, StringComparison.Ordinal);
    }

    [Fact]
    public void TemporaryPasswordPolicyUsesSeventyTwoHours()
    {
        DateTimeOffset expires = SchoolDirectorTemporaryPasswordPolicy.ComputeExpiresAtUtc(IssuedAt);

        Assert.Equal(72, SchoolDirectorTemporaryPasswordPolicy.TemporaryPasswordLifetimeHours);
        Assert.Equal(IssuedAt.AddHours(72), expires);
        Assert.False(SchoolDirectorTemporaryPasswordPolicy.IsExpired(expires, expires.AddMilliseconds(-1)));
        Assert.True(SchoolDirectorTemporaryPasswordPolicy.IsExpired(expires, expires));
        Assert.True(SchoolDirectorTemporaryPasswordPolicy.IsExpired(expires, expires.AddHours(1)));
    }

    [Fact]
    public void TemporaryPasswordExpiryFormatRoundTrips()
    {
        string formatted = SchoolDirectorTemporaryPasswordPolicy.FormatExpiry(IssuedAt.AddHours(72));

        Assert.True(
            SchoolDirectorTemporaryPasswordPolicy.TryParseExpiry(formatted, out DateTimeOffset? parsed));
        Assert.Equal(IssuedAt.AddHours(72), parsed);
        Assert.False(SchoolDirectorTemporaryPasswordPolicy.TryParseExpiry("not-a-date", out _));
        Assert.False(SchoolDirectorTemporaryPasswordPolicy.TryParseExpiry(null, out _));
    }

    private static SchoolDirectorDelivery Delivery(string secret, string operationId = "op-1") => new(
        TenantId,
        7,
        "directeur",
        operationId,
        secret,
        SchoolDirectorTemporaryPasswordPolicy.ComputeExpiresAtUtc(IssuedAt),
        SyntheticSchoolDirectorDeliveryChannel.SyntheticChannelKind,
        "delegate-ref",
        "operator-ref");
}
