using System.Windows;
using System.Windows.Controls;
using Billing.Data;

namespace Billing.App;

public partial class SetupView : UserControl
{
    /// <summary>Every business enters its own details. Tamil Nadu is only the first state offered; any state can be chosen.</summary>
    public static readonly Company Suggested = new("", StateCode: "33");

    private readonly MainWindow window;

    public SetupView(MainWindow window)
    {
        this.window = window;
        InitializeComponent();
        (CompanyName.Text, Address.Text, State.Code, Phone.Text, Email.Text, Gstin.Text) =
            (Suggested.Name, Suggested.Address, Suggested.StateCode, Suggested.Phone, Suggested.Email, Suggested.Gstin);
        Loaded += (_, _) => CompanyName.Box.Focus();
    }

    private async void Finish(object sender, RoutedEventArgs e)
    {
        if (Password.Password != Repeat.Password)
        {
            Feedback.Error("The two passwords are different.");
            Repeat.FocusBox();
            return;
        }
        var company = Suggested with { Name = CompanyName.Text, Address = Address.Text, StateCode = State.Code, Phone = Phone.Text, Email = Email.Text, Gstin = Gstin.Text };
        var (username, name, password, code) = (Username.Text, DisplayName.Text, Password.Password, "");
        await Ui.Run(Form, Feedback, () => code = new Users(App.Db).SetUp(company, username, name, password), () =>
        {
            Form.Visibility = Visibility.Collapsed;
            CodePanel.Open("Setup is complete", code, "Go to sign in", window.ShowLogin);
        });
    }
}
