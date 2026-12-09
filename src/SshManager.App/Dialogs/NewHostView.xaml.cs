using System.Windows.Controls;

namespace SshManager.App.Dialogs;

public partial class NewHostView : UserControl
{
    public NewHostView()
    {
        InitializeComponent();
        Loaded += (_, _) => AliasBox.Focus();
    }
}
