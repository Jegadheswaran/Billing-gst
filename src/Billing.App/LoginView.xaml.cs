using System.Windows;
using System.Windows.Controls;
using Billing.Data;

namespace Billing.App;

public partial class LoginView : UserControl
{
    private readonly MainWindow window;
    private readonly Users users = new(App.Db, App.Messenger);
    private static AccountSecurity Security => SecurityFlows.Service;

    public LoginView(MainWindow window)
    {
        this.window = window;
        InitializeComponent();
        var today = App.Db.Today;
        Foot.Content = Ui.TitleBlock([(1.1, Ui.Fact("Today", Ui.Date(today))), (1, Ui.Fact("Financial year", Billing.Core.FinancialYear.Of(today).Label)), (1.6, Ui.Fact("Last backup", HomeView.LastBackup() is { } time ? char.ToUpper(time[0]) + time[1..] : "None yet"))]);
        Loaded += (_, _) => Username.FocusBox();
    }

    private async void SignIn(object sender, RoutedEventArgs e)
    {
        var (username, password) = (Username.Text, Password.Password);
        if (username.Trim().Length == 0 || password.Length == 0)
        {
            SignInMessage.Error(username.Trim().Length == 0 ? "Enter your username." : "Enter your password.");
            if (username.Trim().Length == 0) Username.FocusBox(); else Password.FocusBox();
            return;
        }
        Session? session = null;
        string? pending = null;
        SignInButton.Content = "Signing in";
        await Ui.Run(SignInForm, SignInMessage, () =>
        {
            try { session = users.SignIn(username, password); }
            catch (PendingVerificationException verify) { pending = verify.Token; }
        }, () => { if (session is not null) window.ShowHome(session); });
        SignInButton.Content = "Sign in";
        if (session is not null) return;
        if (pending is not null) { Activate(username, password, pending); return; }
        Password.Clear();
        Password.FocusBox();
    }

    private void OpenRecovery(object sender, RoutedEventArgs e) => Forgot();

    private void OpenRecoveryCode()
    {
        Show(RecoveryForm);
        (SignInButton.IsDefault, RecoverButton.IsDefault) = (false, true);
        RecoveryUsername.Text = Username.Text;
        RecoveryUsername.FocusBox();
    }

    private void CloseRecovery(object sender, RoutedEventArgs e) => BackToSignIn();

    private void BackToSignIn()
    {
        Show(SignInForm);
        (RecoverButton.IsDefault, SignInButton.IsDefault) = (false, true);
        NewPassword.Clear();
        Password.Clear();
        Username.FocusBox();
    }

    /// <summary>Shows one of the forms on the right, and hides the others.</summary>
    private void Show(UIElement form)
    {
        foreach (var x in new UIElement[] { SignInForm, RecoveryForm, CodePanel, Extra }) x.Visibility = x == form ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowExtra(params UIElement[] content)
    {
        Extra.Content = Ui.Stack(content);
        Show(Extra);
        Dispatcher.BeginInvoke(() => ((UIElement)Extra.Content).MoveFocus(new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.First)), System.Windows.Threading.DispatcherPriority.Input);
    }

    private static TextBlock Title(string text) => new() { Text = text, Style = Ui.Style("Title"), FontSize = 26, Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap };
    private Button Back() => Ui.Button("Back to sign in", "Link", BackToSignIn);

    /// <summary>A login whose email and mobile still need their codes. Signed in as soon as both are verified.</summary>
    private async void Activate(string username, string password, string token)
    {
        OtpStatus? sent = null;
        await Ui.Run(SignInForm, SignInMessage, () => sent = Security.Send(token), () => { });
        if (sent is null) return;
        var panel = new OtpPanel(Security, sent);
        var message = new Message();
        var screen = Ui.Stack();
        panel.Completed += async status =>
        {
            Session? session = null;
            await Ui.Run(screen, message, () => { Security.Activate(status.Token); session = users.SignIn(username, password); }, () => window.ShowHome(session!));
        };
        foreach (var x in new UIElement[] { Title("Verify your login"), SecurityFlows.Lead("Enter the code sent to your email and the code sent to your mobile. Your login works once both are verified."), panel, message, Back() })
            screen.Children.Add(x);
        ShowExtra(screen);
    }

