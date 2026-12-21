using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Billing.Core;
using Billing.Data;

namespace Billing.App;

/// <summary>Draws text and shapes in the program's own style.</summary>
public abstract class Drawing : FrameworkElement
{
    /// <summary>Screen readers hear a chart as a picture with its summary, which each chart sets as its name.</summary>
    protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new Picture(this);

    private sealed class Picture(FrameworkElement owner) : System.Windows.Automation.Peers.FrameworkElementAutomationPeer(owner)
    {
        protected override System.Windows.Automation.Peers.AutomationControlType GetAutomationControlTypeCore() => System.Windows.Automation.Peers.AutomationControlType.Image;
        protected override string GetClassNameCore() => "Chart";
    }

    private static readonly Typeface Plain = new("Segoe UI"), Bold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), Lettering = new("Bahnschrift");

    protected FormattedText Text(string text, double size, string brush, bool bold = false, bool lettering = false) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, lettering ? Lettering : bold ? Bold : Plain, size, Ui.Brush(brush), VisualTreeHelper.GetDpi(this).PixelsPerDip);

    protected static Pen Line(string brush, double width = 1)
    {
        var pen = new Pen(Ui.Brush(brush), width);
        pen.Freeze();
        return pen;
    }
}

/// <summary>Billed and received for each month of the financial year. Point at a month for its figures, or open it.</summary>
public sealed class MonthChart : Drawing
{
    private static readonly DependencyProperty GrowthProperty = DependencyProperty.Register("Growth", typeof(double), typeof(MonthChart), new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsRender));
    private const double Left = 46, Bottom = 22, Top = 10;
    private readonly IReadOnlyList<MonthFigures> months;
    private readonly DateOnly today;
    private readonly bool quiet;
    private int current = -1;
    public event Action<DateOnly>? Opened;

    /// <param name="quiet">A small version without the received bars and the scale.</param>
    public MonthChart(IReadOnlyList<MonthFigures> months, bool quiet = false)
    {
        (this.months, this.quiet, today) = (months, quiet, App.Db.Today);
        Focusable = true;
        Cursor = Cursors.Hand;
        FocusVisualStyle = Ui.Style("FocusRing");
        AutomationProperties.SetName(this, "Billed and received by month: " + string.Join("; ", months.Where(x => x.Billed + x.Received > 0).Select(x => $"{x.Month:MMMM yyyy} billed {Money.Show(x.Billed)}, received {Money.Show(x.Received)}")));
        Loaded += (_, _) => Motion.Animate(this, GrowthProperty, 0, 1, 320);
        MouseMove += (_, e) => Point(At(e.GetPosition(this).X));
        MouseLeave += (_, _) => Point(-1);
        LostKeyboardFocus += (_, _) => Point(-1);
        MouseLeftButtonUp += (_, e) => { if (At(e.GetPosition(this).X) is >= 0 and var i) Opened?.Invoke(months[i].Month); };
        KeyDown += (_, e) =>
        {
            if (e.Key is Key.Left or Key.Right) { Point(Math.Clamp(current + (e.Key == Key.Right ? 1 : -1), 0, 11)); e.Handled = true; }
            if (e.Key is Key.Enter && current >= 0) { Opened?.Invoke(months[current].Month); e.Handled = true; }
        };
    }

    private double Start => quiet ? 0 : Left;
    private double Step => (ActualWidth - Start) / 12;
    private int At(double x) => x < Start ? -1 : Math.Min(11, (int)((x - Start) / Step));
    /// <summary>Months that have not come yet have nothing to show.</summary>
    private void Point(int index) { if (index >= 0 && months[index].Month > today) index = -1; if (index != current) { current = index; InvalidateVisual(); } }

    protected override void OnRender(DrawingContext g)
    {
        g.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (ActualWidth < 100 || ActualHeight < 50) return;
        var scale = Scale(months.Max(x => Math.Max(x.Billed, quiet ? 0 : x.Received)));
        var (floor, high, growth) = (ActualHeight - Bottom, ActualHeight - Bottom - Top, (double)GetValue(GrowthProperty));
        if (!quiet)
            for (var i = 1; i <= 4; i++)
            {
                var y = Math.Round(floor - high * i / 4) + 0.5;
                g.DrawLine(Line("LineSoft"), new Point(Left, y), new Point(ActualWidth, y));
                var label = Text(Ui.Short(scale * i / 4), 11.5, "InkSoft");
                g.DrawText(label, new Point(Left - 8 - label.Width, y - label.Height / 2));
            }
        var bar = Math.Min(quiet ? 14 : 16, quiet ? Step * 0.6 : (Step - 10) / 2);
        for (var i = 0; i < 12; i++)
        {
            var middle = Start + Step * (i + 0.5);
            if (i == current) g.DrawRectangle(Ui.Brush("Surface"), null, new Rect(Start + Step * i, 0, Step, floor));
            void Bar(decimal value, string brush, double x)
            {
                var height = (double)(value / scale) * high * growth;
                if (height <= 0) return;
                height = Math.Max(height, 2);
                var cut = Math.Min(5, Math.Min(bar / 2, height));
                var shape = new StreamGeometry();
                using (var pen = shape.Open())
                {
                    pen.BeginFigure(new Point(x, floor), true, true);
                    pen.PolyLineTo([new(x, floor - height), new(x + bar - cut, floor - height), new(x + bar, floor - height + cut), new(x + bar, floor)], false, false);
                }
                g.DrawGeometry(Ui.Brush(brush), null, shape);
            }
            if (quiet) Bar(months[i].Billed, "Royal", middle - bar / 2);
            else
            {
                Bar(months[i].Billed, "Royal", middle - bar - 1);
                Bar(months[i].Received, "GoldDeep", middle + 1);
            }
            var now = months[i].Month.Year == today.Year && months[i].Month.Month == today.Month;
            var name = Text(months[i].Month.ToString(quiet ? "MMMMM" : "MMM", CultureInfo.InvariantCulture)[..(quiet ? 1 : 3)], 11.5, now ? "Ink" : "InkSoft", now);
            g.DrawText(name, new Point(middle - name.Width / 2, floor + 5));
        }
        g.DrawLine(Line("Line"), new Point(Start, Math.Round(floor) + 0.5), new Point(ActualWidth, Math.Round(floor) + 0.5));
        if (current >= 0) Tip(g, months[current], Start + Step * (current + 0.5));
    }

    private void Tip(DrawingContext g, MonthFigures month, double middle)
    {
        FormattedText[] lines = [Text(month.Month.ToString("MMMM yyyy", CultureInfo.InvariantCulture), 12.5, "Gold", true), Text($"Billed  {Money.Rupees(month.Billed)}", 12.5, "Navy"), Text($"Received  {Money.Rupees(month.Received)}", 12.5, "Navy")];
        foreach (var line in lines.Skip(1)) line.SetForegroundBrush(Brushes.White);
        var width = lines.Max(x => x.Width) + 22;
        var x = Math.Clamp(middle - width / 2, 0, Math.Max(0, ActualWidth - width));
        g.DrawRectangle(Ui.Brush("Navy"), null, new Rect(x, 0, width, 62));
        for (var i = 0; i < 3; i++) g.DrawText(lines[i], new Point(x + 11, 5 + i * 17.5));
    }

    /// <summary>A round number above the highest value that divides well by four.</summary>
    internal static decimal Scale(decimal highest)
    {
        if (highest <= 0) return 1000;
        var unit = (decimal)Math.Pow(10, Math.Floor(Math.Log10((double)highest)));
        return new[] { 1m, 1.2m, 1.6m, 2m, 2.4m, 3.2m, 4m, 6m, 8m, 10m }.Select(x => x * unit).First(x => x >= highest);
    }
}

