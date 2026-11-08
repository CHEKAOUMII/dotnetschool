using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Pencil2.App.Timetable;
using Pencil2.App.Timetable.Views;
using Pencil2.Application.Timetable;

internal static class GridEvidence
{
    public static int Render(string directory)
    {
        var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        foreach (string theme in new[] { "Colors.Light.xaml", "Pencil.xaml" })
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            { Source = new Uri("pack://application:,,,/Pencil2.UI;component/Themes/" + theme) });
        foreach (string kind in new[] { "teacher", "class", "room" })
        {
            var activities = new List<TimetableActivity>();
            string[] classes = ["2BACSH-3", "2BACSH-1", "TCLSH-4", "TCSF-4"];
            for (int day = 0; day < 6; day++)
            {
                for (int slot = 1; slot <= 4; slot += slot == 1 ? 2 : 1)
                {
                    string section = kind == "class" ? "2BACSH-3" : classes[slot - 1];
                    activities.Add(new TimetableActivity($"{day}-{slot}", "T1", new SubjectIdentity("ARAB", "عربية"),
                        section, new RoomIdentity("S-2"), new TimetableSpan(TimetableDays.StandardDays[day],
                            day % 2 == 0 ? DayPeriod.Morning : DayPeriod.Afternoon, $"H{slot}", slot == 1 ? 2 : 1)));
                }
            }
            var document = new TimetableDocument { Activities = activities,
                Teachers = [new TimetableTeacherMeta { Key = "T1", DisplayName = "ليلى المهيلي" }] };
            var validation = new TimetableValidationResult(activities.SelectMany(a => new[]
            {
                new TimetableViolation(TimetableViolationKind.TeacherOverlap, ViolationSeverity.Blocking, "overlap", activityId: a.Id),
                new TimetableViolation(TimetableViolationKind.UnresolvedIdentity, ViolationSeverity.Warning, "notice", activityId: a.Id),
            }).ToList(), []);
            var model = kind switch
            {
                "teacher" => TimetableGridModel.FromTeacher(activities, document, validation),
                "class" => TimetableGridModel.FromClass(activities, document, validation),
                _ => TimetableGridModel.FromRoom(activities, document, validation),
            };
            foreach (int width in new[] { 1800, 800 })
            {
                var view = new WeeklyTimetableGrid { GridModel = model };
                var canvas = new Border { Child = view, Background = Brushes.White };
                canvas.Measure(new Size(width, 900));
                canvas.Arrange(new Rect(0, 0, width, 900));
                canvas.UpdateLayout();
                System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                var bitmap = new RenderTargetBitmap(width, 900, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(canvas);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var stream = File.Create(Path.Combine(directory, $"grid-{kind}-{width}.png"));
                encoder.Save(stream);
                canvas.Child = null;
            }
        }
        Console.WriteLine("Rendered all three timetable views at 800px and 1800px.");
        return 0;
    }
}
