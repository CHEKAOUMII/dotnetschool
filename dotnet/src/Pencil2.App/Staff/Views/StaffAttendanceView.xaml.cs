using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Pencil2.UI.Accessibility;

namespace Pencil2.App.Staff.Views;

public partial class StaffAttendanceView : UserControl
{
    private StaffAttendanceViewModel? _subscribedViewModel;

    public StaffAttendanceView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Unloaded += OnUnloaded;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        DetachViewModel();
        if (e.NewValue is StaffAttendanceViewModel viewModel)
        {
            _subscribedViewModel = viewModel;
            viewModel.FocusFieldRequested += OnFocusFieldRequested;
            viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => DetachViewModel();

    private void DetachViewModel()
    {
        if (_subscribedViewModel is null)
        {
            return;
        }

        _subscribedViewModel.FocusFieldRequested -= OnFocusFieldRequested;
        _subscribedViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _subscribedViewModel = null;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(StaffAttendanceViewModel.LiveAnnouncement)
            && _subscribedViewModel?.LiveAnnouncement is { Length: > 0 } message)
        {
            LiveAnnouncer.Announce(this, message);
        }
    }

    private void OnFocusFieldRequested(object? sender, string? fieldKey)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => FocusField(fieldKey));
    }

    private void FocusField(string? fieldKey)
    {
        FrameworkElement? target = fieldKey switch
        {
            "Teacher" => TeacherPicker,
            "Date" => DateRangeInput,
            "ArrivalTime" => ArrivalTimeInput,
            "LateMinutes" => LateMinutesInput,
            "Acknowledge" => AcknowledgeCheckBox,
            _ => TeacherPicker,
        };

        if (target is null || !target.IsVisible || !target.IsEnabled)
        {
            return;
        }

        if (target.Focusable)
        {
            target.Focus();
            return;
        }

        target.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }
}
