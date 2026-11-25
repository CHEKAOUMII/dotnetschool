using Pencil2.Domain.Common;
using Xunit;

namespace Pencil2.Domain.Tests.Common;

public sealed class AuditableEntityTests
{
    private sealed class StubEntity : AuditableEntity
    {
    }

    [Fact]
    public void NewEntityIsNotDeleted()
    {
        StubEntity entity = new();
        Assert.False(entity.IsDeleted);
        Assert.Null(entity.DeletedAt);
    }

    [Fact]
    public void SettingDeletedAtMarksDeleted()
    {
        StubEntity entity = new() { DeletedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) };
        Assert.True(entity.IsDeleted);
    }
}
