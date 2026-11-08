using System.Windows.Documents;
using Pencil2.App.Timetable.Output;
using Pencil2.Application.Timetable;
using Xunit;

namespace Pencil2.App.Tests.Timetable;

public sealed class TimetablePrintDocumentBuilderTests
{
    [Theory]
    [InlineData(TimetableOutputKind.Teacher, "teacher1")]
    [InlineData(TimetableOutputKind.Class, "قسم:G1")]
    [InlineData(TimetableOutputKind.Room, " قاعة 1 ")]
    public void SelectedResourcePrintsMatchingLessons(TimetableOutputKind kind, string resource)
    {
        RunSta(() =>
        {
            var document = new TimetableDocument { Activities = [Lesson("teacher1", "قسم:G1", "قاعة 1", "رياضيات"), Lesson("teacher2", "آخر:G2", "قاعة 2", "فيزياء")] };
            var request = new TimetablePrintRequest("2026/2027", "ثانوي", true, kind, resource, document, []);
            string text = Text(TimetablePrintDocumentBuilder.BuildDocument(request));
            Assert.Contains("رياضيات", text);
            Assert.Contains("قسم:G1", text);
            Assert.DoesNotContain("فيزياء", text);
            Assert.Contains("2026/2027", text);
            Assert.Contains("ثانوي", text);
            Assert.Contains("غير محفوظة", text);
        });
    }

    [Fact]
    public void RedistributionPrintsAllRowsAndRepeatedContext()
    {
        RunSta(() =>
        {
            var rows = Enumerable.Range(1, 25).Select(i => new TimetableRedistributionRow
            {
                ClassName = $"قسم-{i}", Subgroup = "G1", SubjectName = "علوم", OriginalTeacherLabel = "الأستاذ الحالي",
                WeeklyPeriodsCount = 2, TimeChips = ["الاثنين 08:30"],
            }).ToList();
            var request = new TimetablePrintRequest("2026/2027", "ثانوي", false, TimetableOutputKind.Redistribution, "كل المواد", new TimetableDocument(), rows);
            string text = Text(TimetablePrintDocumentBuilder.BuildDocument(request));
            foreach (var row in rows)
            {
                Assert.Contains(row.FormattedGroup, text);
            }
            Assert.Contains("كل المواد", text);
            Assert.Contains("الاثنين 08:30", text);
        });
    }

    private static TimetableActivity Lesson(string teacher, string students, string room, string subject) =>
        new("id", teacher, new SubjectIdentity(null, subject), students, new RoomIdentity(room), new TimetableSpan("الاثنين", DayPeriod.Morning, "H1", 1));

    private static string Text(FlowDocument document) => new TextRange(document.ContentStart, document.ContentEnd).Text;

    private static void RunSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { action(); } catch (Exception ex) { failure = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }
}
