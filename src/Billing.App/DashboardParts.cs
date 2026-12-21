using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Billing.Core;
using Billing.Data;

namespace Billing.App;

/// <summary>Billed and received, or invoices issued, over the chosen period. Point at a bar for its figures, or open its invoices.</summary>
public sealed class TrendChart : Drawing
{
    private static readonly DependencyProperty GrowthProperty = DependencyProperty.Register("Growth", typeof(double), typeof(TrendChart), new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsRender));
    private const double Left = 56, Bottom = 26, Top = 12;
    private static readonly Dictionary<string, Brush> Faded = [];
    private IReadOnlyList<TrendBucket> buckets = [];
    private bool counts;
    private int current = -1;
    private DateOnly today;
    public event Action<TrendBucket>? Opened;

    public TrendChart()
    {
        Focusable = true;
        Cursor = Cursors.Hand;
        FocusVisualStyle = Ui.Style("FocusRing");
        MouseMove += (_, e) => Point(At(e.GetPosition(this).X));
        MouseLeave += (_, _) => Point(-1);
        LostKeyboardFocus += (_, _) => Point(-1);
        MouseLeftButtonUp += (_, e) => { if (At(e.GetPosition(this).X) is >= 0 and var i) Opened?.Invoke(buckets[i]); };
        KeyDown += (_, e) =>
        {
            if (buckets.Count == 0) return;
            var next = e.Key switch { Key.Left => Math.Max(0, current - 1), Key.Right => Math.Min(buckets.Count - 1, current + 1), Key.Home => 0, Key.End => buckets.Count - 1, _ => -2 };
            if (next >= 0) { Point(next); e.Handled = true; }
            if (e.Key == Key.Enter && current >= 0) { Opened?.Invoke(buckets[current]); e.Handled = true; }
        };
    }

    /// <param name="counts">Invoices issued, instead of billed and received.</param>
    public void Show(IReadOnlyList<TrendBucket> buckets, bool counts)
    {
        (this.buckets, this.counts, current, today) = (buckets, counts, -1, App.Db.Today);
        var shown = buckets.Where(x => x.InPeriod && x.Billed + x.Received + x.Issued > 0).Select(Describe).ToList();
        AutomationProperties.SetName(this, (counts ? "Invoices issued. " : "Billed and received. ") + (shown.Count == 0 ? "Nothing in this period." : string.Join("; ", shown)));
        Motion.Animate(this, GrowthProperty, 0, 1, 380);
        InvalidateVisual();
    }

    /// <summary>One day, a run of days, or a whole month, in words.</summary>
    public static string Dates(DateOnly from, DateOnly to)
    {
        var c = CultureInfo.InvariantCulture;
        if (from == to) return from.ToString("ddd, d MMM yyyy", c);
        if (from.Day == 1 && to == from.AddMonths(1).AddDays(-1)) return from.ToString("MMMM yyyy", c);
        return from.Month == to.Month && from.Year == to.Year ? $"{from.Day} to {to.ToString("d MMM yyyy", c)}"
            : from.Year == to.Year ? $"{from.ToString("d MMM", c)} to {to.ToString("d MMM yyyy", c)}" : $"{from.ToString("d MMM yyyy", c)} to {to.ToString("d MMM yyyy", c)}";
    }

    private string Describe(TrendBucket x) => counts ? $"{Dates(x.From, x.To)}: {DashboardPage.Count(x.Issued, "invoice")}"
        : $"{Dates(x.From, x.To)}: billed {Money.Rupees(x.Billed)}, received {Money.Rupees(x.Received)}";

    private double Step => buckets.Count == 0 ? 0 : (ActualWidth - Left) / buckets.Count;
    private int At(double x) => buckets.Count == 0 || x < Left ? -1 : Math.Min(buckets.Count - 1, (int)((x - Left) / Step));
    private void Point(int index) { if (index != current) { current = index; InvalidateVisual(); } }

    private static Brush Fade(string key)
    {
        if (Faded.TryGetValue(key, out var brush)) return brush;
        var faded = ((SolidColorBrush)Ui.Brush(key)).Clone();
        faded.Opacity = 0.35;
        faded.Freeze();
        return Faded[key] = faded;
    }

    /// <summary>A round top for counts that divides by four, such as 4, 8, 20 or 40.</summary>
    private static decimal CountScale(decimal highest)
    {
        if (highest <= 4) return 4;
        var step = Math.Ceiling(highest / 4);
        var unit = (decimal)Math.Pow(10, Math.Floor(Math.Log10((double)step)));
        return new[] { 1m, 2m, 2.5m, 5m, 10m }.Select(x => x * unit).First(x => x >= step && x == Math.Floor(x)) * 4;
    }

    private string Label(TrendBucket x)
    {
        var c = CultureInfo.InvariantCulture;
        var monthly = x.From.Day == 1 && x.To.Day > 27 || x.To.DayNumber - x.From.DayNumber > 7;
        return monthly ? x.From.ToString("MMM", c) : buckets.Count <= 7 ? x.From.ToString("ddd d", c) : x.From.ToString("d MMM", c);
    }

    protected override void OnRender(DrawingContext g)
    {
        g.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (buckets.Count == 0 || ActualWidth < 160 || ActualHeight < 90) return;
        var (floor, high, growth, step) = (ActualHeight - Bottom, ActualHeight - Bottom - Top, (double)GetValue(GrowthProperty), Step);
        var highest = counts ? buckets.Max(x => (decimal)x.Issued) : buckets.Max(x => Math.Max(x.Billed, x.Received));
        var scale = counts ? CountScale(highest) : MonthChart.Scale(highest);

        if (current >= 0) g.DrawRectangle(Ui.Brush("Surface"), null, new Rect(Left + step * current, 0, step, floor));
        for (var i = 0; i <= 4; i++)
        {
            var y = Math.Round(floor - high * i / 4) + 0.5;
            if (i > 0) g.DrawLine(Line("LineSoft"), new Point(Left, y), new Point(ActualWidth, y));
            var value = scale * i / 4;
            var label = Text(counts ? value.ToString("0", CultureInfo.InvariantCulture) : i == 0 ? "0" : "₹" + Ui.Short(value), 11.5, "InkSoft");
            g.DrawText(label, new Point(Left - 10 - label.Width, y - label.Height / 2));
        }

        var width = counts ? Math.Clamp(step * 0.5, 3, 30) : Math.Clamp((step - 6) / 2, 2, 18);
        void Bar(decimal value, string brush, double x, bool faded)
        {
            var height = (double)(value / scale) * high * growth;
            if (height <= 0) return;
            height = Math.Max(height, 2);
            var cut = Math.Min(5, Math.Min(width / 2, height));
            var shape = new StreamGeometry();
            using (var pen = shape.Open())
            {
                pen.BeginFigure(new Point(x, floor), true, true);
                pen.PolyLineTo([new(x, floor - height), new(x + width - cut, floor - height), new(x + width, floor - height + cut), new(x + width, floor)], false, false);
            }
            g.DrawGeometry(faded ? Fade(brush) : Ui.Brush(brush), null, shape);
        }

        var every = Math.Max(1, (int)Math.Ceiling(58 / step));
        for (var i = 0; i < buckets.Count; i++)
        {
            var x = buckets[i];
            var middle = Left + step * (i + 0.5);
            if (counts) Bar(x.Issued, "Royal", middle - width / 2, !x.InPeriod);
            else
            {
                Bar(x.Billed, "Royal", middle - width - 1, !x.InPeriod);
                Bar(x.Received, "GoldDeep", middle + 1, !x.InPeriod);
            }
            if ((buckets.Count - 1 - i) % every != 0) continue;
            var now = x.From <= today && today <= x.To;
            var name = Text(Label(x), 11.5, now ? "Ink" : "InkSoft", now);
            g.DrawText(name, new Point(Math.Clamp(middle - name.Width / 2, Left - 4, ActualWidth - name.Width), floor + 6));
        }
        g.DrawLine(Line("Line"), new Point(Left, Math.Round(floor) + 0.5), new Point(ActualWidth, Math.Round(floor) + 0.5));
        var first = buckets.ToList().FindIndex(x => x.InPeriod);
        if (first > 0)
        {
            var note = Text("Earlier days, for comparison", 11, "InkSoft");
            g.DrawText(note, new Point(Left + 6, 0));
            var edge = Math.Round(Left + step * first) + 0.5;
            g.DrawLine(new Pen(Ui.Brush("LineMid"), 1) { DashStyle = DashStyles.Dash }, new Point(edge, 0), new Point(edge, floor));
        }
        if (current >= 0) Tip(g, buckets[current], Left + step * current, step);
    }

    private void Tip(DrawingContext g, TrendBucket x, double start, double step)
    {
        var rows = new List<(string? Swatch, FormattedText Text)> { (null, Text(Dates(x.From, x.To), 12.5, "Gold", true)) };
        void Row(string? swatch, string words) { var text = Text(words, 12.5, "Navy"); text.SetForegroundBrush(Brushes.White); rows.Add((swatch, text)); }
        if (counts) { Row("Royal", DashboardPage.Count(x.Issued, "invoice")); Row(null, $"Billed {Money.Rupees(x.Billed)}"); }
        else { Row("Royal", $"Billed  {Money.Rupees(x.Billed)}"); Row("GoldDeep", $"Received  {Money.Rupees(x.Received)}"); Row(null, DashboardPage.Count(x.Issued, "invoice")); }
        if (!x.InPeriod) Row(null, "Before the chosen period");
        var width = rows.Max(r => r.Text.Width + (r.Swatch is null ? 0 : 15)) + 24;
        var height = 10 + rows.Count * 18;
        var left = start + step + 8 + width <= ActualWidth ? start + step + 8 : Math.Max(0, start - 8 - width);
        g.DrawRectangle(Ui.Brush("Navy"), null, new Rect(left, Top, width, height));
        for (var i = 0; i < rows.Count; i++)
        {
            var y = Top + 5 + i * 18;
            var indent = 12d;
            if (rows[i].Swatch is { } swatch) { g.DrawRectangle(Ui.Brush(swatch), null, new Rect(left + 12, y + 5, 9, 9)); indent += 15; }
            g.DrawText(rows[i].Text, new Point(left + indent, y));
        }
    }
}

