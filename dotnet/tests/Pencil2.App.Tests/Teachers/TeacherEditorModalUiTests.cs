using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Teachers;
using Pencil2.App.Teachers.Views;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.App.Tests.Theming;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Teachers;
using Pencil2.UI.Controls;
using Pencil2.UI.Theming;
using Xunit;

namespace Pencil2.App.Tests.Teachers;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class TeacherEditorModalUiTests
{
    private const string CurrentYear = "2026/2027";

    private sealed class Fixed2026Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class InMemoryTeacherRepository : ITeacherRepository
    {
        public List<Teacher> Rows { get; } = [];
        public Action<string>? BeforeList { get; init; }
        public Action? BeforeAdd { get; init; }
        private int _nextId = 1;

        public IReadOnlyList<Teacher> List(string schoolYear, CancellationToken ct = default)
        {
            BeforeList?.Invoke(schoolYear);
            return Rows.Where(t => t.SchoolYear == schoolYear && t.DeletedAt is null).ToList();
        }

        public Teacher? Find(int id, CancellationToken ct = default) =>
            Rows.FirstOrDefault(t => t.Id == id && t.DeletedAt is null);

        public int Add(Teacher teacher, CancellationToken ct = default)
        {
            BeforeAdd?.Invoke();
            teacher.Id = _nextId++;
            Rows.Add(teacher);
            return teacher.Id;
        }

        public void Update(Teacher teacher, CancellationToken ct = default)
        {
        }

        public void SoftDelete(int id, CancellationToken ct = default)
        {
            Teacher? match = Find(id, ct);
            if (match is not null)
            {
                match.DeletedAt = DateTime.UtcNow;
            }
        }

        public int SoftDeleteByYear(string schoolYear, CancellationToken ct = default) => 0;
        public IReadOnlyList<Teacher> ListActiveForCycle(string schoolYear, string cycleCode, CancellationToken ct = default) => [];
        public void Update(Teacher teacher, DateTime? expectedUpdatedAt, CancellationToken ct = default) => Update(teacher, ct);
    }

