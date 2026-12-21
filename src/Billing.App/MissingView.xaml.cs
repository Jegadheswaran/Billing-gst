using System.Windows.Controls;

namespace Billing.App;

public partial class MissingView : UserControl
{
    public MissingView(MainWindow window)
    {
        InitializeComponent();
        Explanation.Text = $"It should be at {App.Db.Paths.Database}. If you moved it, close this program and put it back. Otherwise restore the latest backup below.";
        Backups.Open(session: null, restored: window.ShowLogin);
    }
}
