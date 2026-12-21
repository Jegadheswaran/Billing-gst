using System.Windows;
using System.Windows.Controls;
using Billing.Core;
using Billing.Data;

namespace Billing.App;

/// <summary>Forms for customers and items, used by their own pages and while making an invoice.</summary>
public static class RecordForms
{
    /// <returns>The saved customer, or null when the form was closed.</returns>
    public static Customer? Customer(Session session, Customer? existing, string name = "")
    {
        var x = existing ?? new Customer(name);
        var (title, phone, gstin, email) = (new TextField { Label = "Customer name", Text = x.Name, MaxLength = 160 }, new TextField { Label = "Phone", Text = x.Phone, MaxLength = 20 },
            new TextField { Label = "GSTIN, if registered", Text = x.Gstin, MaxLength = 15 }, new TextField { Label = "Email", Text = x.Email, MaxLength = 120 });
        var hint = new TextBlock { Style = Ui.Style("Small"), TextWrapping = TextWrapping.Wrap, Foreground = Ui.Brush("ErrorInk"), Margin = new Thickness(0, -8, 0, 12), Visibility = Visibility.Collapsed };
        var address = new TextField { Label = "Address", Text = x.Address, Multiline = true, MaxLength = 400 };
        var state = new StateField { Code = x.StateCode };
        var notes = new TextField { Label = "Private notes, not printed", Text = x.Notes, MaxLength = 400 };
        var active = new CheckBox { Content = "Active", IsChecked = x.Active, Margin = new Thickness(0, 0, 0, 16), Visibility = existing is null ? Visibility.Collapsed : Visibility.Visible };
        // The first two digits of a GSTIN are the state.
        gstin.Box.TextChanged += (_, _) =>
        {
            var (typed, problem) = (Gst.NormaliseGstin(gstin.Text), Gst.CheckGstin(gstin.Text));
            if (typed.Length > 0 && problem is null) state.Code = typed[..2];
            (hint.Text, hint.Visibility) = (problem ?? "", typed.Length >= 15 && problem is not null ? Visibility.Visible : Visibility.Collapsed);
        };
        Customer? saved = null;
        return Dialog.Show(existing is null ? "Add customer" : "Edit customer", "Save customer",
            [title, address, Ui.Columns(16, (1, gstin), (1, state)), hint, Ui.Columns(16, (1, phone), (1, email)), notes, active], () =>
            {
                var customer = new Customer(title.Text, gstin.Text, phone.Text, email.Text, address.Text, state.Code, notes.Text, active.IsChecked == true, x.Id);
                return () => saved = new Customers(App.Db).Save(session, customer);
            }, 560) ? saved : null;
    }

    /// <summary>Name, description and price first. The GST details below have sensible starting values.</summary>
    /// <returns>The saved item, or null when the form was closed.</returns>
    public static Item? Item(Session session, Item? existing, string name = "")
    {
        var x = existing;
        var title = new TextField { Label = "Item name", Text = x?.Name ?? name, MaxLength = 160 };
        var about = new TextField { Label = "Description, if any. Printed below the name.", Text = x?.Notes ?? "", MaxLength = 300, Multiline = true };
        about.Box.Height = 54;
        var price = new TextField { Label = "Price (₹)", Text = x is null ? "" : Money.Plain(x.Rate), MaxLength = 14 };
        (price.Box.FontSize, price.Box.Height) = (16, 40);
        var units = Units(session);
        var unit = new SuggestBox("Charged by", text => units.Where(u => text.Length == 0 || units.Contains(text) || u.Contains(text, StringComparison.OrdinalIgnoreCase)).Select(u => ((object)u, u, Describe(u))), dropdown: true) { Text = x?.Unit ?? "piece" };
        var (gst, hsn) = (new TextField { Label = "GST %", Text = x is null ? "18" : Money.Plain(x.GstRate), MaxLength = 6 }, new TextField { Label = "HSN or SAC", Text = x?.HsnSac ?? "", MaxLength = 8 });
        var kind = new ChoiceField("Type", (ItemKind.Service, "Service or job work"), (ItemKind.Goods, "Goods supplied")) { Value = x?.Kind ?? ItemKind.Service };
        var active = new CheckBox { Content = "Active, offered when billing", IsChecked = x?.Active ?? true, Margin = new Thickness(0, 0, 0, 16), Visibility = x is null ? Visibility.Collapsed : Visibility.Visible };
        var tax = Ui.Stack(new TextBlock { Text = "For the GST invoice", Style = Ui.Style("Strong"), Margin = new Thickness(0, 4, 0, 8) },
            Ui.Columns(14, (1.2, unit), (0.8, gst), (1, hsn)), kind);
        var rule = new Border { Height = 1, Background = Ui.Brush("LineSoft"), Margin = new Thickness(0, 2, 0, 8) };
        var note = Ui.Text(x is null ? "The price is offered on each new bill, and can be changed there for that bill alone." : "A new price applies to new bills. Saved invoices keep the price they were made with.", "Small", 12);
        note.TextWrapping = TextWrapping.Wrap;
        Item? saved = null;
        return Dialog.Show(x is null ? "Add item" : "Edit item", "Save item", [title, about, price, note, rule, tax, active], () =>
        {
            var item = new Item(title.Text, (ItemKind)kind.Value!, unit.Text, Ui.Number(price.Text, "Price"), Ui.Number(gst.Text, "GST %"), hsn.Text, x?.CategoryId, about.Text.ReplaceLineEndings(" ").Trim(), active.IsChecked == true, x?.Id ?? 0);
            return () => saved = new Catalogue(App.Db).Save(session, item);
        }, 520) ? saved : null;
    }

