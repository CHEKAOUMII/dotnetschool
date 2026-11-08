using Pencil2.Application.Timetable;
using Pencil2.App.Timetable;

static TimetableActivity Lesson(string id, string teacher, string students, string day, string slot, int duration = 1) =>
    new(id, teacher, new SubjectIdentity("MATH", "Math"), students, RoomIdentity.Unassigned,
        TimetableSpan.Create(day, DayPeriod.Morning, slot, duration));

static TimetableWorkspace Workspace(params TimetableActivity[] lessons)
{
    var workspace = new TimetableWorkspace(new TimetableValidator(), "2026/2027", "QUALIFIANT");
    workspace.Initialize(new TimetableDocument { Activities = lessons }, 1, "probe");
    return workspace;
}

var monday = TimetableDays.Monday;
if (args.Contains("--performance"))
{
    var lessons = Enumerable.Range(1, 400).Select(index => Lesson($"L{index}", $"T{index}", $"C{index}", monday, "H1")).ToArray();
    var workspace = Workspace(lessons);
    using var tab = new TimetableTeacherTabViewModel(workspace, true) { IsEditMode = true };
    var elapsed = System.Diagnostics.Stopwatch.StartNew();
    tab.StartDrag(lessons[0]);
    Console.WriteLine($"400 lessons, {tab.GridCells.Count(cell => cell.CanAcceptMove is not null)} destinations: {elapsed.ElapsedMilliseconds} ms");
    return;
}
var tuesday = TimetableDays.Tuesday;
var source = Lesson("source", "T1", "C1", monday, "H1", 2);
var teacherBusy = Lesson("teacher-busy", "T1", "C2", tuesday, "H3");
var classBusy = Lesson("class-busy", "T2", "C1", tuesday, "H3");
foreach (var busy in new[] { teacherBusy, classBusy })
{
    var workspace = Workspace(source, busy);
    Console.WriteLine($"{busy.Id}: second-hour conflict allowed={workspace.PreviewMove(source, tuesday, DayPeriod.Morning, "H2").IsAllowed}");
}

var first = Lesson("first", "T1", "C1", monday, "H1");
var second = Lesson("second", "T1", "C2", monday, "H1");
var repair = Workspace(first, second);
Console.WriteLine($"baseline: repair succeeds={repair.MoveActivity(first, tuesday, DayPeriod.Morning, "H1").Success}");
var returned = repair.MoveActivity(first, monday, DayPeriod.Morning, "H1");
Console.WriteLine($"baseline: reintroducing teacher clash succeeds={returned.Success}; blocking={repair.ValidationResult.BlockingViolations.Count}");

var pending = Workspace(first);
var added = Lesson("added", "T1", "C2", monday, "H2");
pending.AddLesson(added);
using (var tab = new TimetableTeacherTabViewModel(pending, true))
{
    tab.IsEditMode = true;
    tab.StartMove(added);
    tab.HoverMoveTarget(tuesday, DayPeriod.Morning, "H1");
    pending.Undo();
    Console.WriteLine($"undo: source exists={pending.DraftDocument.Activities.Any(a => a.Id == added.Id)}; confirm enabled={tab.CanConfirmMove}");
    tab.ConfirmMoveCommand.Execute(null);
    Console.WriteLine($"undo: removed source resurrected={pending.DraftDocument.Activities.Any(a => a.Id == added.Id)}");
}

var restart = Workspace(first, Lesson("replacement", "T1", "C3", monday, "H3", 2));
using (var tab = new TimetableTeacherTabViewModel(restart, true))
{
    tab.IsEditMode = true;
    tab.StartMove(first);
    tab.HoverMoveTarget(tuesday, DayPeriod.Morning, "H4");
    tab.StartMove(restart.DraftDocument.Activities.Single(a => a.Id == "replacement"));
    Console.WriteLine($"restart: preview activity={tab.MovePreview?.TargetActivity?.Id}; moving activity={tab.MovingActivity?.Id}; confirm enabled={tab.CanConfirmMove}");
}
