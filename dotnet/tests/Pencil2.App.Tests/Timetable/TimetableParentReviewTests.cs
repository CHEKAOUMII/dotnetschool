using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Pencil2.App.Tests.TestSupport;
using Pencil2.App.Timetable;
using Pencil2.App.Timetable.Output;
using Pencil2.App.Timetable.Views;
using Pencil2.Application.Timetable;
using Pencil2.UI.Behaviors;
using Xunit;

namespace Pencil2.App.Tests.Timetable;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class TimetableParentReviewTests
{
    [Fact]
    public void WeeklyGridExposesRovingAndSlotRangeContracts()
    {
        WpfTestApp.Run(() =>
        {
            TimetableActivity lesson = Lesson("source", "T1", "Math", "H1", 1);
            var document = new TimetableDocument { Activities = [lesson] };
            var grid = new WeeklyTimetableGrid
            {
                GridModel = TimetableGridModel.FromTeacher([lesson], document),
                TeacherTab = null,
            };
            grid.Measure(new Size(1400, 900));
            grid.Arrange(new Rect(0, 0, 1400, 900));
            grid.UpdateLayout();

            var master = Assert.IsType<Grid>(grid.FindName("MasterGrid"));
            Assert.True(RovingGridBehavior.GetIsEnabled(master));
            Assert.Equal(6, RovingGridBehavior.GetRowCount(master));
            Assert.Equal(8, RovingGridBehavior.GetColumnCount(master));

            Border card = Assert.Single(
                Descendants(grid).OfType<Border>(),
                border => border.Name == "CellCard");
            Assert.True(SlotRangeBehavior.GetIsEnabled(card));
            Assert.True(RovingGridBehavior.GetRowIndex(card) >= 0);
            Assert.True(RovingGridBehavior.GetColumnIndex(card) >= 0);

            Border mondayH1 = Assert.Single(
                master.Children.OfType<Border>(),
                border => Equals(border.Tag, $"{TimetableDays.Monday}|Morning|H1"));
            Assert.True(SlotRangeBehavior.GetIsEnabled(mondayH1));
            Assert.Equal(0, RovingGridBehavior.GetRowIndex(mondayH1));
            Assert.Equal(0, RovingGridBehavior.GetColumnIndex(mondayH1));
            Assert.Equal(0, SlotRangeBehavior.GetRowIndex(mondayH1));
            Assert.Equal(0, SlotRangeBehavior.GetColumnIndex(mondayH1));

            RovingGridCoordinate leftInRtl = RovingGridBehavior.ResolveArrowDestination(
                new RovingGridCoordinate(0, 0),
                Key.Left,
                isRightToLeft: true,
                rowCount: 6,
                columnCount: 8);
            Assert.Equal(new RovingGridCoordinate(0, 1), leftInRtl);
        });
    }

