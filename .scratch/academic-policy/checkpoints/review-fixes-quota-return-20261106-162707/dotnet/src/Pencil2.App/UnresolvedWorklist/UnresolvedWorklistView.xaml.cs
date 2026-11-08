// Step 2b: worklist view code-behind; the DataContext (viewmodel) is supplied
// by composition when the parent wires this view into the shell.
using System.Windows.Controls;

namespace Pencil2.App.UnresolvedWorklist;

public partial class UnresolvedWorklistView : UserControl
{
    public UnresolvedWorklistView() => InitializeComponent();
}