    /// <returns>True when a payment was saved.</returns>
    public static bool Payment(Session session, long id)
    {
        var store = new Invoices(App.Db);
        var invoice = store.Get(session, id);
        var token = Guid.NewGuid().ToString();
        var amount = new TextField { Label = "Amount received (₹)", Text = Money.Plain(invoice.Balance), MaxLength = 14 };
        var on = new DateField("Date received", App.Db.Today);
        var method = new ChoiceField("Paid by", [.. Enum.GetValues<PaymentMethod>().Select(x => ((object?)x, Reports.Show(x)))]);
        var reference = new TextField { Label = "Reference, such as UPI or cheque number", MaxLength = 80 };
        var block = Ui.TitleBlock([(1.6, Ui.Fact("Customer", invoice.Customer.Name)), (1, Ui.Fact("Invoice total", Money.Show(invoice.Totals.GrandTotal))), (1, Ui.Fact("Balance due", Money.Show(invoice.Balance)))]);
        block.Margin = new Thickness(0, 0, 0, 16);
        return Dialog.Show($"Payment for {invoice.Number}", "Save payment", [block, amount, Ui.Columns(16, (1, on), (1, method)), reference], () =>
        {
            var (paid, day, way, note) = (Ui.Number(amount.Text, "Amount received"), on.Required, (PaymentMethod)method.Value!, reference.Text);
            return () => store.RecordPayment(session, id, day, paid, way, note, token);
        });
    }

    /// <summary>The usual ways of charging, then any the user has added.</summary>
    public static List<string> Units(Session session) =>
        [.. SheetMetal.Units.Concat(new Catalogue(App.Db).Search(session, includeInactive: true, limit: 2000).Select(x => x.Unit)).Distinct(StringComparer.OrdinalIgnoreCase)];

    private static string Describe(string unit) => unit switch
    {
        "piece" => "For each part", "kg" => "By weight, worked out from the sheet size if you like", "sq ft" => "By area, worked out from the size if you like",
        "metre" => "By cutting or welding length", "hour" => "By machine or labour time", "lump sum" => "One price for the whole job", _ => "Added by you",
    };
}

/// <summary>Company details, logins and backups.</summary>
public sealed class SettingsPage : UserControl
{
    /// <param name="security">Opens on Security and account.</param>
    public SettingsPage(HomeView home, MainWindow window, bool security = false)
    {
        var body = new ContentControl { Focusable = false };
        RadioButton Tab(string name, Func<UIElement> content)
        {
            var tab = new RadioButton { Content = name, Style = Ui.Style("SubTab"), GroupName = "Settings" };
            tab.Checked += (_, _) => body.Content = content();
            return tab;
        }
        var company = Tab("Company", () => new CompanyView(home.Session));
        var account = Tab("Security and account", () => new SecurityView(home));
        var tabs = Ui.Row(0, company, Tab("Users", () => new UsersView(home.Session)), account, Tab("Backups", () =>
        {
            var list = new BackupList();
            list.Made += home.ShowBackup;
            list.Open(home.Session, window.ShowLogin);
            var panel = Ui.Stack(Ui.Text($"A backup is made every day, in {App.Db.Paths.Backups}. Copy one to a USB drive from time to time, in case this disk fails.", below: 18), list);
            (panel.Width, panel.HorizontalAlignment) = (700, HorizontalAlignment.Left);
            return panel;
        }));
        var layout = new DockPanel();
        tabs.Margin = new Thickness(0, 0, 0, 12);
        DockPanel.SetDock(tabs, Dock.Top);
        layout.Children.Add(tabs);
        body.Margin = new Thickness(24, 20, 24, 20);
        layout.Children.Add(Ui.Sheet(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Content = body }));
        Content = Ui.Page("Settings", null, layout);
        (security ? account : company).IsChecked = true;
    }
}

public sealed class UsersView : UserControl
{
    public static string Access(Role role) => role switch { Role.Administrator => "Admin", Role.Billing => "User", _ => "View only" };

    /// <summary>Asked every time a login is made or changed: admin or user.</summary>
    private static Segments AccessChoice(Role current) => new("Access", (Role.Administrator, "Admin"), (Role.Billing, "User")) { Value = current == Role.Administrator ? Role.Administrator : Role.Billing };