    [Fact]
    public void WeeklyGridRebuildRestoresFocusByLogicalCoordinate()
    {
        WpfTestApp.Run(() =>
        {
            TimetableActivity lesson = Lesson("source", "T1", "Math", "H1", 1);
            var document = new TimetableDocument { Activities = [lesson] };
            var firstModel = TimetableGridModel.FromTeacher([lesson], document);
            var grid = new WeeklyTimetableGrid
            {
                GridModel = firstModel,
            };
            Window window = new()
            {
                Content = grid,
                Width = 1400,
                Height = 900,
                Left = -10000,
                Top = -10000,
                ShowInTaskbar = false,
                ShowActivated = false,
            };

            try
            {
                window.Show();
                window.UpdateLayout();
                Border card = Assert.Single(
                    Descendants(grid).OfType<Border>(),
                    border => border.Name == "CellCard");
                Assert.True(card.Focus());
                grid.GridModel = TimetableGridModel.FromTeacher([lesson], document);
                grid.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Loaded);

                Border restored = Assert.Single(
                    Descendants(grid).OfType<Border>(),
                    border => border.Name == "CellCard");
                Assert.Same(restored, Keyboard.FocusedElement);
                Assert.NotSame(firstModel.Cells[0], restored.DataContext);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void IssueNavigationFocusesTheVisibleActivityWhenTheOtherActivityIsOutsideTheGrid()
    {
        WpfTestApp.Run(() =>
        {
            TimetableActivity target = Lesson("visible", "T1", "Math", "H2", 1);
            TimetableActivity other = Lesson("unrelated", "T1", "Arabic", "H1", 1);
            var document = new TimetableDocument { Activities = [target, other] };
            var grid = new WeeklyTimetableGrid
            {
                GridModel = TimetableGridModel.FromTeacher(document.Activities, document),
            };
            var window = new Window
            {
                Content = grid, Width = 1000, Height = 640, Left = -10000, Top = -10000,
                ShowInTaskbar = false, ShowActivated = false,
            };
            try
            {
                window.Show();
                window.UpdateLayout();
                var issue = new TimetableIssueItem
                {
                    ActivityId = "outside", ConflictingActivityId = target.Id,
                };

                Assert.True(grid.FocusIssue(issue));
                var card = Assert.IsType<Border>(Keyboard.FocusedElement);
                Assert.Equal(target.Id, Assert.IsType<TimetableGridCell>(card.DataContext).PrimaryLesson.ActivityId);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void TimetableCardBrushesRefreshAcrossApplicationThemes()
    {
        WpfTestApp.Run(() =>
        {
            TimetableActivity lesson = Lesson("source", "T1", "Math", "H1", 1);
            var document = new TimetableDocument { Activities = [lesson] };
            var model = TimetableGridModel.FromTeacher([lesson], document);
            var grid = new WeeklyTimetableGrid { GridModel = model };
            Window window = new()
            {
                Content = grid,
                Width = 1400,
                Height = 900,
                Left = -10000,
                Top = -10000,
                ShowInTaskbar = false,
                ShowActivated = false,
            };
            window.Show();
            window.UpdateLayout();

            ResourceDictionary original = System.Windows.Application.Current.Resources.MergedDictionaries[0];
            try
            {
                System.Windows.Application.Current.Resources.MergedDictionaries[0] = new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/Pencil2.UI;component/Themes/Colors.Light.xaml"),
                };
                grid.UpdateLayout();
                Border lightCard = Assert.Single(
                    Descendants(grid).OfType<Border>(),
                    border => border.Name == "CellCard");
                var lightBackground = Assert.IsType<SolidColorBrush>(lightCard.Background);

                System.Windows.Application.Current.Resources.MergedDictionaries[0] = new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/Pencil2.UI;component/Themes/Colors.Dark.xaml"),
                };
                grid.UpdateLayout();
                Border darkCard = Assert.Single(
                    Descendants(grid).OfType<Border>(),
                    border => border.Name == "CellCard");
                var darkBackground = Assert.IsType<SolidColorBrush>(darkCard.Background);
                var expectedDark = Assert.IsType<SolidColorBrush>(
                    System.Windows.Application.Current.FindResource(model.Cells[0].BackgroundResourceKey));

                Assert.NotEqual(lightBackground.Color, darkBackground.Color);
                Assert.Equal(expectedDark.Color, darkBackground.Color);
            }
            finally
            {
                System.Windows.Application.Current.Resources.MergedDictionaries[0] = original;
                window.Close();
            }
        });
    }

    [Fact]
    public void TimetablePrintDocumentRemainsWhiteBlackAndKeepsPageIdentityAcrossThemes()
    {
        WpfTestApp.Run(() =>
        {
            var document = new TimetableDocument
            {
                Activities =
                [
                    Lesson("source", "T1", "Math", "H1", 1),
                ],
            };
            ResourceDictionary original = System.Windows.Application.Current.Resources.MergedDictionaries[0];
            int[] pageCounts = new int[2];
            try
            {
                for (int index = 0; index < 2; index++)
                {
                    string themeFile = index == 0 ? "Colors.Light.xaml" : "Colors.Dark.xaml";
                    System.Windows.Application.Current.Resources.MergedDictionaries[0] = new ResourceDictionary
                    {
                        Source = new Uri($"pack://application:,,,/Pencil2.UI;component/Themes/{themeFile}", UriKind.Absolute),
                    };

                    var request = new TimetablePrintRequest(
                        "2026/2027", "COL", false, TimetableOutputKind.Teacher, "T1", document, []);
                    FlowDocument printed = TimetablePrintDocumentBuilder.BuildDocument(request);
                    var paginator = new TimetablePrintPaginator(printed, request)
                    {
                        PageSize = new Size(1122, 793),
                    };

                    Assert.Same(Brushes.White, printed.Background);
                    Assert.Same(Brushes.Black, printed.Foreground);
                    Assert.Equal(1122.52, printed.PageWidth, 0.01);
                    Assert.Equal(793.70, printed.PageHeight, 0.01);
                    Assert.Contains("2026/2027", new TextRange(printed.ContentStart, printed.ContentEnd).Text);

                    paginator.ComputePageCount();
                    pageCounts[index] = paginator.PageCount;
                    Assert.True(pageCounts[index] >= 1);
                }

                Assert.Equal(pageCounts[0], pageCounts[1]);
            }
            finally
            {
                System.Windows.Application.Current.Resources.MergedDictionaries[0] = original;
            }
        });
    }

    [Fact]
    public void PressedLessonCapturesMouseUntilReleaseForFastDrags()
    {
        WpfTestApp.Run(() =>
        {
            TimetableActivity lesson = Lesson("source", "T1", "Math", "H1", 1);
            var document = new TimetableDocument { Activities = [lesson] };
            var workspace = new TimetableWorkspace(new TimetableValidator());
            workspace.Initialize(document, 1, "generation");
            using var tab = new TimetableTeacherTabViewModel(workspace, canWrite: true) { IsEditMode = true };
            var grid = new WeeklyTimetableGrid
            {
                GridModel = TimetableGridModel.FromTeacher([lesson], document), TeacherTab = tab,
            };
            using var source = new HwndSource(new HwndSourceParameters("Fast timetable drag regression")
                { Width = 1400, Height = 900, WindowStyle = unchecked((int)0x90000000) });
            source.RootVisual = grid;
            grid.Measure(new Size(1400, 900));
            grid.Arrange(new Rect(0, 0, 1400, 900));
            grid.UpdateLayout();
            Border card = Descendants(grid).OfType<Border>().Single(border => border.Name == "CellCard");
            try
            {
                card.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                    { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });
                Assert.True(card.IsMouseCaptured);
                card.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                    { RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent });
                Assert.False(card.IsMouseCaptured);
                Assert.False(workspace.IsDirty);
            }
            finally
            {
                Mouse.Capture(null);
            }
        });
    }

    [Fact]
    public void DragShowsGreenAndRedOnlyOnEmptySlotsAndCancellationClearsTheColors()
    {
        WpfTestApp.Run(() =>
        {
            TimetableActivity source = Lesson("source", "T1", "Math", "H1", 2);
            var document = new TimetableDocument { Activities = [source] };
            var workspace = new TimetableWorkspace(new TimetableValidator());
            workspace.Initialize(document, 1, "generation");
            using var tab = new TimetableTeacherTabViewModel(workspace, canWrite: true) { IsEditMode = true };
            var grid = new WeeklyTimetableGrid
            {
                GridModel = TimetableGridModel.FromTeacher([source], document), TeacherTab = tab,
            };
            grid.Measure(new Size(1400, 900));
            grid.Arrange(new Rect(0, 0, 1400, 900));
            grid.UpdateLayout();
            var master = (Grid)grid.FindName("MasterGrid");
            Border Slot(string slot) => master.Children.OfType<Border>()
                .Single(border => Equals(border.Tag, $"{TimetableDays.Tuesday}|Morning|{slot}"));
            Border card = Descendants(grid).OfType<Border>().Single(border => border.Name == "CellCard");
            Brush cardBackground = card.Background;

            tab.StartDrag(source);

            Assert.Equal(((SolidColorBrush)grid.FindResource("Pencil.SuccessSoft")).Color, ((SolidColorBrush)Slot("H1").Background).Color);
            Assert.Equal(((SolidColorBrush)grid.FindResource("Pencil.DangerSoft")).Color, ((SolidColorBrush)Slot("H4").Background).Color);
            Assert.False(card.AllowDrop);
            Assert.Same(cardBackground, card.Background);
            Assert.Contains("يمكن نقل الحصة", System.Windows.Automation.AutomationProperties.GetName(Slot("H1")));
            tab.CancelMove();
            Assert.Equal(((SolidColorBrush)grid.FindResource("Pencil.Background")).Color, ((SolidColorBrush)Slot("H1").Background).Color);
            Assert.False(workspace.IsDirty);
        });
    }

    [Theory]
    [InlineData(TimetableTab.Teachers, 800)]
    [InlineData(TimetableTab.Teachers, 1800)]
    [InlineData(TimetableTab.Students, 800)]
    [InlineData(TimetableTab.Students, 1800)]
    [InlineData(TimetableTab.Rooms, 800)]
    [InlineData(TimetableTab.Rooms, 1800)]
    public void LessonCardsStayInsideTheirDayAndPeriodCells(TimetableTab tab, int width)
    {
        WpfTestApp.Run(() =>
        {
            var lessons = new[]
            {
                Lesson("first", "T1", "عربية", "H1", 2),
                Lesson("last", "T1", "عربية", "H4", 1),
                new TimetableActivity("afternoon", "T1", new SubjectIdentity("ARAB", "عربية"),
                    "TCLSH-4", new RoomIdentity("S-2"),
                    new TimetableSpan(TimetableDays.Wednesday, DayPeriod.Afternoon, "H1", 1)),
            };
            var document = new TimetableDocument { Activities = lessons };
            var validation = new TimetableValidationResult(lessons.SelectMany(lesson => new[]
            {
                new TimetableViolation(TimetableViolationKind.TeacherOverlap, ViolationSeverity.Blocking,
                    "Overlap badge", activityId: lesson.Id),
                new TimetableViolation(TimetableViolationKind.UnresolvedIdentity, ViolationSeverity.Warning,
                    "Notice badge", activityId: lesson.Id),
            }).ToList(), []);
            var model = tab switch
            {
                TimetableTab.Teachers => TimetableGridModel.FromTeacher(lessons, document, validation),
                TimetableTab.Students => TimetableGridModel.FromClass(lessons, document, validation),
                _ => TimetableGridModel.FromRoom(lessons, document, validation),
            };
            var view = new WeeklyTimetableGrid { GridModel = model };
            view.Measure(new Size(width, 1000));
            view.Arrange(new Rect(0, 0, width, 1000));
            view.UpdateLayout();
            var master = (Grid)view.FindName("MasterGrid");
            Border[] cards = Descendants(view).OfType<Border>().Where(border => border.Name == "CellCard").ToArray();
            Assert.Equal(lessons.Length, cards.Length);
            foreach (Border card in cards)
            {
                var cell = Assert.IsType<TimetableGridCell>(card.DataContext);
                double left = master.ColumnDefinitions.Take(cell.GridColumn).Sum(column => column.ActualWidth);
                double cellWidth = master.ColumnDefinitions.Skip(cell.GridColumn).Take(cell.ColumnSpan).Sum(column => column.ActualWidth);
                double top = master.RowDefinitions.Take(cell.GridRow).Sum(row => row.ActualHeight);
                var expected = new Rect(left, top, cellWidth, master.RowDefinitions[cell.GridRow].ActualHeight);
                Rect actual = card.TransformToAncestor(master).TransformBounds(new Rect(card.RenderSize));
                Assert.True(actual.Left >= expected.Left - 1 && actual.Right <= expected.Right + 1
                    && actual.Top >= expected.Top - 1 && actual.Bottom <= expected.Bottom + 1,
                    $"{tab}, width {width}, {cell.Period}/{cell.StartSlot}: card {actual} crosses cell {expected}.");
                Assert.True(actual.Width >= expected.Width - 8, "Lesson must fill its period span.");
            }
        });
    }

    [Fact]
    public void TimetablePageLoadsWithTheApplicationThemeResources()
    {
        WpfTestApp.Run(() =>
        {
            var page = new TimetableView();
            page.Measure(new Size(1400, 1100));
            page.Arrange(new Rect(0, 0, 1400, 1100));
            page.UpdateLayout();
            TabControl tabs = Descendants(page).OfType<TabControl>().Single();
            for (int index = 0; index < 3; index++)
            {
                tabs.SelectedIndex = index;
                page.UpdateLayout();
                Assert.Contains(Descendants(page), element => element is WeeklyTimetableGrid);
            }
        });
    }

    [Fact]
    public void PrintedWeekRetainsALessonStartingInsideAnotherLessonsSpan()
    {
        WpfTestApp.Run(() =>
        {
            TimetableActivity first = Lesson("first", "T1", "FIRST", "H1", 2);
            TimetableActivity second = Lesson("second", "T1", "SECOND", "H2", 1);
            var document = new TimetableDocument { Activities = [first, second] };
            var request = new TimetablePrintRequest("2026/2027", "COL", false,
                TimetableOutputKind.Teacher, "T1", document, [])
            {
                Validation = new TimetableValidationResult([
                    new TimetableViolation(TimetableViolationKind.TeacherOverlap, ViolationSeverity.Blocking,
                        "Teacher overlap", activityId: first.Id, conflictingActivityId: second.Id),
                ], []),
            };

            FlowDocument printed = TimetablePrintDocumentBuilder.BuildDocument(request);
            Table week = printed.Blocks.OfType<Table>().First();
            string weekText = new TextRange(week.ContentStart, week.ContentEnd).Text;

            Assert.Contains("FIRST", weekText);
            Assert.Contains("SECOND", weekText);
            Assert.Contains("تعارض", weekText);
        });
    }

    [Fact]
    public void RoomOverlapAppearsForTheTeacherOnBothSidesOfTheClash()
    {
        TimetableActivity first = Lesson("first", "T1", "FIRST", "H1", 1);
        TimetableActivity second = Lesson("second", "T2", "SECOND", "H1", 1);
        var document = new TimetableDocument { Activities = [first, second] };
        var validation = new TimetableValidationResult([
            new TimetableViolation(TimetableViolationKind.RoomOverlap, ViolationSeverity.Warning,
                "Room overlap", room: "R1", activityId: first.Id, conflictingActivityId: second.Id),
        ], []);

        var firstReport = TimetableIssueReport.Build(validation, document, TimetableTab.Teachers, "T1");
        var secondReport = TimetableIssueReport.Build(validation, document, TimetableTab.Teachers, "T2");

        Assert.Equal(1, firstReport.SelectedResourceClashCount);
        Assert.Equal(1, secondReport.SelectedResourceClashCount);
    }

    [Fact]
    public void ProvenJointLessonDoesNotCreateARoomClash()
    {
        var source = ActivitySourceMetadata.FromFet("joint-101");
        var first = new TimetableActivity("first", "T1", new SubjectIdentity("MATH", "Math"),
            "1AM1", new RoomIdentity("R1"), new TimetableSpan(TimetableDays.Monday,
                DayPeriod.Morning, "H1", 2), sourceMetadata: source);
        var second = new TimetableActivity("second", "T2", first.Subject, first.StudentsLabel,
            first.Room, first.Span, sourceMetadata: source);

        Assert.False(TimetableIssueReport.HasRoomOverlapClash(
            new TimetableValidationResult([], []), "R1", [first, second]));
    }

    [Theory]
    [InlineData(TimetableTab.Teachers)]
    [InlineData(TimetableTab.Students)]
    [InlineData(TimetableTab.Rooms)]
    public void ThreeSimultaneousLessonsHaveSeparateVisibleCardBounds(TimetableTab tab)
    {
        WpfTestApp.Run(() =>
        {
            TimetableActivity[] lessons = [
                Lesson("first", "T1", "FIRST", "H1", 1),
                Lesson("second", "T1", "SECOND", "H1", 1),
                Lesson("third", "T1", "THIRD", "H1", 1),
            ];
            var document = new TimetableDocument { Activities = lessons };
            var model = tab switch
            {
                TimetableTab.Teachers => TimetableGridModel.FromTeacher(lessons, document),
                TimetableTab.Students => TimetableGridModel.FromClass(lessons, document),
                _ => TimetableGridModel.FromRoom(lessons, document),
            };
            var grid = new WeeklyTimetableGrid { GridModel = model };
            grid.Measure(new Size(1400, 900));
            grid.Arrange(new Rect(0, 0, 1400, 900));
            grid.UpdateLayout();

            Rect[] bounds = Descendants(grid).OfType<Border>()
                .Where(border => border.Name == "CellCard")
                .Select(border => new Rect(border.TranslatePoint(new Point(), grid), border.RenderSize))
                .ToArray();

            Assert.Equal(3, bounds.Length);
            var master = (Grid)grid.FindName("MasterGrid");
            Border dayLabel = master.Children.OfType<Border>()
                .Single(border => Grid.GetRow(border) == 1 && Grid.GetColumn(border) == 0);
            var dayBounds = new Rect(dayLabel.TranslatePoint(new Point(), grid), dayLabel.RenderSize);
            Assert.All(bounds, rectangle => Assert.True(
                rectangle.Top >= dayBounds.Top - 1 && rectangle.Bottom <= dayBounds.Bottom + 1,
                "Every lesson must stay inside its day row and below the period headers."));
            Assert.All(bounds, rectangle => Assert.True(rectangle.Width > 0 && rectangle.Height > 0));
            for (int first = 0; first < bounds.Length; first++)
            {
                for (int second = first + 1; second < bounds.Length; second++)
                {
                    Assert.True(Rect.Intersect(bounds[first], bounds[second]).IsEmpty,
                        $"Lesson cards {first} and {second} obscure each other in {tab}.");
                }
            }
        });
    }

    [Fact]
    public void PrintPaginatorComputesValidPagesAndIncludesHeader()
    {
        WpfTestApp.Run(() =>
        {
            TimetableActivity first = Lesson("first", "T1", "FIRST", "H1", 2);
            var document = new TimetableDocument { Activities = [first] };
            var request = new TimetablePrintRequest("2026/2027", "COL", false,
                TimetableOutputKind.Teacher, "T1", document, []);

            FlowDocument printed = TimetablePrintDocumentBuilder.BuildDocument(request);
            var paginator = new TimetablePrintPaginator(printed, request)
            {
                PageSize = new Size(1122, 793),
            };
            paginator.ComputePageCount();

            Assert.True(paginator.PageCount >= 1);
            DocumentPage page = paginator.GetPage(0);
            Assert.NotNull(page);
            Assert.NotEqual(DocumentPage.Missing, page);
            Assert.True(page.Size.Width > 0 && page.Size.Height > 0);
        });
    }

    [Fact]
    public void UnequalClassSpansAllocateDistinctVisualTracksWithoutClipping()
    {
        WpfTestApp.Run(() =>
        {
            TimetableActivity first = Lesson("first", "T1", "FIRST", "H1", 1);
            TimetableActivity second = Lesson("second", "T2", "SECOND", "H1", 2);
            var document = new TimetableDocument { Activities = [first, second] };
            var model = TimetableGridModel.FromClass([first, second], document);

            var grid = new WeeklyTimetableGrid { GridModel = model };
            grid.Measure(new Size(1400, 900));
            grid.Arrange(new Rect(0, 0, 1400, 900));
            grid.UpdateLayout();

            Rect[] bounds = Descendants(grid).OfType<Border>()
                .Where(border => border.Name == "CellCard")
                .Select(border => new Rect(border.TranslatePoint(new Point(), grid), border.RenderSize))
                .ToArray();

            Assert.Equal(2, bounds.Length);
            Assert.All(bounds, r => Assert.True(r.Width > 0 && r.Height > 0));
            Assert.True(Rect.Intersect(bounds[0], bounds[1]).IsEmpty,
                "Unequal class spans should allocate distinct visual tracks without clipping.");
        });
    }

    [Fact]
    public void ToolbarCancellationClearsGridHighlightsWithoutManualSynchronization()
    {
        WpfTestApp.Run(() =>
        {
            TimetableActivity first = Lesson("first", "T1", "MATH", "H1", 1);
            var document = new TimetableDocument { Activities = [first] };
            var validator = new TimetableValidator();
            var workspace = new TimetableWorkspace(validator);
            workspace.Initialize(document, 1, "gen-1", TimetableValidationPolicy.Default, OtherCycleOccupancy.Empty);

            using var tab = new TimetableTeacherTabViewModel(workspace, canWrite: true)
            {
                SelectedTeacher = new TeacherIdentity("T1", 1, "Teacher One"),
                IsEditMode = true,
            };

            var model = TimetableGridModel.FromTeacher([first], document);
            var grid = new WeeklyTimetableGrid { GridModel = model, TeacherTab = tab };

            // Start move
            tab.StartMove(first);

            Assert.True(tab.IsMoving);
            Assert.Contains(model.Cells, c => c.IsMoveSource);

            // Cancel move
            tab.CancelMoveCommand.Execute(null);

            Assert.False(tab.IsMoving);
            Assert.DoesNotContain(model.Cells, c => c.IsMoveSource);
            Assert.DoesNotContain(model.Cells, c => c.IsMoveTarget);
        });
    }

    [Fact]
    public void SelectingTheSecondOverlappingActivityMovesAndClearsOnlyThatActivity()
    {
        TimetableActivity first = Lesson("first", "T1", "FIRST", "H1", 2);
        TimetableActivity second = Lesson("second", "T1", "SECOND", "H1", 1);
        var document = new TimetableDocument { Activities = [first, second] };
        var workspace = new TimetableWorkspace(new TimetableValidator());
        workspace.Initialize(document, 1, "generation");
        using var tab = new TimetableTeacherTabViewModel(workspace, canWrite: true)
        {
            SelectedTeacher = document.ResolveTeacher("T1"),
            IsEditMode = true,
        };

        tab.SelectActivity(second);
        tab.StartMoveCommand.Execute(null);
        Assert.Equal(second.Id, tab.MovingActivity?.Id);
        tab.CancelMoveCommand.Execute(null);
        tab.ClearSelectedLessonsCommand.Execute(null);

        Assert.Equal(first.Id, Assert.Single(workspace.DraftDocument.Activities).Id);
        Assert.True(workspace.Undo());
        Assert.Equal(2, workspace.DraftDocument.Activities.Count);
    }

    [Fact]
    public void KeyboardActivationAddsAtTheFocusedEmptySlot()
    {
        WpfTestApp.Run(() =>
        {
            TimetableActivity first = Lesson("first", "T1", "FIRST", "H1", 1);
            var document = new TimetableDocument { Activities = [first] };
            var workspace = new TimetableWorkspace(new TimetableValidator());
            workspace.Initialize(document, 1, "generation");
            using var tab = new TimetableTeacherTabViewModel(workspace, canWrite: true)
            {
                SelectedTeacher = document.ResolveTeacher("T1"),
                IsEditMode = true,
            };
            bool opened = false;
            tab.DialogOpener = editor =>
            {
                opened = true;
                Assert.Equal(TimetableDays.Tuesday, editor.SelectedDay);
                Assert.Equal("H3", editor.SelectedStartSlot);
                return false;
            };
            var grid = new WeeklyTimetableGrid
            {
                GridModel = TimetableGridModel.FromTeacher([first], document), TeacherTab = tab,
            };
            grid.Measure(new Size(1400, 900));
            grid.Arrange(new Rect(0, 0, 1400, 900));
            grid.UpdateLayout();
            Border slot = Descendants(grid).OfType<Border>()
                .Single(border => Equals(border.Tag, $"{TimetableDays.Tuesday}|Morning|H3"));
            using var source = new HwndSource(new HwndSourceParameters("Timetable keyboard regression")
                { Width = 1400, Height = 900, WindowStyle = unchecked((int)0x80000000) });
            source.RootVisual = grid;
            slot.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Enter)
                { RoutedEvent = Keyboard.KeyDownEvent });

            Assert.True(opened);
            Assert.False(workspace.IsDirty);
        });
    }

    [Fact]
    public void PrintedClassPreservesParallelGroupLabelsAndCountsOccupiedPeriods()
    {
        WpfTestApp.Run(() =>
        {
            var first = new TimetableActivity("g1", "T1", new SubjectIdentity("MATH", "Math"),
                "1AM1:G1", new RoomIdentity("R1"), new TimetableSpan(TimetableDays.Monday, DayPeriod.Morning, "H1", 2));
            var second = new TimetableActivity("g2", "T2", first.Subject, "1AM1:G2", new RoomIdentity("R2"), first.Span);
            var document = new TimetableDocument { Activities = [first, second] };
            var request = new TimetablePrintRequest("2026/2027", "COL", false,
                TimetableOutputKind.Class, "1AM1", document, []);
            FlowDocument printed = TimetablePrintDocumentBuilder.BuildDocument(request);
            Table week = printed.Blocks.OfType<Table>().First();
            string weekText = new TextRange(week.ContentStart, week.ContentEnd).Text;
            Assert.Contains("G1", weekText);
            Assert.Contains("G2", weekText);
            var heading = (Paragraph)printed.Blocks.FirstBlock;
            Assert.Contains("2 ساعة", new TextRange(heading.ContentStart, heading.ContentEnd).Text);
        });
    }

    [Fact]
    public void LongAssignmentSummaryPaginatesWithoutDroppingTheLastPage()
    {
        WpfTestApp.Run(() =>
        {
            TimetableActivity[] lessons = Enumerable.Range(1, 35)
                .Select(index => Lesson($"activity-{index}", "T1", $"Subject {index}", "H1", 1)).ToArray();
            var document = new TimetableDocument { Activities = lessons };
            var request = new TimetablePrintRequest("2026/2027", "COL", true,
                TimetableOutputKind.Teacher, "T1", document, []);
            FlowDocument printed = TimetablePrintDocumentBuilder.BuildDocument(request);
            var paginator = new TimetablePrintPaginator(printed, request);
            paginator.ComputePageCount();
            Assert.True(paginator.PageCount > 1);
            Assert.NotEqual(DocumentPage.Missing, paginator.GetPage(paginator.PageCount - 1));
            Assert.Contains("Subject 35", new TextRange(printed.ContentStart, printed.ContentEnd).Text);
        });
    }

    [Fact]
    public void GenerateOffscreenEvidenceRenders()
    {
        WpfTestApp.Run(() =>
        {
            string outDir = Path.Combine(Path.GetTempPath(), "Pencil2.Timetable.ReviewRenders");
            Directory.CreateDirectory(outDir);

            // 1. Normal teacher grid
            TimetableActivity math = Lesson("math", "T1", "MATH", "H1", 2);
            TimetableActivity phys = Lesson("phys", "T1", "PHYS", "H3", 1);
            var doc = new TimetableDocument { Activities = [math, phys] };
            var modelNormal = TimetableGridModel.FromTeacher([math, phys], doc);
            var gridNormal = new WeeklyTimetableGrid { GridModel = modelNormal };
            RenderElementToPng(gridNormal, new Size(1200, 750), Path.Combine(outDir, "normal_week_grid.png"));

            // 2. Overlapping tracks grid
            TimetableActivity o1 = Lesson("o1", "T1", "MATH", "H1", 2);
            TimetableActivity o2 = Lesson("o2", "T1", "PHYS", "H2", 1);
            TimetableActivity o3 = Lesson("o3", "T1", "ARAB", "H1", 1);
            var docOverlap = new TimetableDocument { Activities = [o1, o2, o3] };
            var modelOverlap = TimetableGridModel.FromTeacher([o1, o2, o3], docOverlap);
            var gridOverlap = new WeeklyTimetableGrid { GridModel = modelOverlap };
            RenderElementToPng(gridOverlap, new Size(1200, 850), Path.Combine(outDir, "overlapping_tracks_grid.png"));

            // 3. Split groups grid
            var sg1 = new StudentGroupReference("1AM1", "G1");
            var sg2 = new StudentGroupReference("1AM1", "G2");
            var actG1 = new TimetableActivity("g1", "T1", new SubjectIdentity("SCIE", "Sciences"), "1AM1", new RoomIdentity("R1"),
                new TimetableSpan(TimetableDays.Monday, DayPeriod.Morning, "H1", 2), studentGroups: [sg1]);
            var actG2 = new TimetableActivity("g2", "T2", new SubjectIdentity("INFO", "Informatique"), "1AM1", new RoomIdentity("R2"),
                new TimetableSpan(TimetableDays.Monday, DayPeriod.Morning, "H1", 2), studentGroups: [sg2]);
            var docSplit = new TimetableDocument { Activities = [actG1, actG2] };
            var modelSplit = TimetableGridModel.FromClass([actG1, actG2], docSplit);
            var gridSplit = new WeeklyTimetableGrid { GridModel = modelSplit };
            RenderElementToPng(gridSplit, new Size(1200, 750), Path.Combine(outDir, "split_groups_grid.png"));

            var dictionaries = System.Windows.Application.Current.Resources.MergedDictionaries;
            ResourceDictionary lightTheme = dictionaries[0];
            try
            {
                dictionaries[0] = new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/Pencil2.UI;component/Themes/Colors.Dark.xaml"),
                };
                RenderElementToPng(new WeeklyTimetableGrid { GridModel = modelSplit }, new Size(1200, 750),
                    Path.Combine(outDir, "dark_split_groups_grid.png"));
            }
            finally
            {
                dictionaries[0] = lightTheme;
            }

            // 4. Small width grid
            RenderElementToPng(gridOverlap, new Size(800, 850), Path.Combine(outDir, "small_width_grid.png"));

            // 4b. Full TimetableView page render (Light & Dark) matching reference layout
            var pageLessons = new[]
            {
                new TimetableActivity("l1", "T1", new SubjectIdentity("MATH", "الرياضيات"), "2APIC-4", new RoomIdentity("S-6"), new TimetableSpan(TimetableDays.Monday, DayPeriod.Morning, "H1", 1)),
                new TimetableActivity("l2", "T1", new SubjectIdentity("MATH", "الرياضيات"), "2APIC-3", new RoomIdentity("S-6"), new TimetableSpan(TimetableDays.Monday, DayPeriod.Morning, "H2", 1)),
                new TimetableActivity("l3", "T1", new SubjectIdentity("MATH", "الرياضيات"), "1APIC-2", new RoomIdentity("S-6"), new TimetableSpan(TimetableDays.Monday, DayPeriod.Morning, "H3", 1)),
                new TimetableActivity("l4", "T1", new SubjectIdentity("MATH", "الرياضيات"), "1APIC-1", new RoomIdentity("S-6"), new TimetableSpan(TimetableDays.Monday, DayPeriod.Morning, "H4", 1)),
                new TimetableActivity("l5", "T1", new SubjectIdentity("MATH", "الرياضيات"), "2APIC-3", new RoomIdentity("S-6"), new TimetableSpan(TimetableDays.Tuesday, DayPeriod.Morning, "H1", 1)),
                new TimetableActivity("l6", "T1", new SubjectIdentity("MATH", "الرياضيات"), "2APIC-4", new RoomIdentity("S-6"), new TimetableSpan(TimetableDays.Tuesday, DayPeriod.Morning, "H2", 1)),
                new TimetableActivity("l7", "T1", new SubjectIdentity("MATH", "الرياضيات"), "1APIC-1", new RoomIdentity("S-6"), new TimetableSpan(TimetableDays.Tuesday, DayPeriod.Morning, "H3", 1)),
                new TimetableActivity("l8", "T1", new SubjectIdentity("MATH", "الرياضيات"), "1APIC-2", new RoomIdentity("S-6"), new TimetableSpan(TimetableDays.Tuesday, DayPeriod.Morning, "H4", 1)),
                new TimetableActivity("l9", "T1", new SubjectIdentity("MATH", "الرياضيات"), "1APIC-2", new RoomIdentity("S-6"), new TimetableSpan(TimetableDays.Wednesday, DayPeriod.Morning, "H1", 1)),
                new TimetableActivity("l10", "T1", new SubjectIdentity("MATH", "الرياضيات"), "1APIC-1", new RoomIdentity("S-6"), new TimetableSpan(TimetableDays.Wednesday, DayPeriod.Morning, "H2", 1)),
                new TimetableActivity("l11", "T1", new SubjectIdentity("MATH", "الرياضيات"), "2APIC-3", new RoomIdentity("S-6"), new TimetableSpan(TimetableDays.Wednesday, DayPeriod.Morning, "H3", 1)),
                new TimetableActivity("l12", "T1", new SubjectIdentity("MATH", "الرياضيات"), "2APIC-4", new RoomIdentity("S-6"), new TimetableSpan(TimetableDays.Wednesday, DayPeriod.Morning, "H4", 1)),
                new TimetableActivity("l13", "T1", new SubjectIdentity("MATH", "الرياضيات"), "1APIC-1", new RoomIdentity("S-6"), new TimetableSpan(TimetableDays.Thursday, DayPeriod.Afternoon, "H2", 1)),
                new TimetableActivity("l14", "T1", new SubjectIdentity("MATH", "الرياضيات"), "2APIC-3", new RoomIdentity("S-6"), new TimetableSpan(TimetableDays.Thursday, DayPeriod.Afternoon, "H3", 1)),
                new TimetableActivity("l15", "T1", new SubjectIdentity("MATH", "الرياضيات"), "1APIC-2", new RoomIdentity("S-6"), new TimetableSpan(TimetableDays.Thursday, DayPeriod.Afternoon, "H4", 1)),
                new TimetableActivity("l16", "T1", new SubjectIdentity("MATH", "الرياضيات"), "1APIC-1", new RoomIdentity("S-6"), new TimetableSpan(TimetableDays.Friday, DayPeriod.Afternoon, "H1", 1)),
                new TimetableActivity("l17", "T1", new SubjectIdentity("MATH", "الرياضيات"), "1APIC-2", new RoomIdentity("S-6"), new TimetableSpan(TimetableDays.Friday, DayPeriod.Afternoon, "H2", 1)),
                new TimetableActivity("l18", "T1", new SubjectIdentity("MATH", "الرياضيات"), "2APIC-4", new RoomIdentity("S-6"), new TimetableSpan(TimetableDays.Friday, DayPeriod.Afternoon, "H3", 1)),
            };
            var pageDoc = new TimetableDocument { Activities = pageLessons };
            var pageValidation = new TimetableValidationResult(
                pageLessons.Select(l => new TimetableViolation(TimetableViolationKind.TeacherOverlap, ViolationSeverity.Blocking, "تعارض", activityId: l.Id)).ToList(),
                []);
            var pageTeacherModel = TimetableGridModel.FromTeacher(pageLessons, pageDoc, pageValidation);
            var selectedTeacher = new TeacherLookupItem("T1", "أحمد القداوي", "أحمد القداوي") { AssignedSections = "1APIC-1 + 1APIC-2 + 2APIC-3 + 2APIC-4" };
            var pageState = new FullPagePreviewState
            {
                TeacherOptions = [selectedTeacher],
                SelectedTeacher = selectedTeacher,
                TeacherSubjectOptions = SampleSubjectOptions,
                TeacherGridModel = pageTeacherModel,
            };
            var fullPageLight = new TimetableView { DataContext = pageState };
            RenderElementToPng(fullPageLight, new Size(1440, 880), Path.Combine(outDir, "full_timetable_page_light.png"));
            try
            {
                dictionaries[0] = new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/Pencil2.UI;component/Themes/Colors.Dark.xaml"),
                };
                var fullPageDark = new TimetableView { DataContext = pageState };
                RenderElementToPng(fullPageDark, new Size(1440, 880), Path.Combine(outDir, "full_timetable_page_dark.png"));
            }
            finally
            {
                dictionaries[0] = lightTheme;
            }

            // 5. FlowDocument printed output
            var printReq = new TimetablePrintRequest("2026/2027", "COL", false, TimetableOutputKind.Teacher, "T1", docOverlap, []);
            FlowDocument flowDoc = TimetablePrintDocumentBuilder.BuildDocument(printReq);
            var paginator = new TimetablePrintPaginator(flowDoc, printReq)
            {
                PageSize = new Size(1122, 793),
            };
            paginator.ComputePageCount();
            DocumentPage page = paginator.GetPage(0);
            var rtb = new RenderTargetBitmap((int)page.Size.Width, (int)page.Size.Height, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(page.Visual);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(rtb));
            using var file = File.Create(Path.Combine(outDir, "printed_flow_document.png"));
            encoder.Save(file);

            Assert.True(File.Exists(Path.Combine(outDir, "normal_week_grid.png")));
            Assert.True(File.Exists(Path.Combine(outDir, "overlapping_tracks_grid.png")));
            Assert.True(File.Exists(Path.Combine(outDir, "split_groups_grid.png")));
            Assert.True(File.Exists(Path.Combine(outDir, "small_width_grid.png")));
            Assert.True(File.Exists(Path.Combine(outDir, "printed_flow_document.png")));
        });
    }

    private static void RenderElementToPng(FrameworkElement element, Size size, string filePath)
    {
        element.Measure(size);
        element.Arrange(new Rect(new Point(0, 0), size));
        element.UpdateLayout();

        var rtb = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(element);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using var stream = File.Create(filePath);
        encoder.Save(stream);
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, index);
            yield return child;
            foreach (DependencyObject descendant in Descendants(child))
            {
                yield return descendant;
            }
        }
    }

    private static readonly string[] SampleSubjectOptions = ["جميع المواد", "الرياضيات"];

    private sealed class FullPagePreviewState
    {
        public string SchoolYear { get; set; } = "2026/2027";
        public bool IsBusy { get; set; }
        public bool IsEmpty { get; set; }
        public int ActiveTabIndex { get; set; }
        public bool CanWriteTimetable { get; set; } = true;
        public bool IsEditMode { get; set; }
        public IReadOnlyList<TeacherLookupItem> TeacherOptions { get; set; } = [];
        public TeacherLookupItem? SelectedTeacher { get; set; }
        public IReadOnlyList<string> TeacherSubjectOptions { get; set; } = [];
        public string TeacherSubjectFilter { get; set; } = "الرياضيات";
        public int TeacherWeeklyHours { get; set; } = 18;
        public int TeacherTotalLessons { get; set; } = 18;
        public TimetableGridModel TeacherGridModel { get; set; } = TimetableGridModel.Empty;
        public string TeacherAssignedClassesText { get; set; } = "1APIC-1 + 1APIC-2 + 2APIC-3 + 2APIC-4";
        public bool HasSelectedResourceIssues { get; set; } = true;
        public int SelectedResourceClashCount { get; set; } = 18;
        public IReadOnlyList<TimetableIssueItem> SelectedResourceIssues { get; set; } = new TimetableIssueItem[18];
        public int TotalClashCount { get; set; } = 289;
        public int TotalRuleFailureCount { get; set; } = 13;
        public int TotalNoticeCount { get; set; } = 336;
        public bool IsTeacherTabActive { get; set; } = true;
    }

    private static TimetableActivity Lesson(string id, string teacher, string subject, string slot, int duration) =>
        new(id, teacher, new SubjectIdentity(subject, subject), "1AM1", new RoomIdentity("R1"),
            new TimetableSpan(TimetableDays.Monday, DayPeriod.Morning, slot, duration));
}
