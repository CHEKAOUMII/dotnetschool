using System.ComponentModel;
using System.Windows;
using Pencil2.App.Settings;

namespace Pencil2.App.Startup;

/// <summary>Hosts the first-run wizard; closes with DialogResult=true when the wizard reaches Done.</summary>
public partial class SetupWindow : Window
{
    public SetupWindow(SetupViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        Setup.DataContext = viewModel;
        viewModel.PropertyChanged += OnChanged;
        Loaded += (_, _) => viewModel.CheckRequiredCommand.Execute(null);
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SetupViewModel.Step) && sender is SetupViewModel { Step: SetupStep.Done })
        {
            DialogResult = true;
        }
    }
}
