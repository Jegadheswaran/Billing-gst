// Issues invoices without stopping, printing each number only after the save has succeeded. The test kills this process part way through.
using Billing.Core;
using Billing.Data;

if (args is ["sample", var folder])
{
    Sample.Fill(folder);
    return;
}

var db = new Database(new AppPaths(args[0]));
var session = new Session(1, "probe", "Probe", Role.Administrator);
var customer = new Customers(db).Search(session)[0];
while (true)
{
    var line = new InvoiceLine("Laser cutting", "piece", 3, 125.50m, 18);
    var invoice = new Invoices(db).Issue(session, new InvoiceInput(customer.Id, db.Today, WorkType.JobWork, [line, line, line], Guid.NewGuid().ToString()));
    Console.WriteLine(invoice.Number);
}
