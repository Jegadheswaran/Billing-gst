using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Billing.Core;
using Billing.Data;

namespace Billing.App;

/// <summary>
/// The email code for one verification. <see cref="Completed"/> is raised once it is verified.
/// </summary>
public sealed class OtpPanel : StackPanel
{
    private readonly AccountSecurity security;
    private readonly Dictionary<Channel, Card> cards = [];
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private OtpStatus status;
    private bool finished;
    private readonly bool privateRecovery;
    private DateTime privateResendUntil;

    public event Action<OtpStatus>? Completed;
    public OtpStatus Status => status;

    private sealed record Card(Border Frame, TextBlock Note, ContentControl Tag, TextField Code, Button Verify, Button Resend, Message Message, StackPanel Entry);

    public OtpPanel(AccountSecurity security, OtpStatus status, bool privateRecovery = false)
    {
        (this.security, this.status, this.privateRecovery) = (security, status, privateRecovery);
        privateResendUntil = DateTime.Now.Add(AccountSecurity.ResendAfter);
        foreach (var channel in status.Channels.Select(x => x.Channel)) Children.Add(Build(channel));
        timer.Tick += (_, _) => Countdown();
        Loaded += (_, _) => { timer.Start(); Refresh(); FocusNext(); };
        Unloaded += (_, _) => timer.Stop();
    }