    /// <summary>Forgot password: codes to the verified email and mobile, both needed, then a new password.</summary>
    private void Forgot()
    {
        var name = new TextField { Label = "Username", MaxLength = 40, Text = Username.Text };
        var message = new Message();
        var form = Ui.Stack();
        var send = Ui.Button("Send codes", "Primary", async () =>
        {
            var typed = name.Text;
            OtpStatus? sent = null;
            await Ui.Run(form, message, () => sent = Security.StartPasswordReset(typed), () => { });
            if (sent is null) return;
            var panel = new OtpPanel(Security, sent);
            panel.Completed += status => ChoosePassword(typed, status.Token);
            ShowExtra(Title("Enter both codes"), SecurityFlows.Lead("One code went to your email and another to your mobile. Each works once and for 5 minutes."), panel, Back());
        });
        (send.IsDefault, send.MinHeight, send.Margin) = (true, 40, new Thickness(0, 4, 0, 14));
        var code = Ui.Button("Use the administrator recovery code instead", "Link", OpenRecoveryCode);
        var lost = Ui.Button("Lost both your email and mobile? Ask for account recovery", "Link", RequestRecovery);
        foreach (var x in new UIElement[] { Title("Reset your password"), SecurityFlows.Lead("A code goes to your verified email and another to your verified mobile number. You need both."), name, message, send, code, lost, Back() })
        {
            if (x is Button { Style: var style } link && style == Ui.Style("Link")) link.Margin = new Thickness(0, 0, 0, 8);
            form.Children.Add(x);
        }
        ShowExtra(form);
    }

    private void ChoosePassword(string username, string token)
    {
        var (first, second) = (new PasswordField { Label = "New password, at least 8 characters" }, new PasswordField { Label = "New password again" });
        var message = new Message();
        var form = Ui.Stack();
        var save = Ui.Button("Save new password", "Primary", async () =>
        {
            if (first.Password != second.Password) { message.Error("The two new passwords are different."); return; }
            var chosen = first.Password;
            var done = false;
            await Ui.Run(form, message, () => { Security.ResetPassword(token, chosen); done = true; }, () => { });
            if (!done) return;
            Username.Text = username;
            BackToSignIn();
            SignInMessage.Success("Your password is changed. Sign in with the new one.");
        });
        (save.IsDefault, save.MinHeight, save.Margin) = (true, 40, new Thickness(0, 4, 0, 14));
        foreach (var x in new UIElement[] { Title("Choose a new password"), SecurityFlows.Lead("Both codes are verified. Your email and mobile will be told that the password changed."), first, second, message, save, Back() })
            form.Children.Add(x);
        ShowExtra(form);
    }

    /// <summary>For someone who lost both their email and mobile: a request that an administrator reviews. It changes nothing by itself.</summary>
    private void RequestRecovery()
    {
        var name = new TextField { Label = "Username", MaxLength = 40, Text = Username.Text };
        var full = new TextField { Label = "Your full name", MaxLength = 100 };
        var (email, mobile) = (new TextField { Label = "New email", MaxLength = 254 }, new TextField { Label = "New mobile number (India)", MaxLength = 20 });
        var reason = new TextField { Label = "What happened, and how the administrator can reach you", Multiline = true, MaxLength = 500 };
        var message = new Message();
        var form = Ui.Stack();
        var send = Ui.Button("Send request", "Primary", async () =>
        {
            var input = new RecoveryRequestInput(name.Text, full.Text, email.Text, mobile.Text, reason.Text);
            var done = false;
            await Ui.Run(form, message, () => { Security.RequestRecovery(input); done = true; }, () => { });
            if (!done) return;
            ShowExtra(Title("Request sent"), SecurityFlows.Lead("An administrator must confirm who you are, in person or in another way they trust, before anything changes. After they approve it, sign in with your password and verify the new email and mobile with codes. If you have also forgotten your password, the administrator can set a new one."), Back());
        });
        (send.IsDefault, send.MinHeight, send.Margin) = (true, 40, new Thickness(0, 4, 0, 14));
        foreach (var x in new UIElement[] { Title("Account recovery"), SecurityFlows.Lead("If you no longer have your email or your mobile number, ask an administrator to replace them."), name, full, email, mobile, reason, message, send, Back() })
            form.Children.Add(x);
        ShowExtra(form);
    }

    private async void Recover(object sender, RoutedEventArgs e)
    {
        var (username, code, password, next) = (RecoveryUsername.Text, RecoveryCode.Text, NewPassword.Password, "");
        await Ui.Run(RecoveryForm, RecoveryMessage, () => next = users.Recover(username, code, password), () =>
        {
            Show(CodePanel);
            CodePanel.Open("Password changed", next, "Go to sign in", window.ShowLogin);
        });
    }

}
