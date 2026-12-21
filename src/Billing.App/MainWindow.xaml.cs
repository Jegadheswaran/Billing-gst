using System.Windows;
using Billing.Data;

namespace Billing.App;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        (Width, Height) = (Math.Min(Width, SystemParameters.WorkArea.Width - 20), Math.Min(Height, SystemParameters.WorkArea.Height - 20));
        Closing += (_, e) => e.Cancel = Content is HomeView home && !home.MayLeave();
    }

    public void Show(DatabaseState state) => Content = state switch
    {
        DatabaseState.NotInstalled => new SetupView(this),
        DatabaseState.Missing => new MissingView(this),
        _ => new LoginView(this),
    };

    public void ShowLogin() => Content = new LoginView(this);
    public void ShowHome(Session session) => Content = new HomeView(this, session);
}