    public UsersView(Session session)
    {
        var users = new Users(App.Db, App.Messenger);
        var message = new Message();
        Table<UserRecord> table = null!;
        void Load() => table.Show(users.List(session));
        void With(Action<UserRecord> act) { message.Clear(); if (table.Selected is { } x) act(x); else message.Error("Choose a person from the list first."); }
        void NewPassword(UserRecord user)
        {
            if (user.Id == session.UserId) { message.Error("To change your own password, click your name at the top of the window."); return; }
            var password = new PasswordField { Label = "New password, at least 8 characters" };
            if (Dialog.Show($"New password for {user.DisplayName}", "Set password", [password], () => { var chosen = password.Password; return () => users.SetPassword(session, user.Id, null, chosen); }, 440))
                message.Success($"{user.DisplayName} has a new password");
        }
        static string Reach(UserRecord x) => x.ContactsVerified ? "Verified" : x.AwaitingVerification ? "Waiting" : "Not added";
        table = new Table<UserRecord>("People who can sign in", NewPassword, [new("Name", 0, x => x.DisplayName, Strong: true), new("Username", 150, x => x.Username), new("Access", 100, x => Access(x.Role)),
            new("Email and mobile", 140, Reach, Build: x => Ui.Tag(x.ContactsVerified ? "Active" : "Part paid", Reach(x))), new("Sign-in", 90, x => x.Active ? "On" : "Off", Build: x => Ui.Tag(x.Active ? "Active" : "Off"))]);
        table.MaxHeight = 420;
        var add = Ui.Button("Add person", "Primary", () =>
        {
            var (name, username, password) = (new TextField { Label = "Name", MaxLength = 60 }, new TextField { Label = "Username", MaxLength = 40 }, new PasswordField { Label = "Password, at least 8 characters" });
            var (email, mobile) = (new TextField { Label = "Email", MaxLength = 254 }, new TextField { Label = "Mobile number (India)", MaxLength = 20 });
            var access = AccessChoice(Role.Billing);
            var note = Ui.Text("The login works after a code to this email and a code to this mobile are both verified.", "Small", below: 12);
            note.TextWrapping = TextWrapping.Wrap;
            long id = 0;
            if (!Dialog.Show("Add person", "Add person", [name, username, password, email, mobile, access, note], () =>
                {
                    if (email.Text.Trim().Length == 0 || mobile.Text.Trim().Length == 0) throw new BillingException("Enter the email and the mobile number. Both are verified with codes.");
                    var user = new NewUser(username.Text, name.Text, (Role)access.Value!, password.Password, email.Text, mobile.Text);
                    return () => id = users.Add(session, user);
                }, 460)) return;
            Load();
            var shown = name.Text.Trim().Length > 0 ? name.Text.Trim() : username.Text.Trim();
            message.Success(SecurityFlows.VerifyNewLogin(session, id, shown) ? $"{shown} is verified and can sign in now" : $"{shown} is added. They verify their email and mobile when they first sign in.");
            Load();
        });
        var toggle = Ui.Button("Turn sign-in on or off", "Secondary", () => With(x =>
        {
            if (x.Id == session.UserId) { message.Error("You cannot turn off your own login."); return; }
            try { users.Change(session, x.Id, x.Role, !x.Active); Load(); } catch (BillingException problem) { message.Error(problem.Message); }
        }));
        var change = Ui.Button("Change access", "Secondary", () => With(x =>
        {
            var choice = AccessChoice(x.Role);
            if (Dialog.Show($"Access for {x.DisplayName}", "Save access", [choice], () => { var role = (Role)choice.Value!; return () => users.Change(session, x.Id, role, x.Active); }, 460))
            { message.Success($"{x.DisplayName} is now {(choice.Value is Role.Administrator ? "an admin" : "a user")}"); Load(); }
        }));
        var delete = Ui.Button("Delete", "Secondary", () => With(x =>
        {
            if (x.Id == session.UserId) { message.Error("You cannot delete your own login. Ask another administrator."); return; }
            if (!Dialog.Confirm($"Delete the login of {x.DisplayName} ({x.Username}, {Access(x.Role).ToLowerInvariant()})? They can no longer sign in, and their password, email and mobile are erased. Every invoice and payment they made is kept, and still shows their name. This cannot be undone.",
                "Delete login?", "Delete login", "Cancel")) return;
            try { users.Delete(session, x.Id); message.Success($"{x.DisplayName}'s login is deleted. Their invoices are kept."); Load(); }
            catch (BillingException problem) { message.Error(problem.Message); }
        }));
        delete.Foreground = Ui.Brush("ErrorInk");
        var actions = Ui.Row(10, add, Ui.Button("Set password", "Secondary", () => With(NewPassword)), change, toggle, delete);
        actions.Margin = new Thickness(0, 16, 0, 0);
        var intro = Ui.Text("An admin can use the whole program, including Settings, logins and cancelling invoices. A user makes invoices and records payments, and manages customers and items, but sees no dashboard, reports or Settings. Give each person their own login, so the records show who did what.", below: 16);
        intro.TextWrapping = TextWrapping.Wrap;
        var panel = Ui.Stack(intro, message, table, actions);
        (panel.Width, panel.HorizontalAlignment) = (700, HorizontalAlignment.Left);
        Content = panel;
        Load();
    }
}