/// <summary>Parts of a whole on one bar, divided by thin gaps.</summary>
public sealed class AgeBar : Drawing
{
    private static readonly DependencyProperty GrowthProperty = DependencyProperty.Register("Growth", typeof(double), typeof(AgeBar), new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsRender));
    private readonly Ageing ageing;

    public AgeBar(Ageing ageing)
    {
        (this.ageing, Height) = (ageing, 14);
        AutomationProperties.SetName(this, "Money due by age");
        Loaded += (_, _) => Motion.Animate(this, GrowthProperty, 0, 1, 320);
    }

    protected override void OnRender(DrawingContext g)
    {
        g.DrawRectangle(Ui.Brush("Ground"), null, new Rect(RenderSize));
        if (ageing.Total <= 0) return;
        var (x, full) = (0d, ActualWidth * (double)GetValue(GrowthProperty));
        for (var i = 0; i < 4; i++)
        {
            var width = (double)(ageing.Amounts[i] / ageing.Total) * full;
            if (width <= 0) continue;
            g.DrawRectangle(Ui.Brush("Age" + i), null, new Rect(x, 0, Math.Max(2, width - 2), ActualHeight));
            x += width;
        }
    }
}

/// <summary>The blank for one line of a bill, drawn to scale with its dimensions, as on a cutting drawing.</summary>
public sealed class SheetDrawing : Drawing
{
    private static readonly DependencyProperty TraceProperty = DependencyProperty.Register("Trace", typeof(double), typeof(SheetDrawing), new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsRender));
    private (decimal Length, decimal Width, decimal? Thickness, string Material)? size;

    public SheetDrawing() => (MinHeight, ClipToBounds) = (124, true);

    public void Show(decimal? length, decimal? width, decimal? thickness, string material)
    {
        (decimal, decimal, decimal?, string)? next = length > 0 && width > 0 ? (length.Value, width.Value, thickness, material) : null;
        if (Equals(next, size)) return;
        var redraw = next is null || size is null || next.Value.Item1 != size.Value.Length || next.Value.Item2 != size.Value.Width;
        size = next;
        InvalidateVisual();
        if (redraw && next is not null) Motion.Animate(this, TraceProperty, 0, 1, 420); // the outline is cut once around
    }

    protected override void OnRender(DrawingContext g)
    {
        g.DrawRectangle(Brushes.White, Line("LineMid"), new Rect(0.5, 0.5, Math.Max(0, ActualWidth - 1), Math.Max(0, ActualHeight - 1)));
        if (size is not { } sheet)
        {
            var hint = Text("Enter length and width to draw the sheet", 12.5, "InkSoft");
            hint.MaxTextWidth = Math.Max(40, ActualWidth - 24);
            g.DrawText(hint, new Point(12, (ActualHeight - hint.Height) / 2));
            return;
        }
        var note = string.Join(", ", new[] { sheet.Thickness > 0 ? $"{Money.Plain(sheet.Thickness.Value)} mm" : "", sheet.Material.Trim() }.Where(x => x.Length > 0));
        var (longest, shortest) = (Math.Max(sheet.Length, sheet.Width), Math.Min(sheet.Length, sheet.Width));
        var (room, tall) = (ActualWidth - 84, ActualHeight - 50);
        if (room < 20 || tall < 20) return;
        var ratio = Math.Min(room / (double)longest, tall / (double)shortest);
        var (w, h) = (Math.Max(4, (double)longest * ratio), Math.Max(4, (double)shortest * ratio));
        var box = new Rect(Math.Round(54 + (room - w) / 2), Math.Round(12 + (tall - h) / 2), Math.Round(w), Math.Round(h));
        g.DrawRectangle(Ui.Brush("Wash"), null, box);

        // The outline appears the way the laser travels.
        var trace = (double)GetValue(TraceProperty) * 2 * (box.Width + box.Height);
        Point[] corners = [box.TopLeft, box.TopRight, box.BottomRight, box.BottomLeft, box.TopLeft];
        for (var i = 0; i < 4 && trace > 0; i++)
        {
            var side = corners[i + 1] - corners[i];
            var part = Math.Min(1, trace / side.Length);
            var end = corners[i] + side * part;
            g.DrawLine(Line("Royal", 1.6), corners[i], end);
            if (part < 1) g.DrawEllipse(Ui.Brush("Gold"), null, end, 3, 3);
            trace -= side.Length;
        }

        var pen = Line("Line");
        var below = box.Bottom + 11.5;
        g.DrawLine(pen, new Point(box.Left + 0.5, box.Bottom + 4), new Point(box.Left + 0.5, below + 4));
        g.DrawLine(pen, new Point(box.Right - 0.5, box.Bottom + 4), new Point(box.Right - 0.5, below + 4));
        Dimension(g, new Point(box.Left, below), new Point(box.Right, below), Money.Plain(longest), false);
        var beside = box.Left - 11.5;
        g.DrawLine(pen, new Point(box.Left - 4, box.Top + 0.5), new Point(beside - 4, box.Top + 0.5));
        g.DrawLine(pen, new Point(box.Left - 4, box.Bottom - 0.5), new Point(beside - 4, box.Bottom - 0.5));
        Dimension(g, new Point(beside, box.Top), new Point(beside, box.Bottom), Money.Plain(shortest), true);
        if (note.Length == 0) return;
        var words = Text(note, 12.5, "Ink", lettering: true);
        if (words.Width < box.Width - 10 && words.Height < box.Height - 2) g.DrawText(words, new Point(box.Left + (box.Width - words.Width) / 2, box.Top + (box.Height - words.Height) / 2));
        else g.DrawText(words, new Point(ActualWidth - words.Width - 8, ActualHeight - words.Height - 4));
    }

    private void Dimension(DrawingContext g, Point from, Point to, string text, bool upright)
    {
        var pen = Line("Line");
        g.DrawLine(pen, from, to);
        void Arrow(Point tip, double direction)
        {
            var arrow = new StreamGeometry();
            using (var a = arrow.Open())
            {
                a.BeginFigure(tip, true, true);
                a.PolyLineTo(upright ? [new(tip.X - 2.5, tip.Y + 7 * direction), new(tip.X + 2.5, tip.Y + 7 * direction)] : [new(tip.X + 7 * direction, tip.Y - 2.5), new(tip.X + 7 * direction, tip.Y + 2.5)], false, false);
            }
            g.DrawGeometry(Ui.Brush("Line"), null, arrow);
        }
        Arrow(from, 1);
        Arrow(to, -1);
        var label = Text(text, 12.5, "Ink", lettering: true);
        if (upright) g.DrawText(label, new Point(from.X - label.Width - 5, (from.Y + to.Y - label.Height) / 2));
        else
        {
            var x = (from.X + to.X - label.Width) / 2;
            g.DrawRectangle(Brushes.White, null, new Rect(x - 4, from.Y - 1, label.Width + 8, 3));
            g.DrawText(label, new Point(x, from.Y - label.Height / 2));
        }
    }
}
