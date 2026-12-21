using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;

namespace Billing.App;

public partial class RecoveryCodePanel : UserControl
{
    private Action finished = () => { };

    public RecoveryCodePanel() => InitializeComponent();

    public void Open(string heading, string code, string button, Action whenFinished)
    {
        (Heading.Text, Code.Text, Continue.Content, finished) = (heading, code, button, whenFinished);
        Continue.IsDefault = true;
        Visibility = Visibility.Visible;
        Code.Focus();
        Code.SelectAll();
    }

    private void Copy(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(Code.Text);
            Copied.Visibility = Visibility.Visible;
        }
        catch (COMException)
        {
            // Another program is holding the clipboard. The code stays selected, so it can still be written down.
            Code.Focus();
            Code.SelectAll();
        }
    }

    private void Finish(object sender, RoutedEventArgs e) => finished();
}
