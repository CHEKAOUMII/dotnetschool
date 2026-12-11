using Pencil2.Application.Students;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Application.Tests.Students;

public sealed class StudentAccessOutputPlannerTests
{
    private static readonly DateTime At = new(2026, 12, 6, 15, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void EveryOutputRowIsCountedWithoutGuessingUnknownScopeOrStoringIdentity()
    {
        StudentAccessScope[] scopes =
        [
            new("2026/2027", "الأولى إعدادي", "1APIC-1"),
            new("2026/2027", "الثانية إعدادي", "2APIC-1"),
            new("2025/2026", "الأولى ابتدائي", "1AP-1"),
            new("2024/2025", "الأولى إعدادي", "1AP-1"),
            new(" ", "الأولى إعدادي", "1APIC-1"),
            new("2026-2027", "الأولى إعدادي", "1APIC-1"),
            new("2026/2027", "مستوى غير معروف", "X-9"),
        ];

        IReadOnlyList<StudentAccessOutputEvent> events = StudentAccessOutputPlanner.Plan(
            scopes, StudentAccessOutputEvent.PrintFormat, actorUserId: 7, At);

        var counts = events.ToDictionary(evt => (evt.SchoolYear, evt.CycleCode), evt => evt.StudentCount);
        Assert.Equal(scopes.Length, counts.Values.Sum());
        Assert.Equal(1, counts[("2025/2026", CycleCodes.Primary)]);
        Assert.Equal(2, counts[("2026/2027", CycleCodes.Collegial)]);
        Assert.Equal(1, counts[("2024/2025", null)]);
        Assert.Equal(2, counts[(null, CycleCodes.Collegial)]);
        Assert.Equal(1, counts[("2026/2027", null)]);
        Assert.All(events, evt =>
        {
            string json = evt.ToAuditJson();
            Assert.DoesNotContain("T000", json, StringComparison.Ordinal);
            Assert.DoesNotContain("تلميذ", json, StringComparison.Ordinal);
            Assert.DoesNotContain("\\", json, StringComparison.Ordinal);
            Assert.DoesNotContain("password", json, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(7, evt.ActorUserId);
            Assert.Equal(StudentAccessOutputEvent.PrintFormat, evt.Format);
        });
    }

    [Fact]
    public void AnUnsafeFormatOrActorProducesNoEvent()
    {
        StudentAccessScope scope = new("2026/2027", "الأولى إعدادي", "1APIC-1");

        Assert.Empty(StudentAccessOutputPlanner.Plan([scope], "C:\\secret\\codes.pdf", 7, At));
        Assert.Empty(StudentAccessOutputPlanner.Plan([scope], StudentAccessOutputEvent.ExcelFormat, 0, At));
    }
}