/// <summary>A small trend inside a card: a line for money, bars for counts.</summary>
public sealed class Spark : Drawing
{
    private static readonly DependencyProperty GrowthProperty = DependencyProperty.Register("Growth", typeof(double), typeof(Spark), new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsRender));
    private readonly decimal[] values;
    private readonly bool bars;
    private readonly string brush;

    public Spark(IEnumerable<decimal> values, bool bars, string brush)
    {
        (this.values, this.bars, this.brush, Height) = ([.. values], bars, brush, 32);
        Loaded += (_, _) => Motion.Animate(this, GrowthProperty, 0, 1, 420);
    }

    protected override void OnRender(DrawingContext g)
    {
        var (w, h, growth) = (ActualWidth, ActualHeight, (double)GetValue(GrowthProperty));
        var most = values.Length == 0 ? 0 : values.Max();
        g.DrawLine(Line("LineSoft"), new Point(0, h - 0.5), new Point(w, h - 0.5));
        if (most <= 0 || w < 20) return;
        if (bars)
        {
            var slot = w / values.Length;
            var width = Math.Max(1.5, Math.Min(8, slot * 0.6));
            for (var i = 0; i < values.Length; i++)
            {
                var height = (double)(values[i] / most) * (h - 2) * growth;
                if (height > 0) g.DrawRectangle(Ui.Brush(brush), null, new Rect(slot * (i + 0.5) - width / 2, h - 1 - Math.Max(height, 1.5), width, Math.Max(height, 1.5)));
            }
            return;
        }
        if (values.Length < 2) return;
        var points = values.Select((v, i) => new Point(w * i / (values.Length - 1), h - 2 - (double)(v / most) * (h - 5) * growth)).ToArray();
        var area = new StreamGeometry();
        using (var pen = area.Open())
        {
            pen.BeginFigure(new Point(0, h), true, true);
            pen.PolyLineTo([.. points, new Point(w, h)], false, false);
        }
        var fill = ((SolidColorBrush)Ui.Brush(brush)).Clone();
        fill.Opacity = 0.1;
        g.DrawGeometry(fill, null, area);
        var line = new StreamGeometry();
        using (var pen = line.Open())
        {
            pen.BeginFigure(points[0], false, false);
            pen.PolyLineTo(points[1..], true, true);
        }
        g.DrawGeometry(null, new Pen(Ui.Brush(brush), 1.6) { LineJoin = PenLineJoin.Round }, line);
        g.DrawEllipse(Ui.Brush(brush), null, points[^1], 2.6, 2.6);
    }
}

