using System.Windows;
using System.Windows.Controls;
using Billing.Core;
using Billing.Data;

namespace Billing.App;

public partial class CompanyView : UserControl
{
    private readonly Session session;
    private readonly CompanyStore store = new(App.Db);

    public CompanyView(Session session)
    {
        this.session = session;
        InitializeComponent();
        Form.Children.Clear();
        Form.HorizontalAlignment = HorizontalAlignment.Stretch;
        Form.Children.Add(new Zones(1064, (2.13, Details), (1, Numbers)));
        var x = store.Get();
        (CompanyName.Text, Tagline.Text, Address.Text, State.Code, Gstin.Text, Phone.Text, Email.Text) = (x.Name, x.Tagline, x.Address, x.StateCode, x.Gstin, x.Phone, x.Email);
        (BankName.Text, BankAccount.Text, BankIfsc.Text, Terms.Text) = (x.BankName, x.BankAccount, x.BankIfsc, x.Terms);
        var (format, next) = store.Numbering();
        (Prefix.Text, Next.Text, IncludeYear.IsChecked) = (format.Prefix, next.ToString(), format.IncludeYear);
        Prefix.Box.TextChanged += PreviewNumber;
        Next.Box.TextChanged += PreviewNumber;
        PreviewNumber(this, new RoutedEventArgs());
    }

    private async void SaveCompany(object sender, RoutedEventArgs e)
    {
        var company = new Company(CompanyName.Text, Tagline.Text, Address.Text, State.Code, Phone.Text, Email.Text, Gstin.Text, BankName.Text, BankAccount.Text, BankIfsc.Text, Terms.Text);
        await Ui.Run(Form, CompanyMessage, () => store.Save(session, company), () => CompanyMessage.Success("Company details saved"));
    }

    private NumberFormat Format => new(Prefix.Text.Trim().Trim('/', '-').ToUpperInvariant(), IncludeYear.IsChecked == true);

    private void PreviewNumber(object sender, RoutedEventArgs e)
    {
        try { NumberPreview.Text = long.TryParse(Next.Text, out var next) && next > 0 ? $"The next invoice will be {Format.Format(App.Db.Today, next)}" : "Enter the next number, for example 1."; }
        catch (BillingException problem) { NumberPreview.Text = problem.Message; }
    }

    private async void SaveNumbering(object sender, RoutedEventArgs e)
    {
        if (!long.TryParse(Next.Text, out var next))
        {
            NumberMessage.Error("Enter the next number, for example 1.");
            Next.FocusBox();
            return;
        }
        var format = Format;
        await Ui.Run(Form, NumberMessage, () => store.SetNumbering(session, format, next), () => NumberMessage.Success("Numbering saved"));
    }
}
