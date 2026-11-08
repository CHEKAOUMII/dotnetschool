using Pencil2.App.StageRules;
using Pencil2.Application.StageRules;
using Xunit;

namespace Pencil2.App.Tests.StageRules;

public sealed class StageRulesRowsTests
{
    [Fact]
    public void ChangeLogRowsUseTheHouseDateTimeFormat()
    {
        var changedAt = new DateTime(2026, 10, 22, 14, 5, 0, DateTimeKind.Local);
        var row = new ChangeLogRowViewModel(new RuleChangeLogView(
            Id: 1,
            ChangedAt: changedAt,
            ChangedBy: "principal",
            TableName: ReferenceDataTables.Coefficients,
            RuleSetId: null,
            EntityKey: "{}",
            Action: "seed_update",
            OldValue: null,
            NewValue: null,
            Reason: "سبب اختباري",
            MemoRef: null));

        Assert.Equal("22/10/2026 14:05", row.ChangedAtDisplay);
    }
}