    private Border Build(Channel channel)
    {
        var icon = Ui.Icon(Glyph.Mail, 16, "Royal");
        icon.Margin = new Thickness(0, 2, 10, 0);
        var tag = new ContentControl { Focusable = false, VerticalAlignment = VerticalAlignment.Center };
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(tag, Dock.Right);
        head.Children.Add(tag);
        head.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, new TextBlock { Text = "Email code", Style = Ui.Style("Strong"), FontSize = 14 } } });
        var note = new TextBlock { Style = Ui.Style("Small"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        AutomationProperties.SetLiveSetting(note, AutomationLiveSetting.Polite);
        var code = new TextField { Label = $"{OneTimeCodes.Digits}-digit code from your email", MaxLength = 12 };
        (code.Box.FontSize, code.Box.Height) = (17, 40);
        code.Margin = new Thickness(0);
        var verify = Ui.Button("Verify", "Primary", () => Verify(channel));
        AutomationProperties.SetName(verify, "Verify the email code");
        (verify.VerticalAlignment, verify.MinHeight, verify.Margin) = (VerticalAlignment.Bottom, 40, new Thickness(10, 0, 0, 0));
        var resend = Ui.Button("Send a new code", "Link", () => Resend(channel));
        AutomationProperties.SetName(resend, "Send a new email code");
        resend.HorizontalAlignment = HorizontalAlignment.Left;
        var message = new Message();
        var row = new DockPanel();
        DockPanel.SetDock(verify, Dock.Right);
        row.Children.Add(verify);
        row.Children.Add(code);
        var entry = Ui.Stack(row, message, resend);
        code.Box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Verify(channel); } };
        var frame = new Border { BorderBrush = Ui.Brush("LineMid"), BorderThickness = new Thickness(1), Padding = new Thickness(14, 12, 14, 10), Margin = new Thickness(0, 0, 0, 10), Background = System.Windows.Media.Brushes.White, Child = Ui.Stack(head, note, entry) };
        cards[channel] = new Card(frame, note, tag, code, verify, resend, message, entry);
        return frame;
    }

    private async void Verify(Channel channel)
    {
        var card = cards[channel];
        var typed = card.Code.Text;
        OtpStatus? next = null;
        await Ui.Run(card.Frame, card.Message, () =>
        {
            try { next = security.Verify(status.Token, channel, typed); }
            catch (BillingException) when (privateRecovery)
            { throw new BillingException("The code is incorrect, expired, or unavailable. Check the email and try again."); }
        }, () => status = next!);
        if (next is null) { card.Code.FocusBox(); Reload(); return; }
        Refresh();
        FocusNext();
    }

    private async void Resend(Channel channel)
    {
        var card = cards[channel];
        if (privateRecovery)
        {
            OtpStatus? replacement = null;
            await Ui.Run(card.Frame, card.Message, () =>
            {
                try { replacement = security.Resend(status.Token, channel); }
                catch (BillingException) { }
            }, () => { if (replacement is not null) status = replacement; });
            privateResendUntil = DateTime.Now.Add(AccountSecurity.ResendAfter);
            card.Code.Box.Clear();
            card.Message.Success("If this email is eligible, a code can be sent. Check its inbox.");
            Refresh();
            return;
        }
        OtpStatus? next = null;
        await Ui.Run(card.Frame, card.Message, () =>
        {
            try { next = security.Resend(status.Token, channel); }
            catch (BillingException) when (privateRecovery)
            { throw new BillingException("If this address is eligible, another code can be sent after the resend wait."); }
        }, () => status = next!);
        if (next is not null) { card.Code.Box.Clear(); card.Code.FocusBox(); }
        Refresh();
    }

    /// <summary>After a refused code, so the tries left and the state are current.</summary>
    private void Reload()
    {
        try { status = security.Status(status.Token); } catch (BillingException) { }
        Refresh();
    }

    private void Refresh()
    {
        foreach (var x in status.Channels)
        {
            var card = cards[x.Channel];
            if (privateRecovery)
            {
                card.Note.Text = "If this address is eligible, check its inbox for an email code.";
                card.Note.Foreground = Ui.Brush("InkSoft");
                card.Tag.Content = Ui.Tag("Unpaid", "Email code");
                card.Entry.Visibility = Visibility.Visible;
                (card.Code.IsEnabled, card.Verify.IsEnabled) = (true, true);
                card.Frame.BorderBrush = Ui.Brush("LineMid");
                continue;
            }
            card.Note.Text = x.State == CodeState.Sent && x.AttemptsLeft < AccountSecurity.MaxAttempts ? $"{x.Note} {x.AttemptsLeft} tries left." : x.Note;
            card.Note.Foreground = Ui.Brush(x.State is CodeState.Failed or CodeState.Locked ? "ErrorInk" : "InkSoft");
            card.Tag.Content = x.State switch
            {
                CodeState.Verified => Ui.Tag("Active", "Verified"),
                CodeState.Sent => Ui.Tag("Unpaid", "Code sent"),
                CodeState.Failed => Ui.Tag("Overdue", "Not sent"),
                CodeState.Locked => Ui.Tag("Overdue", "Locked"),
                CodeState.Expired => Ui.Tag("Part paid", "Expired"),
                _ => Ui.Tag("Draft", "Not sent yet"),
            };
            card.Entry.Visibility = x.State == CodeState.Verified ? Visibility.Collapsed : Visibility.Visible;
            (card.Code.IsEnabled, card.Verify.IsEnabled) = (x.State == CodeState.Sent, x.State == CodeState.Sent);
            card.Frame.BorderBrush = Ui.Brush(x.State == CodeState.Verified ? "SuccessInk" : "LineMid");
        }
        shown = DateTime.Now; // the seconds to wait were counted from this status
        Countdown();
        if (status.Complete && !finished)
        {
            finished = true;
            timer.Stop();
            Completed?.Invoke(status);
        }
    }

    /// <summary>The resend link waits 60 seconds after each code, and says how long is left.</summary>
    private void Countdown()
    {
        foreach (var x in status.Channels)
        {
            var card = cards[x.Channel];
            var wait = privateRecovery
                ? Math.Max(0, (int)Math.Ceiling((privateResendUntil - DateTime.Now).TotalSeconds))
                : Math.Max(0, x.SecondsToResend - (int)(DateTime.Now - shown).TotalSeconds);
            card.Resend.IsEnabled = wait == 0;
            card.Resend.Content = wait == 0 ? (x.State == CodeState.NotSent ? "Send the code" : "Send a new code") : $"Send a new code in {wait} s";
        }
    }

    private DateTime shown = DateTime.Now;

    private void FocusNext()
    {
        var next = privateRecovery ? status.Channels.FirstOrDefault() : status.Channels.FirstOrDefault(x => x.State == CodeState.Sent);
        if (next is not null) Dispatcher.BeginInvoke(() => cards[next.Channel].Code.FocusBox(), DispatcherPriority.Input);
    }
}

