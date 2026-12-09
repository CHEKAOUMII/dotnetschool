using System.Windows.Controls;
using System.Windows.Input;

namespace Pencil2.App.Teachers.Views;

public partial class TeacherEditorView : UserControl
{
    public TeacherEditorView()
    {
        InitializeComponent();
    }

    /// <summary>Moves keyboard focus to the primary form field when the modal opens.</summary>
    public void FocusPrimaryField()
    {
        if (FullNameTextBox.Focus())
        {
            FullNameTextBox.CaretIndex = FullNameTextBox.Text.Length;
            return;
        }

        MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }

    internal bool DismissOpenDropdown()
    {
        ComboBox dropdown = SubjectComboBox.IsDropDownOpen ? SubjectComboBox : FunctionComboBox;
        if (!dropdown.IsDropDownOpen)
        {
            return false;
        }

        dropdown.IsDropDownOpen = false;
        return true;
    }
}