/// <summary>Parts of a whole on one thin bar, divided by small gaps, growing from the left.</summary>
public sealed class Meter : Grid
{
    public Meter(params (decimal Amount, string Brush)[] parts)
    {
        (Height, Background) = (8, Ui.Brush("Ground"));
        var total = parts.Sum(x => x.Amount);
        var grow = new ScaleTransform();
        var bar = new Grid { RenderTransform = grow };
        foreach (var (amount, brush) in parts.Where(x => x.Amount > 0))
        {
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength((double)amount, GridUnitType.Star) });
            var piece = new Border { Background = Ui.Brush(brush), Margin = new Thickness(0, 0, 2, 0) };
            SetColumn(piece, bar.ColumnDefinitions.Count - 1);
            bar.Children.Add(piece);
        }
        if (total > 0) Children.Add(bar);
        Loaded += (_, _) => Motion.Animate(grow, ScaleTransform.ScaleXProperty, 0, 1, 420);
    }
}

/// <summary>A figure that counts up to its new value, so a change is seen as well as read.</summary>
public sealed class Ticker : TextBlock
{
    private static readonly DependencyProperty ValueProperty = DependencyProperty.Register("Value", typeof(double), typeof(Ticker), new PropertyMetadata(0d, (o, e) => ((Ticker)o).Write((decimal)(double)e.NewValue)));
    private readonly Func<decimal, string> format;

