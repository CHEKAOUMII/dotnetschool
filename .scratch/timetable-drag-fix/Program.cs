using System.Reflection;
using System.Windows;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Common.Session;
using Pencil2.App.Tests.Timetable;
using Pencil2.App.Timetable;
using Pencil2.App.Timetable.Output;
using Pencil2.App.Timetable.Views;
using Pencil2.Application.Auth;
using Pencil2.Application.Timetable;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        var app = new System.Windows.Application();
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Pencil2.UI;component/Themes/Colors.Light.xaml") });
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Pencil2.UI;component/Themes/Pencil.xaml") });
        var fixtureType = typeof(TimetableRedistributionInteractionTests).GetNestedType("Fixture", BindingFlags.NonPublic)!;
        using var fixture = (IDisposable)Activator.CreateInstance(fixtureType, 1)!;
        var redistribution = (TimetableRedistributionViewModel)fixtureType.GetProperty("ViewModel")!.GetValue(fixture)!;
        object Field(string name) => typeof(TimetableRedistributionViewModel).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(redistribution)!;
        var session = (ITimetableWorkspaceSession)Field("_session");
        var workspace = session.CurrentWorkspace!;
        var source = workspace.DraftDocument.Activities[0];
        var unrelated = Enumerable.Range(2, 40).Select(index => new TimetableActivity($"unrelated-{index}",
            $"T{index}", source.Subject, $"C{index}", RoomIdentity.Create($"R{index}"), source.Span,
            teacher: new TeacherIdentity($"T{index}", index, $"Teacher {index}"))).ToArray();
        foreach (var lesson in unrelated) workspace.AddLesson(lesson);
        var otherRoomSlots = unrelated.Select(lesson => new OtherCycleRoomSlot("COLLEGIAL", lesson.Span.Day,
            lesson.Span.Period, "H1", lesson.Room.NormalizedKey, lesson.Room.OriginalLabel)).ToList();
        otherRoomSlots.Add(new OtherCycleRoomSlot("COLLEGIAL", TimetableDays.Tuesday, DayPeriod.Morning,
            "H1", source.Room.NormalizedKey, source.Room.OriginalLabel));
        workspace.UpdateOtherCycles(new OtherCycleOccupancy([], otherRoomSlots));
        using var page = new TimetableViewModel(session, (ISchoolYearProvider)Field("_schoolYearProvider"),
            (ICycleProvider)Field("_cycleProvider"), (ICommandErrorSink)fixtureType.GetProperty("Errors")!.GetValue(fixture)!,
            (ITimetableSaveService)Field("_saveService"), (IActorProvider)Field("_actorProvider"), (ITimetableOutputService)Field("_output"));
        page.ActivateAsync().GetAwaiter().GetResult();
        page.SelectedTeacher = page.TeacherOptions.Single(teacher => teacher.Key == source.TeacherKey);
        page.IsEditMode = true;
        var view = new TimetableView { DataContext = page };
        app.Run(new Window { Title = "Timetable drag regression - test data", Content = view,
            Width = 1400, Height = 1000, WindowStartupLocation = WindowStartupLocation.CenterScreen });
    }
}