    private sealed class StubUnitOfWork : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) => work(ct);

        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default) => work(ct);
    }

    private sealed class EmptyAffiliationRepository : IAffiliationRepository
    {
        public Task<TeacherCycleAffiliation?> FindAsync(int teacherId, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<TeacherCycleAffiliation?>(null);

        public Task<IReadOnlyList<TeacherCycleAffiliation>> ListForTeacherAsync(int teacherId, string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TeacherCycleAffiliation>>([]);

        public Task<Teacher?> FindTeacherAsync(int teacherId, CancellationToken ct = default) =>
            Task.FromResult<Teacher?>(null);

        public Task<bool> IsKnownCycleAsync(string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(false);

        public Task<bool> IsInstitutionCycleAsync(string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(false);

        public Task UpsertAsync(TeacherCycleAffiliation affiliation, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task DeleteManualAsync(int teacherId, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task AuditAsync(string kind, int teacherId, string schoolYear, string source, IReadOnlyList<string> cycles, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class NavigationMessages : IMessageService
    {
        public bool ConfirmAnswer { get; set; }
        public int ConfirmCalls { get; private set; }
        public ConfirmRequest? LastRequest { get; private set; }

        public Task<ConfirmResult> ConfirmAsync(ConfirmRequest request, CancellationToken ct = default)
        {
            ConfirmCalls++;
            LastRequest = request;
            return Task.FromResult(new ConfirmResult(ConfirmAnswer, null, false));
        }

        public void Toast(string message, MessageSeverity severity = MessageSeverity.Info) { }
        public ILoadingHandle Loading(string message) => throw new NotSupportedException();
        public Task<int> ActionAsync(ActionRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public void ReportValidation(IEnumerable<FieldValidation> issues) { }
        public event EventHandler<(string Message, MessageSeverity Severity)>? ToastRaised
        {
            add { }
            remove { }
        }
        public event EventHandler<IReadOnlyList<FieldValidation>>? ValidationReported
        {
            add { }
            remove { }
        }
    }

    private sealed class DrawerParentState
    {
        public DrawerChildState Child { get; } = new("محتوى الدرج");
    }

    private sealed record DrawerChildState(string Label);

    [Fact]
    public void DetailDrawerContentInheritsDataContextFromLogicalParent()
    {
        WpfTestApp.Run(() =>
        {
            var parentVm = new DrawerParentState();
            var childElement = new TextBlock();
            childElement.SetBinding(FrameworkElement.DataContextProperty, new Binding(nameof(DrawerParentState.Child)));
            childElement.SetBinding(TextBlock.TextProperty, new Binding(nameof(DrawerChildState.Label)));

            var drawer = new DetailDrawer
            {
                DataContext = parentVm,
                IsOpen = true,
                Content = new Border(),
                DrawerContent = childElement,
            };

            Layout(drawer, 1280, 800);

            Assert.Same(parentVm.Child, childElement.DataContext);
            Assert.Equal("محتوى الدرج", childElement.Text);
        });
    }

    [Fact]
    public async Task EscapeClosesTheDropdownBeforeDismissingTheDirtyDirectoryEditor()
    {
        await WpfTestApp.Run(async () =>
        {
            using TeachersViewModel vm = CreateDirectory(new InMemoryTeacherRepository());
            TeacherEditorViewModel editor = Assert.IsType<TeacherEditorViewModel>(vm.Editor);

            var view = new TeachersView { DataContext = vm };
            var window = new Window
            {
                Content = view,
                Width = 1000,
                Height = 720,
                Left = -10000,
                Top = -10000,
                ShowInTaskbar = false,
                ShowActivated = false,
            };
            try
            {
                window.Show();
                await vm.AddTeacherCommand.ExecuteAsync(null);
                await view.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                var overlay = Assert.IsAssignableFrom<FrameworkElement>(view.FindName("EditorModalOverlay"));
                var editorView = Assert.Single(FindVisualChildren<TeacherEditorView>(overlay));
                var subjects = Assert.IsType<ComboBox>(editorView.FindName("SubjectComboBox"));
                var source = Assert.IsAssignableFrom<PresentationSource>(PresentationSource.FromVisual(window));
                editor.FullName = "Unsaved teacher";
                subjects.Focus();
                subjects.IsDropDownOpen = true;
                Assert.True(subjects.IsDropDownOpen);

                PressEscape(subjects, source);

                Assert.False(subjects.IsDropDownOpen);
                Assert.True(vm.IsEditorOpen);
                Assert.Equal("Unsaved teacher", editor.FullName);
                Assert.True(((IDirtyAware)vm).IsDirty);

                PressEscape(subjects, source);

                Assert.False(vm.IsEditorOpen);
                Assert.False(((IDirtyAware)vm).IsDirty);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async Task DirectoryEditorRestoresFocusAfterCancelAndSave()
    {
        await WpfTestApp.Run(async () =>
        {
            var repo = new InMemoryTeacherRepository();
            using TeachersViewModel vm = CreateDirectory(repo);
            TeacherEditorViewModel editor = Assert.IsType<TeacherEditorViewModel>(vm.Editor);
            var view = new TeachersView { DataContext = vm };
            var window = new Window
            {
                Content = view,
                Width = 1000,
                Height = 720,
                Left = -10000,
                Top = -10000,
                ShowInTaskbar = false,
                ShowActivated = false,
            };
            try
            {
                window.Show();
                window.UpdateLayout();
                var opener = Assert.IsType<Button>(view.FindName("AddTeacherButton"));
                Assert.True(opener.Focus());

                await vm.AddTeacherCommand.ExecuteAsync(null);
                await view.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                var overlay = Assert.IsType<TeacherEditorModal>(view.FindName("EditorModalOverlay"));
                var editorView = Assert.Single(FindVisualChildren<TeacherEditorView>(overlay));
                Assert.True(Assert.IsType<TextBox>(editorView.FindName("FullNameTextBox")).IsKeyboardFocused);

                editor.CloseCommand.Execute(null);
                await view.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                Assert.False(vm.IsEditorOpen);
                Assert.Same(opener, Keyboard.FocusedElement);

                Assert.True(opener.Focus());
                await vm.AddTeacherCommand.ExecuteAsync(null);
                await view.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                overlay = Assert.IsType<TeacherEditorModal>(view.FindName("EditorModalOverlay"));
                editorView = Assert.Single(FindVisualChildren<TeacherEditorView>(overlay));
                Assert.IsType<TextBox>(editorView.FindName("FullNameTextBox")).Text = "مراد راشدي";

                await ((IAsyncRelayCommand)editor.SaveCommand).ExecuteAsync(null);
                if (vm.RefreshCommand is IAsyncRelayCommand refresh && refresh.ExecutionTask is { } refreshTask)
                {
                    await refreshTask;
                }
                await view.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

                Assert.False(vm.IsEditorOpen);
                Assert.Same(opener, Keyboard.FocusedElement);
                Assert.Equal("مراد راشدي", Assert.Single(repo.Rows).FullName);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async Task HandledEscapeDoesNotDismissModalAndPendingOpenerWorksWithoutFallback()
    {
        await WpfTestApp.Run(async () =>
        {
            var repo = new InMemoryTeacherRepository();
            using TeachersViewModel vm = CreateDirectory(repo);
            var opener = new Button { Content = "Opener", IsEnabled = true };
            var staleOpener = new Button { Content = "Stale", IsEnabled = false };
            var modal = new TeacherEditorModal { DataContext = vm.Editor, Opener = opener };
            var host = new Grid { Children = { opener, staleOpener, modal } };
            var window = new Window
            {
                Content = host,
                Width = 900,
                Height = 680,
                Left = -10000,
                Top = -10000,
                ShowInTaskbar = false,
                ShowActivated = false,
            };
            modal.SetBinding(UIElement.VisibilityProperty, new Binding(nameof(TeachersViewModel.IsEditorOpen))
            {
                Source = vm,
                Converter = new BooleanToVisibilityConverter(),
            });
            try
            {
                window.Show();
                await vm.AddTeacherCommand.ExecuteAsync(null);
                await host.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                Assert.True(vm.IsEditorOpen);

                // Pre-handled Escape must not dismiss the modal.
                var source = Assert.IsAssignableFrom<PresentationSource>(PresentationSource.FromVisual(window));
                var handledEscape = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Escape)
                {
                    RoutedEvent = Keyboard.PreviewKeyDownEvent,
                    Handled = true,
                };
                modal.RaiseEvent(handledEscape);
                Assert.True(vm.IsEditorOpen);

                // Close while opener is disabled and FallbackFocus is null -> wait on opener.
                opener.IsEnabled = false;
                vm.Editor!.CloseCommand.Execute(null);
                await host.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                Assert.False(vm.IsEditorOpen);

                opener.IsEnabled = true;
                await host.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                Assert.Same(opener, Keyboard.FocusedElement);

                // Changing Opener detaches any prior pending opener.
                await vm.AddTeacherCommand.ExecuteAsync(null);
                await host.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                modal.Opener = staleOpener;
                vm.Editor!.CloseCommand.Execute(null);
                await host.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                modal.Opener = opener;
                opener.Focus();
                staleOpener.IsEnabled = true;
                await host.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                Assert.Same(opener, Keyboard.FocusedElement);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async Task DirtyDirectoryEditorParticipatesInShellNavigationPrompt()
    {
        var messages = new NavigationMessages { ConfirmAnswer = false };
        using TeachersViewModel vm = CreateDirectory(new InMemoryTeacherRepository(), messages);
        var navigation = new NavigationService(
            messages,
            new ResxLocalizer(),
            new PageRegistry(),
            FakeModuleAvailability.AllAvailable(),
            TestActorProvider.Admin());
        navigation.RegisterFactory("teachers-list", () => vm);
        navigation.RegisterFactory("students-list", () => new object());
        Assert.True(await navigation.NavigateAsync("teachers-list"));
        await vm.AddTeacherCommand.ExecuteAsync(null);
        TeacherEditorViewModel editor = Assert.IsType<TeacherEditorViewModel>(vm.Editor);
        editor.FullName = "تعديل غير محفوظ";

        Assert.True(vm.IsEditorOpen);
        Assert.True(((IDirtyAware)vm).IsDirty);
        Assert.False(await navigation.NavigateAsync("students-list"));
        Assert.Equal("teachers-list", navigation.CurrentPageId);
        Assert.Same(vm, navigation.CurrentViewModel);
        Assert.Equal(1, messages.ConfirmCalls);
        Assert.Equal(new ResxLocalizer().GetString("Nav.UnsavedMessage"), messages.LastRequest?.Message);

        editor.CloseCommand.Execute(null);
        Assert.True(vm.IsEditorOpen);
        Assert.True(editor.IsDirty);
        Assert.Equal(2, messages.ConfirmCalls);
        messages.ConfirmAnswer = true;
        editor.CloseCommand.Execute(null);
        Assert.False(((IDirtyAware)vm).IsDirty);
        Assert.True(await navigation.CanLeaveAsync());
        Assert.Equal(3, messages.ConfirmCalls);
    }

    [Fact]
    public async Task DirectoryEditorKeepsDraftAndDisablesItsFieldsDuringSave()
    {
        await WpfTestApp.Run(async () =>
        {
            var saving = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var release = new ManualResetEventSlim();
            var repo = new InMemoryTeacherRepository
            {
                BeforeAdd = () =>
                {
                    saving.SetResult();
                    release.Wait();
                },
            };
            using TeachersViewModel vm = CreateDirectory(repo);
            TeacherEditorViewModel editor = Assert.IsType<TeacherEditorViewModel>(vm.Editor);
            var view = new TeachersView { DataContext = vm };
            using var source = new HwndSource(new HwndSourceParameters(nameof(DirectoryEditorKeepsDraftAndDisablesItsFieldsDuringSave))
            {
                Width = 1000,
                Height = 720,
                WindowStyle = unchecked((int)0x80000000),
            }) { RootVisual = view };
            await vm.AddTeacherCommand.ExecuteAsync(null);
            Layout(view, 1000, 720);
            var overlay = Assert.IsAssignableFrom<FrameworkElement>(view.FindName("EditorModalOverlay"));
            var editorView = Assert.Single(FindVisualChildren<TeacherEditorView>(overlay));
            var name = Assert.IsType<TextBox>(editorView.FindName("FullNameTextBox"));
            name.Text = "Teacher being saved";

            Task save = ((IAsyncRelayCommand)editor.SaveCommand).ExecuteAsync(null);
            try
            {
                await saving.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.False(name.IsEnabled);
                PressEscape(name, source);
                Assert.True(vm.IsEditorOpen);
            }
            finally
            {
                release.Set();
                await save;
            }

            Assert.False(vm.IsEditorOpen);
            Assert.Equal("Teacher being saved", Assert.Single(repo.Rows).FullName);
        });
    }

    [Fact]
    public async Task DirectoryYearChangeWhileLoadingOptionsDoesNotReopenTheEditor()
    {
        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var repo = new InMemoryTeacherRepository
        {
            BeforeList = _ =>
            {
                reading.SetResult();
                release.Wait();
            },
        };
        using TeachersViewModel vm = CreateDirectory(repo);

        Task opening = vm.AddTeacherCommand.ExecuteAsync(null);
        try
        {
            await reading.Task.WaitAsync(TimeSpan.FromSeconds(10));
            vm.SchoolYear = "2025/2026";
        }
        finally
        {
            release.Set();
            await opening;
        }

        Assert.False(vm.IsEditorOpen);
    }

    [Fact]
    public async Task TeachersViewAddTeacherOpensCenteredModalAndSavesTeacherInBothThemes()
    {
        string themePath = Path.Combine(Path.GetTempPath(), "pencil2-teacher-modal-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            await WpfTestApp.Run(async () =>
            {
                var themes = new ThemeManager(themePath);
                try
                {
                    foreach (AppTheme theme in new[] { AppTheme.Light, AppTheme.Dark })
                    {
                        themes.SetTheme(theme);

                        var repo = new InMemoryTeacherRepository();
                        var clock = new Fixed2026Clock();
                        var errors = new RecordingErrorSink();
                        var actor = TestActorProvider.Admin();
                        var guard = new AcademicWriteGuard(actor, PermissiveSchoolYearCalendarSnapshot.Instance, clock);
                        var teacherService = new TeacherService(repo, actor, clock, guard: guard);
                        var affiliationService = new AffiliationService(new EmptyAffiliationRepository(), actor, new StubUnitOfWork(), guard);
                        var editor = new TeacherEditorViewModel(teacherService, errors, clock: clock);
                        var vm = new TeachersViewModel(teacherService, affiliationService, errors, timeProvider: clock, editor: editor)
                        {
                            SchoolYear = CurrentYear,
                        };

                        var view = new TeachersView { DataContext = vm };
                        try
                        {
                            await vm.AddTeacherCommand.ExecuteAsync(null);
                            Assert.True(vm.IsEditorOpen);

                            Layout(view, 1280, 800);

                            var overlay = Assert.IsType<TeacherEditorModal>(view.FindName("EditorModalOverlay"));
                            var editorView = Assert.Single(FindVisualChildren<TeacherEditorView>(overlay));

                            Assert.Equal(Visibility.Visible, overlay.Visibility);
                            Assert.Same(editor, editorView.DataContext);
                            Assert.Equal("إضافة أستاذ", editor.Title);
                            Assert.True(editor.IsCurrentYear);
                            Assert.False(editor.IsReadOnlyYear);

                            Assert.All(FindVisualChildren<InfoBar>(editorView), bar =>
                                Assert.NotEqual(Visibility.Visible, bar.Visibility));

                            var startCorrection = Assert.Single(FindVisualChildren<Button>(editorView),
                                b => Equals(b.Content, "بدء تصحيح تاريخي"));
                            var confirmCorrection = Assert.Single(FindVisualChildren<Button>(editorView),
                                b => Equals(b.Content, "مراجعة وتأكيد التصحيح"));
                            Assert.Equal(Visibility.Collapsed, startCorrection.Visibility);
                            Assert.Equal(Visibility.Collapsed, confirmCorrection.Visibility);

                            Assert.True(editorView.ActualWidth > 0 && editorView.ActualWidth <= 680);
                            Assert.True(editorView.ActualHeight > 0 && editorView.ActualHeight < 800);

                            Point topLeft = editorView.TranslatePoint(new Point(0, 0), view);
                            double centerX = topLeft.X + (editorView.ActualWidth / 2.0);
                            double centerY = topLeft.Y + (editorView.ActualHeight / 2.0);
                            Assert.True(Math.Abs(centerX - 640.0) < 4.0,
                                $"Expected modal horizontally centered (~640), got {centerX:0.##} in {theme}.");
                            Assert.True(Math.Abs(centerY - 400.0) < 4.0,
                                $"Expected modal vertically centered (~400), got {centerY:0.##} in {theme}.");

                            var subjectCombo = Assert.IsType<ComboBox>(editorView.FindName("SubjectComboBox"));
                            var functionCombo = Assert.IsType<ComboBox>(editorView.FindName("FunctionComboBox"));
                            Assert.NotEmpty(editor.SubjectOptions);
                            Assert.NotEmpty(editor.FunctionOptions);

                            // Verify narrow viewport stays bounded and unclipped.
                            Layout(view, 760, 620);
                            Assert.True(editorView.ActualWidth > 0 && editorView.ActualWidth <= 712);
                            Assert.True(editorView.ActualHeight > 0 && editorView.ActualHeight <= 572);

                            editor.FullName = "مراد راشدي";
                            editor.Ppr = "2514878";
                            subjectCombo.SelectedItem = "الرياضيات";
                            functionCombo.SelectedValue = "E001";
                            Assert.Equal("الرياضيات", editor.Subject);
                            Assert.Equal("E001", editor.FunctionCode);
                            Assert.True(editor.SaveCommand.CanExecute(null));
                            await ((IAsyncRelayCommand)editor.SaveCommand).ExecuteAsync(null);
                            if (vm.RefreshCommand is IAsyncRelayCommand refreshAsync && refreshAsync.ExecutionTask is { } refreshTask)
                            {
                                await refreshTask;
                            }

                            Assert.False(vm.IsEditorOpen);
                            Assert.Equal("تم الحفظ", editor.StatusMessage);
                            Teacher saved = Assert.Single(repo.Rows);
                            Assert.Equal("مراد راشدي", saved.FullName);
                            Assert.Equal("2514878", saved.Ppr);
                            Assert.Equal("الرياضيات", saved.Subject);
                            Assert.Equal("E001", saved.FunctionCode);
                            Assert.Equal("مدرس", saved.FunctionTitle);
                            Assert.Equal(TeacherQuery.SourceManual, saved.Source);
                            Assert.Contains(vm.Items, t => t.FullName == "مراد راشدي");
                            Assert.Empty(errors.Reported);
                        }
                        finally
                        {
                            view.DataContext = null;
                            vm.Dispose();
                            editor.Dispose();
                        }
                    }
                }
                finally
                {
                    themes.SetTheme(AppTheme.Light);
                }
            });
        }
        finally
        {
            if (File.Exists(themePath))
            {
                File.Delete(themePath);
            }
        }
    }

    private static void Layout(FrameworkElement element, double width, double height)
    {
        element.Measure(new Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();
    }

    private static TeachersViewModel CreateDirectory(
        InMemoryTeacherRepository repo, IMessageService? messages = null)
    {
        var clock = new Fixed2026Clock();
        var errors = new RecordingErrorSink();
        var actor = TestActorProvider.Admin();
        var guard = new AcademicWriteGuard(actor, PermissiveSchoolYearCalendarSnapshot.Instance, clock);
        var teachers = new TeacherService(repo, actor, clock, guard: guard);
        var affiliations = new AffiliationService(new EmptyAffiliationRepository(), actor, new StubUnitOfWork(), guard);
        var editor = new TeacherEditorViewModel(teachers, errors, messages, clock: clock);
        return new TeachersViewModel(
            teachers,
            affiliations,
            errors,
            messages: messages,
            timeProvider: clock,
            editor: editor)
        {
            SchoolYear = CurrentYear,
        };
    }

    private static void PressEscape(UIElement element, PresentationSource source) =>
        element.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Escape)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent,
        });

    private static IEnumerable<T> FindVisualChildren<T>(Visual root) where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T match)
            {
                yield return match;
            }

            if (child is Visual childVisual)
            {
                foreach (T nested in FindVisualChildren<T>(childVisual))
                {
                    yield return nested;
                }
            }
        }
    }
}
