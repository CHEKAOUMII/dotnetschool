using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.StudentProfile;
using Pencil2.App.StudentProfile.Views;
using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Application.Profile;
using Pencil2.Application.Students;
using Pencil2.Application.SettingsMin;
using Pencil2.Domain.Grading;
using Pencil2.UI.Theming;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Pencil2.UI;component/Themes/Colors.Light.xaml") });
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Pencil2.UI;component/Themes/Pencil.xaml") });
        var themes = new ThemeManager(Path.Combine(Path.GetTempPath(), "pencil2-profile-harness-theme.json"));
        themes.SetTheme(args.Contains("dark") ? AppTheme.Dark : AppTheme.Light);
        var actor = new Actor();
        var vm = new StudentProfileViewModel(new ProfileTabService(new Repository(), actor), actor, new ErrorSink(), new Query(), printer: new StudentProfilePrintService(new Identity()))
        {
            StudentCode = "TEST-001", SchoolYear = "2025/2026",
        };
        vm.LoadAsync().GetAwaiter().GetResult();
        var view = new StudentProfileView { DataContext = vm };
        var window = new Window
        {
            Title = "Pencil2 Profile UI Test", Content = view, Width = args.Contains("narrow") ? 950 : 1280,
            Height = 720, WindowStartupLocation = WindowStartupLocation.CenterScreen, Topmost = true,
        };
        window.Loaded += (_, _) =>
        {
            if (args.Contains("print"))
            {
                window.Dispatcher.BeginInvoke(() => vm.PrintPreviewCommand.Execute(null), DispatcherPriority.ApplicationIdle);
            }
            if (view.FindName("MainContent") is TabControl tabs)
            {
                string? tab = args.FirstOrDefault(value => value.StartsWith("tab=", StringComparison.Ordinal));
                if (tab is not null && int.TryParse(tab[4..], out int index)) tabs.SelectedIndex = index;
            }
            string? offset = args.FirstOrDefault(value => value.StartsWith("scroll=", StringComparison.Ordinal));
            if (offset is not null && double.TryParse(offset[7..], out double position))
            {
                window.Dispatcher.BeginInvoke(() =>
                {
                    window.UpdateLayout();
                    if (view.FindName("ProfileScroll") is ScrollViewer scroll) scroll.ScrollToVerticalOffset(position);
                }, DispatcherPriority.ApplicationIdle);
            }
        };
        var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(50) };
        timeout.Tick += (_, _) => { timeout.Stop(); window.Close(); };
        timeout.Start();
        app.Run(window);
    }

    private sealed class Identity : ISchoolIdentityStore
    {
        public Task<SchoolIdentity> GetAsync(CancellationToken ct = default) => Task.FromResult(SchoolIdentity.Defaults);
        public Task SaveAsync(SchoolIdentity identity, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class Actor : IActorProvider
    {
        public ActorContext Current { get; } = new(1, CycleCodes.Qualifiant, new HashSet<string> { Roles.Admin });
    }
    private sealed class ErrorSink : ICommandErrorSink
    {
        public void Report(Exception exception) => throw exception;
        public UserError Describe(Exception exception) => throw exception;
    }
    private sealed class Repository : IProfileRepository
    {
        public Task<IReadOnlyList<ProfileTabRow>> ListTabsAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ProfileTabRow>>([
                new("economic", "{\"eco_status\":\"poor\",\"income_source\":\"unstable\",\"family_size\":\"5\",\"support_programs\":[\"meal\"]}", null),
                new("social", "{\"family_status\":\"complete\",\"social_risks\":[\"harassment\"]}", null),
                new("health", "{\"health_gen\":\"avg\",\"mood\":3,\"motivation\":4,\"confidence\":3,\"psych_symptoms\":[\"anxiety\"]}", null),
                new("followup", "{\"guardian_name\":\"ولي أمر تجريبي\",\"calls_count\":\"1\"}", null),
                new("guidance", "{\"current_stream\":\"sp\"}", null)]);
        public Task<bool> SaveTabAsync(string studentCode, string schoolYear, string cycleCode, string tabKey, string sanitizedDataJson, string? updatedBy, CancellationToken ct = default) => Task.FromResult(true);
        public Task SaveRiskSnapshotAsync(string studentCode, string schoolYear, string cycleCode, long? riskScore, string? riskLevel, string? updatedBy, CancellationToken ct = default) => Task.CompletedTask;
    }
    private sealed class Query : IStudentProfileQuery
    {
        public Task<StudentProfileDto> BuildAsync(string studentCode, string schoolYear, CancellationToken ct = default)
        {
            StudentDto student = new(1, studentCode, "تلميذ تجريبي", null, "2010-01-01", "الرباط", "m", "2BACSP1", "2BAC", "مؤسسة تجريبية", schoolYear, "active", "new", CycleCodes.Qualifiant);
            StudentAveragesResult averages = new(12, 14, 13, false, new("complete", false, []));
            StudentCardSemesterGroup first = new("1", "الدورة الأولى", [new("فرض 1", 12, false)], true);
            StudentCardSemesterGroup second = new("2", "الدورة الثانية", [new("فرض 1", 14, false)], true);
            StudentCardSubject[] subjects = [new("الرياضيات", 13, [first, second], true), new("اللغة العربية", 14, [first, second], true)];
            return Task.FromResult(new StudentProfileDto(student, true, averages, subjects,
                new Dictionary<string, double> { ["اللغة العربية"] = 14, ["الرياضيات"] = 13 },
                true, true, false, 1, 9, [new("2025-09", 1, 2), new("2026-01", 0, 7)], true,
                [new(schoolYear, "2BACSP1", "2BAC"), new("2024/2025", "1BACSE1", "1BAC")], true));
        }
    }
}
