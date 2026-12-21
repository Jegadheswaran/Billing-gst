using Billing.Core;
using Billing.Data;

/// <summary>Invented customers and bills for looking at the screens. Works only inside tests\.work, never on real records.</summary>
internal static class Sample
{
    public static void Fill(string folder)
    {
        if (!Path.GetFullPath(folder).Contains(Path.Combine("tests", ".work"), StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Sample records are made only inside tests\\.work.");
        var db = new Database(new AppPaths(folder));
        new Users(db).SetUp(new Company("Example Traders", "Quality work, on time", "12, Example Street, Industrial Estate, Coimbatore - 641 001", "33", "90000 00000", "", "33ABCDE1234F1Z7",
            "Sample Bank, Coimbatore", "000111222333", "SAMP0000001", "Goods once sold will not be taken back."), "owner", "Sample Admin", "test steel 42");
        var admin = new Session(1, "owner", "Sample Admin", Role.Administrator);
        var (customers, catalogue, invoices, random, today) = (new Customers(db), new Catalogue(db), new Invoices(db), new Random(7), db.Today);
        Customer[] people =
        [
            .. new[] { ("Sample Textile Machinery", "Avinashi Road, Coimbatore", "33"), ("Kongu Pump Works (sample)", "Peelamedu, Coimbatore", "33"), ("Sri Murugan Fabricators (sample)", "Trichy Road, Coimbatore", "33"), ("Example Elevators Pvt Ltd", "Guindy, Chennai", "33"),
                ("Malabar Interiors (sample)", "Kakkanad, Kochi", "32"), ("Demo Agro Equipments", "Pollachi Main Road, Udumalpet", "33"), ("Test Electricals and Panels", "SIDCO Estate, Erode", "33"), ("Nandi Signage (sample)", "Peenya, Bengaluru", "29"), ("Trial Kitchens", "Mettupalayam Road, Coimbatore", "33") }
                .Select((x, i) => customers.Save(admin, new Customer(x.Item1, Phone: $"90000 0{i + 1:00}{i + 1:00}", Address: x.Item2, StateCode: x.Item3))),
        ];
        Item[] items =
        [
            .. new[] { ("CNC laser cutting, mild steel", "metre", 18m, "998873"), ("CNC laser cutting, stainless steel", "metre", 32m, "998873"), ("CNC bending", "piece", 12m, "998873"), ("Sheet metal cutting", "kg", 14m, "998873"),
                ("Laser welding", "hour", 850m, "998873"), ("Powder coating", "sq ft", 22m, "998873"), ("Control panel box, bent and coated", "piece", 2450m, "8538"), ("Mild steel sheet, cut to size", "kg", 78m, "7208") }
                .Select(x => catalogue.Save(admin, new Item(x.Item1, x.Item4.StartsWith('9') ? ItemKind.Service : ItemKind.Goods, x.Item2, x.Item3, 18, x.Item4))),
        ];
        var day = FinancialYear.Of(today).Start.AddDays(3);
        for (var n = 0; day <= today; n++, day = day.AddDays(random.Next(1, 5)))
        {
            var customer = people[(int)(people.Length * Math.Pow(random.NextDouble(), 1.7))];
            var lines = Enumerable.Range(0, random.Next(1, 4)).Select(_ =>
            {
                var item = items[random.Next(items.Length)];
                var quantity = item.Unit switch { "metre" => random.Next(80, 900), "piece" => item.Rate > 1000 ? random.Next(2, 24) : random.Next(100, 1500), "hour" => random.Next(4, 30), "sq ft" => random.Next(150, 1400), _ => random.Next(120, 900) };
                var sheet = item.Unit is "kg";
                return new InvoiceLine(item.Name, item.Unit, quantity, item.Rate, item.GstRate, 0, item.HsnSac, item.Id, random.Next(3) == 0 ? $"ABC-{random.Next(100, 999)}" : "", sheet ? "Mild steel" : "", sheet ? 3 : null, sheet ? 2500 : null, sheet ? 1250 : null);
            }).ToList();
            var goods = lines.Any(x => x.HsnSac[0] != '9');
            var made = invoices.Issue(admin, new InvoiceInput(customer.Id, day, goods ? WorkType.Supply : WorkType.JobWork, lines, $"sample-{n}", DueDate: day.AddDays(30), PoNumber: random.Next(2) == 0 ? $"PO/{random.Next(1000, 9999)}" : ""));
            var paidOn = day.AddDays(random.Next(0, 45));
            if (paidOn > today || random.Next(6) == 0) continue;
            var amount = random.Next(7) == 0 ? Math.Round(made.Totals.GrandTotal / 2) : made.Totals.GrandTotal;
            invoices.RecordPayment(admin, made.Id, paidOn, amount, (PaymentMethod)random.Next(5), "", $"sample-pay-{n}");
        }
        invoices.SaveDraft(admin, new InvoiceInput(people[0].Id, today, WorkType.JobWork, [new InvoiceLine("CNC laser cutting, mild steel", "metre", 240, 18, 18, 0, "998873", items[0].Id)], "sample-draft"));
    }
}
