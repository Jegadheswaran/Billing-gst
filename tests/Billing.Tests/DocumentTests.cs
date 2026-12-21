using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Xps.Packaging;
using Billing.Core;
using Billing.Data;
using Billing.Documents;
using PdfSharp.Pdf.IO;

namespace Billing.Tests;

public sealed class DocumentTests : IDisposable
{
    private readonly Workspace w = new();
    public void Dispose() => w.Dispose();

    private static void OnScreenThread(Action work)
    {
        Exception? problem = null;
        var thread = new Thread(() => { try { work(); } catch (Exception e) { problem = e; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (problem is not null) throw new InvalidOperationException(problem.ToString());
    }

    /// <summary>Set SKB_SAMPLES to a folder to keep the files for looking at.</summary>
    private static void Keep(string name, InvoiceDocument document)
    {
        if (Environment.GetEnvironmentVariable("SKB_SAMPLES") is not { Length: > 0 } folder) return;
        using (var file = File.Create(Path.Combine(folder, name + ".pdf"))) document.SavePdf(file);
        for (var i = 0; i < document.PageCount; i++)
        {
            var bitmap = new RenderTargetBitmap((int)(InvoiceDocument.Size.Width * 1.5), (int)(InvoiceDocument.Size.Height * 1.5), 144, 144, PixelFormats.Pbgra32);
            bitmap.Render(document.Visual(i));
            var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } };
            using var picture = File.Create(Path.Combine(folder, $"{name}-{i + 1}.png"));
            encoder.Save(picture);
        }
    }

    private Invoice Sample(int lines, bool otherState = false)
    {
        new CompanyStore(w.Db).Save(w.Admin, new Company("Example Traders", "Quality work, on time", "12, Example Street, Industrial Estate,\nCoimbatore - 641 001", "33",
            "90000 00000, 90000 00001, 90000 00002", "accounts@example.com", "33ABCDE1234F1Z7", "Sample Bank, Coimbatore", "000000000000", "TEST0000000",
            "Goods once sold are not taken back.\nInterest is charged on late payment."));
        var customer = new Customers(w.Db).Save(w.Admin, otherState
            ? new Customer("கோவை என்ஜினியரிங் (Kovai Engineering)", Address: "12, Palakkad Main Road, Kanjikode", StateCode: "32")
            : new Customer("Sample Textile Machinery Private Limited", Phone: "98765 43210", Address: "4/118, Avinashi Road, Coimbatore - 641 018"));
        InvoiceLine[] kinds =
        [
            new("CNC laser cutting", "metre", 48.5m, 22, 18, 0, "998873", PartNumber: "SK-204", Material: "Mild steel", Thickness: 3, Length: 2500, Width: 1250),
            new("CNC sheet metal bending, 90 degree, both sides with full length return flange", "piece", 120, 14.5m, 18, 5, "998873"),
            new("Powder coating, RAL 7035", "sq ft", 336.375m, 18, 18, 0, "998873", Material: "Stainless steel 304", Length: 1000, Width: 500),
            new("Mounting bracket", "kg", 42.75m, 96.4m, 5, 0, "7326"),
        ];
        return w.Invoices.Issue(w.Admin, new InvoiceInput(customer.Id, w.Db.Today, WorkType.JobWork, [.. Enumerable.Range(0, lines).Select(i => kinds[i % 4])], Guid.NewGuid().ToString(),
            DueDate: w.Db.Today.AddDays(30), DiscountValue: 2, PoNumber: "PO/2026/118", ChallanNumber: "DC-77", VehicleNumber: "TN 39 AB 1234", Notes: "Deliver to the rear gate."));
    }

    [Theory]
    [InlineData(4, false)]
    [InlineData(40, true)]
    public void An_invoice_becomes_an_A4_pdf_and_a_printable_document(int lines, bool otherState) => OnScreenThread(() =>
    {
        var invoice = Sample(lines, otherState);
        var document = new InvoiceDocument(invoice);
        Keep($"invoice-{lines}", document);
        if (lines == 4) Assert.Equal(1, document.PageCount); else Assert.True(document.PageCount > 1);

        using var memory = new MemoryStream();
        document.SavePdf(memory);
        memory.Position = 0;
        using var pdf = PdfReader.Open(memory, PdfDocumentOpenMode.Import);
        Assert.Equal(document.PageCount, pdf.PageCount);
        Assert.Equal((595, 842), ((int)pdf.Pages[0].Width.Point, (int)Math.Round(pdf.Pages[0].Height.Point)));

        // The route a printer uses, written to a file.
        var file = Path.Combine(w.Root, "print.xps");
        using (var xps = new XpsDocument(file, FileAccess.ReadWrite))
            XpsDocument.CreateXpsDocumentWriter(xps).Write(InvoiceDocument.Print([document, new InvoiceDocument(invoice, "Duplicate")]));
        using (var xps = new XpsDocument(file, FileAccess.Read))
            Assert.Equal(document.PageCount * 2, xps.GetFixedDocumentSequence().DocumentPaginator.PageCount);
    });

    [Fact]
    public void A_cancelled_invoice_and_a_draft_can_be_shown() => OnScreenThread(() =>
    {
        var invoice = Sample(2);
        Keep("cancelled", new InvoiceDocument(w.Invoices.Cancel(w.Admin, invoice.Id, "Wrong customer")));
        Assert.Equal(1, new InvoiceDocument(w.Invoices.SaveDraft(w.Admin, w.Input())).PageCount);
    });
}