/// <summary>A small window that goes through steps, such as: confirm it is you, then choose a new password.</summary>
public sealed class Steps
{
    private readonly ContentControl body = new() { Focusable = false };
    private readonly Window window;

    public Steps(string title, double width = 480)
    {
        body.Margin = new Thickness(22, 18, 22, 20);
        window = Dialog.Frame(title, new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Content = body }, width);
    }

    public void Show(params UIElement[] content)
    {
        body.Content = Ui.Stack(content);
        window.Dispatcher.BeginInvoke(() => ((UIElement)body.Content).MoveFocus(new TraversalRequest(FocusNavigationDirection.First)), DispatcherPriority.Input);
    }

    public void Close() => window.Close();
    public void Open() => window.ShowDialog();

    /// <summary>A button row: a quiet way back on the left, the main action on the right.</summary>
    public static DockPanel Actions(Button main, Button? other = null)
    {
        var row = new DockPanel { Margin = new Thickness(0, 6, 0, 0), LastChildFill = false };
        DockPanel.SetDock(main, Dock.Right);
        row.Children.Add(main);
        main.MinWidth = 130;
        if (other is not null) { DockPanel.SetDock(other, Dock.Left); row.Children.Add(other); }
        return row;
    }
}

/// <summary>Email verification flows shared by the sign-in screen and Settings.</summary>
public static class SecurityFlows
{
    public static AccountSecurity Service => new(App.Db, App.Messenger);

    public static TextBlock Lead(string text)
    {
        var lead = Ui.Text(text, below: 14);
        lead.TextWrapping = TextWrapping.Wrap;
        return lead;
    }

    /// <summary>Settings: verify the current email, then choose a new password.</summary>
    public static void ResetOwnPassword(HomeView home)
    {
        var steps = new Steps("Reset your password");
        Confirm(steps, home.Session, "Reset your password", token =>
        {
            var (first, second) = (new PasswordField { Label = "New password, at least 8 characters" }, new PasswordField { Label = "New password again" });
            var message = new Message();
            var form = Ui.Stack();
            var save = Ui.Button("Save new password", "Primary", async () =>
            {
                if (first.Password != second.Password) { message.Error("The two new passwords are different."); return; }
                var chosen = first.Password;
                var done = false;
                await Ui.Run(form, message, () => { Service.ResetOwnPassword(home.Session, token, chosen); done = true; }, () => { });
                if (!done) return;
                steps.Close();
                home.Notify("Your password is reset. A notice was sent to your email.");
            });
            save.IsDefault = true;
            foreach (var x in new UIElement[] { Lead("Your email is verified. Choose your new password."), first, second, message, Steps.Actions(save) }) form.Children.Add(x);
            steps.Show(form);
        });
        steps.Open();
    }

