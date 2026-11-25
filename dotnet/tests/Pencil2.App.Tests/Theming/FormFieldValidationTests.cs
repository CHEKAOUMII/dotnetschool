using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using Pencil2.App.Tests.TestSupport;
using Pencil2.UI.Controls;
using Xunit;

namespace Pencil2.App.Tests.Theming;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class FormFieldValidationTests
{
    [Fact]
    public void BindingConversionAndSetterExceptionsSurfaceInlineWithoutNotifyOnValidationError()
    {
        WpfTestApp.Run(() =>
        {
            var vm = new ValidationHarnessViewModel();
            TextBox input = CreateValidatedIntTextBox(vm, nameof(ValidationHarnessViewModel.NumericValue));
            var field = new FormField
            {
                Label = "القيمة",
                Hint = "أدخل عدداً حتى 100",
                Content = input,
            };

            Window window = CreateHostWindow(field, vm);
            window.Show();
            try
            {
                window.UpdateLayout();
                var errorPanel = Assert.IsType<Grid>(field.Template.FindName("ErrorPanel", field));
                var hintText = Assert.IsType<TextBlock>(field.Template.FindName("HintText", field));
                var errorText = Assert.IsType<TextBlock>(field.Template.FindName("ErrorText", field));

                Assert.False(field.HasError);
                Assert.Equal(string.Empty, field.DisplayError);
                Assert.Equal(Visibility.Collapsed, errorPanel.Visibility);
                Assert.Equal(Visibility.Visible, hintText.Visibility);
                Assert.Equal(AutomationLiveSetting.Assertive, AutomationProperties.GetLiveSetting(errorText));

                // Conversion failure on ValidatesOnExceptions=True without NotifyOnValidationError=True.
                input.Text = "not-a-number";
                window.UpdateLayout();

                Assert.True(Validation.GetHasError(input));
                Assert.True(field.HasError);
                Assert.False(string.IsNullOrWhiteSpace(field.DisplayError));
                Assert.Equal(string.Empty, field.Error);
                Assert.Equal(Visibility.Visible, errorPanel.Visibility);
                Assert.Equal(Visibility.Collapsed, hintText.Visibility);
                Assert.Equal(field.DisplayError, errorText.Text);

                // Setter validation exception replaces conversion error.
                input.Text = "200";
                window.UpdateLayout();

                Assert.True(field.HasError);
                Assert.Contains("Value must be <= 100", field.DisplayError, StringComparison.Ordinal);

                // Fixing the input clears inline error and restores hint.
                input.Text = "42";
                window.UpdateLayout();

                Assert.False(Validation.GetHasError(input));
                Assert.False(field.HasError);
                Assert.Equal(string.Empty, field.DisplayError);
                Assert.Equal(Visibility.Collapsed, errorPanel.Visibility);
                Assert.Equal(Visibility.Visible, hintText.Visibility);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void ExplicitErrorTakesPriorityOverValidationErrorAndFallsBackWhenCleared()
    {
        WpfTestApp.Run(() =>
        {
            var vm = new ValidationHarnessViewModel();
            TextBox input = CreateValidatedIntTextBox(vm, nameof(ValidationHarnessViewModel.NumericValue));
            var field = new FormField
            {
                Label = "القيمة",
                Content = input,
            };
            field.SetBinding(FormField.ErrorProperty, new Binding(nameof(ValidationHarnessViewModel.ExplicitError))
            {
                Mode = BindingMode.TwoWay,
            });

            Window window = CreateHostWindow(field, vm);
            window.Show();
            try
            {
                window.UpdateLayout();

                input.Text = "invalid";
                window.UpdateLayout();

                Assert.True(field.HasError);
                Assert.Equal(string.Empty, vm.ExplicitError);
                string validationMessage = field.DisplayError;
                Assert.False(string.IsNullOrWhiteSpace(validationMessage));

                vm.ExplicitError = "Custom server error";
                window.UpdateLayout();

                Assert.True(field.HasError);
                Assert.Equal("Custom server error", field.DisplayError);
                Assert.Equal("Custom server error", field.Error);

                // Clearing explicit Error while child binding is still invalid restores descendant validation error.
                vm.ExplicitError = string.Empty;
                window.UpdateLayout();

                Assert.True(field.HasError);
                Assert.Equal(validationMessage, field.DisplayError);

                input.Text = "15";
                window.UpdateLayout();

                Assert.False(field.HasError);
                Assert.Equal(string.Empty, field.DisplayError);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void ContentReplacementAndRemovalResetDescendantValidationState()
    {
        WpfTestApp.Run(() =>
        {
            var vm = new ValidationHarnessViewModel();
            TextBox invalidInput = CreateValidatedIntTextBox(vm, nameof(ValidationHarnessViewModel.NumericValue));
            var field = new FormField
            {
                Label = "القيمة",
                Content = invalidInput,
            };

            Window window = CreateHostWindow(field, vm);
            window.Show();
            try
            {
                window.UpdateLayout();

                invalidInput.Text = "bad";
                window.UpdateLayout();
                Assert.True(field.HasError);

                field.Content = new TextBox();
                window.UpdateLayout();
                Assert.False(field.HasError);
                Assert.Equal(string.Empty, field.DisplayError);

                // Attaching an already-invalid element reflects its active validation error immediately,
                // and clearing Content resets it cleanly.
                field.Content = invalidInput;
                window.UpdateLayout();
                Assert.True(field.HasError);
                Assert.False(string.IsNullOrWhiteSpace(field.DisplayError));

                field.Content = null;
                window.UpdateLayout();
                Assert.False(field.HasError);
                Assert.Equal(string.Empty, field.DisplayError);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void NestedFormFieldsOwnOnlyTheirOwnSubtreeAndIsolateHasErrorInheritance()
    {
        WpfTestApp.Run(() =>
        {
            var vm = new ValidationHarnessViewModel();
            TextBox outerInput = CreateValidatedIntTextBox(vm, nameof(ValidationHarnessViewModel.NumericValue));
            TextBox innerInput = CreateValidatedIntTextBox(vm, nameof(ValidationHarnessViewModel.SecondaryNumericValue));

            var innerField = new FormField
            {
                Label = "داخلي",
                Content = innerInput,
            };
            var container = new StackPanel();
            container.Children.Add(outerInput);
            container.Children.Add(innerField);

            var outerField = new FormField
            {
                Label = "خارجي",
                Content = container,
            };

            Window window = CreateHostWindow(outerField, vm);
            window.Show();
            try
            {
                window.UpdateLayout();

                // Inner invalid -> inner reports error, outer stays clean.
                innerInput.Text = "bad-inner";
                window.UpdateLayout();

                Assert.True(innerField.HasError);
                Assert.False(string.IsNullOrWhiteSpace(innerField.DisplayError));
                Assert.False(outerField.HasError);
                Assert.Equal(string.Empty, outerField.DisplayError);

                // Inner fixed, outer invalid -> outer reports error, inner and innerInput stay clean.
                innerInput.Text = "10";
                outerInput.Text = "bad-outer";
                window.UpdateLayout();

                Assert.True(outerField.HasError);
                Assert.False(string.IsNullOrWhiteSpace(outerField.DisplayError));
                Assert.False(innerField.HasError);
                Assert.Equal(string.Empty, innerField.DisplayError);
                Assert.False(FormField.GetHasError(innerInput));
                Assert.True(FormField.GetHasError(outerInput));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void MultipleInvalidChildrenAggregateMessagesInOrderAndResetWhenFixed()
    {
        WpfTestApp.Run(() =>
        {
            var vm = new ValidationHarnessViewModel();
            TextBox firstInput = CreateValidatedIntTextBox(vm, nameof(ValidationHarnessViewModel.FirstPositive));
            TextBox secondInput = CreateValidatedIntTextBox(vm, nameof(ValidationHarnessViewModel.SecondPositive));

            var panel = new StackPanel();
            panel.Children.Add(firstInput);
            panel.Children.Add(secondInput);

            var field = new FormField
            {
                Label = "الحدود",
                Content = panel,
            };

            Window window = CreateHostWindow(field, vm);
            window.Show();
            try
            {
                window.UpdateLayout();

                firstInput.Text = "-1";
                secondInput.Text = "-2";
                window.UpdateLayout();

                Assert.True(field.HasError);
                Assert.Equal(
                    "First invalid" + Environment.NewLine + "Second invalid",
                    field.DisplayError);

                firstInput.Text = "5";
                window.UpdateLayout();

                Assert.True(field.HasError);
                Assert.Equal("Second invalid", field.DisplayError);

                secondInput.Text = "8";
                window.UpdateLayout();

                Assert.False(field.HasError);
                Assert.Equal(string.Empty, field.DisplayError);
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static TextBox CreateValidatedIntTextBox(ValidationHarnessViewModel viewModel, string propertyName)
    {
        var textBox = new TextBox { DataContext = viewModel };
        var binding = new Binding(propertyName)
        {
            Mode = BindingMode.TwoWay,
            UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged,
            ValidatesOnExceptions = true,
        };
        Assert.False(binding.NotifyOnValidationError);
        textBox.SetBinding(TextBox.TextProperty, binding);
        return textBox;
    }

    private static Window CreateHostWindow(FrameworkElement content, ValidationHarnessViewModel viewModel) =>
        new()
        {
            ShowInTaskbar = false,
            Width = 500,
            Height = 400,
            DataContext = viewModel,
            Content = content,
        };

    private sealed class ValidationHarnessViewModel : INotifyPropertyChanged
    {
        private int _numericValue = 10;
        private int _secondaryNumericValue = 10;
        private int _firstPositive = 1;
        private int _secondPositive = 1;
        private string _explicitError = string.Empty;

        public event PropertyChangedEventHandler? PropertyChanged;

        public int NumericValue
        {
            get => _numericValue;
            set
            {
                if (value > 100)
                {
                    throw new InvalidOperationException("Value must be <= 100");
                }

                SetField(ref _numericValue, value);
            }
        }

        public int SecondaryNumericValue
        {
            get => _secondaryNumericValue;
            set => SetField(ref _secondaryNumericValue, value);
        }

        public int FirstPositive
        {
            get => _firstPositive;
            set
            {
                if (value <= 0)
                {
                    throw new InvalidOperationException("First invalid");
                }

                SetField(ref _firstPositive, value);
            }
        }

        public int SecondPositive
        {
            get => _secondPositive;
            set
            {
                if (value <= 0)
                {
                    throw new InvalidOperationException("Second invalid");
                }

                SetField(ref _secondPositive, value);
            }
        }

        public string ExplicitError
        {
            get => _explicitError;
            set => SetField(ref _explicitError, value);
        }

        private void SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value))
            {
                return;
            }

            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