    public Ticker(Func<decimal, string> format) => this.format = format;

    private void Write(decimal value) => Text = format(value);

    public void Set(decimal from, decimal to)
    {
        Write(from);
        Motion.Animate(this, ValueProperty, (double)from, (double)to, 420, () => { BeginAnimation(ValueProperty, null); Write(to); });
    }
}

/// <summary>Panels in columns that become fewer as the space shrinks: four, then two, then one.</summary>
public sealed class Tiles : Grid
{
    private readonly double gap;
    private readonly Func<double, int> columns;
    private readonly double[] weights;
    private int laid = -1;

    public Tiles(double gap, Func<double, int> columns, params (double Weight, FrameworkElement Child)[] cells)
    {
        (this.gap, this.columns, weights) = (gap, columns, [.. cells.Select(x => x.Weight)]);
        foreach (var (_, child) in cells) Children.Add(child);
        Lay(cells.Length);
        SizeChanged += (_, e) => Lay(Math.Clamp(this.columns(e.NewSize.Width), 1, Children.Count));
    }

    private void Lay(int count)
    {
        if (count == laid) return;
        laid = count;
        ColumnDefinitions.Clear();
        RowDefinitions.Clear();
        for (var i = 0; i < count; i++) ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(count == Children.Count ? weights[i] : 1, GridUnitType.Star) });
        for (var i = 0; i < (Children.Count + count - 1) / count; i++) RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var i = 0; i < Children.Count; i++)
        {
            var (row, column) = (i / count, i % count);
            var child = (FrameworkElement)Children[i];
            SetRow(child, row);
            SetColumn(child, column);
            child.Margin = new Thickness(column == 0 ? 0 : gap / 2, row == 0 ? 0 : gap, column == count - 1 ? 0 : gap / 2, 0);
        }
    }
}