    /// <summary>
    /// Settings: change email and mobile contact information. The current email is verified first; a new email is verified
    /// before it is saved. A login without a verified email proves its password before adding one.
    /// </summary>
    public static void ChangeContacts(HomeView home, ContactDetails current, Action changed)
    {
        var steps = new Steps(current.Verified ? "Change contact details" : "Add your email");
        void Enter(string? identity)
        {
            var (email, mobile) = (new TextField { Label = current.Verified ? "New email, or leave it as it is" : "Email", MaxLength = 254, Text = current.Email }, new TextField { Label = current.Verified ? "New mobile contact, or leave it as it is" : "Mobile contact (optional)", MaxLength = 20, Text = current.Mobile });
            var password = new PasswordField { Label = "Your password" };
            var message = new Message();
            var form = Ui.Stack();
            var send = Ui.Button(current.Verified ? "Continue" : "Verify email", "Primary", async () =>
            {
                var (e, m, p) = (email.Text, mobile.Text, password.Password);
                OtpStatus? sent = null;
                await Ui.Run(form, message, () => sent = Service.StartContactChange(home.Session, identity, current.Verified ? null : p, e, m), () => { });
                if (sent is not null) Verify(identity, sent);
            });
            send.IsDefault = true;
            var lead = current.Verified
                ? "Confirm changes to your email or mobile contact. A code is sent only to your email; a new email is saved after its code is verified."
                : "Add the email used for login and password recovery. Mobile is optional contact information. A code is sent to verify the email.";
            foreach (var x in new UIElement[] { Lead(lead), email, mobile }) form.Children.Add(x);
            if (!current.Verified) form.Children.Add(password);
            form.Children.Add(message);
            form.Children.Add(Steps.Actions(send));
            steps.Show(form);
        }
        void Verify(string? identity, OtpStatus sent)
        {
            var panel = new OtpPanel(Service, sent);
            var message = new Message();
            var form = Ui.Stack(Lead("Enter the email code to finish this change."), panel, message);
            panel.Completed += async status =>
            {
                var done = false;
                await Ui.Run(form, message, () => { Service.ChangeContacts(home.Session, identity, status.Token); done = true; }, () => { });
                if (!done) return;
                steps.Close();
                home.Notify("Your contact details are saved. Your email is verified.");
                changed();
            };
            steps.Show(form);
        }
        if (current.Verified) Confirm(steps, home.Session, "Change email or mobile", token => Enter(token)); else Enter(null);
        steps.Open();
    }

    /// <summary>The first step of a change: verify the current email so only its owner can go on.</summary>
    private static void Confirm(Steps steps, Session session, string what, Action<string> confirmed)
    {
        var message = new Message();
        var form = Ui.Stack();
        var send = Ui.Button("Send an email code", "Primary", async () =>
        {
            OtpStatus? sent = null;
            await Ui.Run(form, message, () => sent = Service.StartIdentityCheck(session), () => { });
            if (sent is null) return;
            var panel = new OtpPanel(Service, sent);
            panel.Completed += status => confirmed(status.Token);
            steps.Show(Lead("Enter the email code. It works once and expires in 5 minutes."), panel);
        });
        send.IsDefault = true;
        foreach (var x in new UIElement[] { Lead($"{what}: first confirm it is you with a code sent to your email."), message, Steps.Actions(send) }) form.Children.Add(x);
        steps.Show(form);
    }

    /// <summary>An administrator has added a login and its owner is present: the codes go out now, and the owner types them here.</summary>
    public static bool VerifyNewLogin(Session administrator, long userId, string name)
    {
        var steps = new Steps($"Verify {name}");
        var verified = false;
        var message = new Message();
        var form = Ui.Stack();
        var send = Ui.Button("Send an email code", "Primary", async () =>
        {
            OtpStatus? sent = null;
            await Ui.Run(form, message, () => sent = Service.StartActivation(administrator, userId), () => { });
            if (sent is null) return;
            var panel = new OtpPanel(Service, sent);
            var after = new Message();
            var codes = Ui.Stack(Lead($"{name} enters the code from their email."), panel, after);
            panel.Completed += async status =>
            {
                await Ui.Run(codes, after, () => { Service.Activate(status.Token); verified = true; }, () => { });
                if (verified) steps.Close();
            };
            steps.Show(codes);
        });
        send.IsDefault = true;
        foreach (var x in new UIElement[] { Lead($"{name} can sign in after verifying their email. If they are here, send the code now. Otherwise they will get it when they first sign in."), message, Steps.Actions(send) })
            form.Children.Add(x);
        steps.Show(form);
        steps.Open();
        return verified;
    }
}

/// <summary>Settings, Security and account: the signed-in person's own email, mobile and password, then the administrators' parts.</summary>
public sealed class SecurityView : UserControl
{
    public SecurityView(HomeView home)
    {
        var body = Ui.Stack();
        void Draw()
        {
            body.Children.Clear();
            ContactDetails me;
            try { me = SecurityFlows.Service.ContactsOf(home.Session); }
            catch (BillingException problem) { body.Children.Add(Ui.Text(problem.Message)); return; }

            body.Children.Add(Heading("Your email and mobile contact"));
            FrameworkElement State(string value, bool verified) => Ui.Stack(new TextBlock { Text = value.Length > 0 ? value : "Not added", Style = Ui.Style(value.Length > 0 ? "Strong" : "Small") },
                Ui.Tag(verified ? "Active" : "Part paid", verified ? "Verified" : value.Length > 0 ? "Not verified" : "Not added"));
            var mobile = new TextBlock { Text = me.Mobile.Length > 0 ? me.Mobile : "Not added", Style = Ui.Style(me.Mobile.Length > 0 ? "Strong" : "Small") };
            var block = Ui.TitleBlock([(1, Labelled("Email", State(me.Email, me.EmailVerified))), (1, Labelled("Mobile (contact)", mobile))]);
            block.Margin = new Thickness(0, 0, 0, 12);
            body.Children.Add(block);
            if (!me.Verified)
                body.Children.Add(SecurityFlows.Lead("Add and verify your email to use email-code password recovery. Mobile is optional contact information."));
            var contacts = Ui.IconButton(me.Verified ? Glyph.Edit : Glyph.Add, me.Verified ? "Change contact details" : "Add email", me.Verified ? "Secondary" : "Primary", () => SecurityFlows.ChangeContacts(home, me, Draw));
            var reset = Ui.IconButton(Glyph.Person, "Reset password with codes", "Secondary", () => SecurityFlows.ResetOwnPassword(home));
            reset.IsEnabled = me.Verified;
            reset.ToolTip = me.Verified ? "An email code, then a new password" : "Add and verify your email first";
            body.Children.Add(Ui.Row(10, contacts, reset));

            if (!home.Session.Role.Allows(Permission.Administer)) return;
            body.Children.Add(Heading("Account recovery requests"));
            body.Children.Add(new RecoveryRequestsView(home));
            body.Children.Add(Heading("Email verification"));
            body.Children.Add(new ManagedEmailStatusView());
        }
        (body.Width, body.HorizontalAlignment) = (760, HorizontalAlignment.Left);
        Content = body;
        Draw();
    }

    internal static TextBlock Heading(string text) => new() { Text = text, Style = Ui.Style("Heading"), Margin = new Thickness(0, 22, 0, 10) };

    private static FrameworkElement Labelled(string label, FrameworkElement value) => Ui.Stack(new TextBlock { Text = label, Style = Ui.Style("Small"), Margin = new Thickness(0, 0, 0, 3) }, value);
}

/// <summary>Requests from people who lost access to their email. Only administrators see them; approving needs a recorded identity check.</summary>
public sealed class RecoveryRequestsView : UserControl
{
    public RecoveryRequestsView(HomeView home)
    {
        var message = new Message();
        Table<RecoveryRequest> table = null!;
        void Load()
        {
            try { table.Show(SecurityFlows.Service.RecoveryRequests(home.Session)); }
            catch (BillingException problem) { message.Error(problem.Message); }
        }
        void Review(RecoveryRequest x)
        {
            message.Clear();
            var facts = Ui.TitleBlock(
                [(1, Ui.Fact("Login", x.AccountFound ? x.Username : $"{x.Username} (no such login)")), (1, Ui.Fact("Name given", x.FullName))],
                [(1, Ui.Fact("New email", x.NewEmail)), (1, Ui.Fact("New mobile", x.NewMobile))],
                [(1, Ui.Fact("What they said", x.Reason, "Body"))]);
            facts.Margin = new Thickness(0, 0, 0, 14);
            if (x.Status != "Open")
            {
                Dialog.Show($"Request {x.Id}", "Close", [facts, Ui.Text($"{x.Status} by {x.ReviewedBy} on {(x.ReviewedAt is { } at ? at.ToLocalTime().ToString("dd-MM-yyyy HH:mm") : "")}. {x.IdentityCheck} {x.ReviewNote}".Trim())], () => () => { }, 520);
                return;
            }
            var check = new TextField { Label = "How you confirmed who this is (recorded)", Multiline = true, MaxLength = 300 };
            var note = new TextField { Label = "Note, if any", MaxLength = 200 };
            var sure = new CheckBox { Content = "I have confirmed this person's identity myself, outside this program", Margin = new Thickness(0, 4, 0, 12) };
            var warning = SecurityFlows.Lead("Approving replaces the login's email and mobile contact. The person then signs in and verifies the new email with a code. If they have also forgotten their password, set a new one for them under Users. Their earlier verified email is told.");
            if (!x.AccountFound) { Dialog.Show($"Request {x.Id}", "Close", [facts, Ui.Text("There is no login with this username. Reject the request.")], () => () => { }, 520); }
            else if (Dialog.Show($"Approve request {x.Id}?", "Approve and replace contacts", [facts, warning, check, note, sure], () =>
            {
                if (sure.IsChecked != true) throw new BillingException("Tick the box to confirm that you checked who this is.");
                var (how, why) = (check.Text, note.Text);
                return () => SecurityFlows.Service.ApproveRecovery(home.Session, x.Id, how, why);
            }, 560)) { message.Success($"Approved. {x.Username} can sign in after verifying the new email."); }
            Load();
        }
        void Reject(RecoveryRequest x)
        {
            var note = new TextField { Label = "Reason", MaxLength = 200 };
            if (Dialog.Show($"Reject request {x.Id}?", "Reject request", [SecurityFlows.Lead($"{x.FullName} asked to recover {x.Username}. Nothing on the login changes."), note], () =>
            { var why = note.Text; return () => SecurityFlows.Service.RejectRecovery(home.Session, x.Id, why); }, 460))
                message.Success("Request rejected");
            Load();
        }
        table = new Table<RecoveryRequest>("Account recovery requests", Review,
        [
            new("Sent", 130, x => x.SubmittedAt.ToLocalTime().ToString("dd-MM-yyyy HH:mm")), new("Login", 130, x => x.Username, Strong: true), new("Name given", 0, x => x.FullName),
            new("Status", 110, x => x.Status, Build: x => Ui.Tag(x.Status switch { "Open" => "Part paid", "Approved" => "Active", _ => "Draft" }, x.Status)),
        ]);
        table.MaxHeight = 280;
        var review = Ui.Button("Review", "Primary", () => { if (table.Selected is { } x) Review(x); else message.Error("Choose a request from the list first."); });
        var reject = Ui.Button("Reject", "Secondary", () => { if (table.Selected is { Status: "Open" } x) Reject(x); else message.Error("Choose an open request first."); });
        var actions = Ui.Row(10, review, reject);
        actions.Margin = new Thickness(0, 12, 0, 0);
        Content = Ui.Stack(SecurityFlows.Lead("For people who lost access to their email. Confirm who they are yourself, such as in person with an ID card, before approving. Every decision is recorded with your name."), message, table, actions);
        Load();
    }
}

/// <summary>
/// Email verification is managed by GST Billing: nothing to set up, and no credentials, provider keys or configuration forms are shown.
/// </summary>
public sealed class ManagedEmailStatusView : UserControl
{
    public ManagedEmailStatusView()
    {
        var problem = App.Messenger.WhyNotReady();
        var title = new StackPanel { Orientation = Orientation.Horizontal, Children =
        {
            new TextBlock { Text = "Managed by GST Billing", Style = Ui.Style("Strong"), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center },
            Ui.Tag(problem is null ? "Active" : "Overdue", problem is null ? "Active" : "Not available"),
        } };
        var text = new TextBlock
        {
            Text = problem ?? "Verification emails are automatically delivered. No email configuration is required.",
            Style = Ui.Style("Small"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0),
        };
        var privacy = SecurityFlows.Lead("Only the email address a code goes to is sent to the GST Billing email service. Invoices, customers, items, payments and passwords stay on this computer.");
        privacy.Margin = new Thickness(0, 10, 0, 0);
        Content = Ui.Stack(Ui.TitleBlock([(1, Ui.Stack(title, text))]), privacy);
    }
}
