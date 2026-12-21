using System.Globalization;
using System.Windows;
using System.Windows.Media;
using PdfSharp.Drawing;

namespace Billing.Documents;

public enum Align { Left, Right, Centre }

/// <summary>A font at one size, usable by the PDF and the screen alike.</summary>
internal sealed class Face(double size, bool bold = false)
{
    private static readonly GlyphTypeface Regular = Load(false), Bold = Load(true);

    private static Typeface Make(string family, bool bold) => new(new FontFamily(family), FontStyles.Normal, bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal);
    private static GlyphTypeface Load(bool bold) =>
        Make("Segoe UI", bold).TryGetGlyphTypeface(out var glyphs) ? glyphs : throw new InvalidOperationException("Segoe UI is missing from this computer.");

    public XFont Font { get; } = new("Segoe UI", size, bold ? XFontStyleEx.Bold : XFontStyleEx.Regular, new XPdfFontOptions(PdfSharp.Pdf.PdfFontEncoding.Unicode));
    public double LineHeight => size * 1.36;

    /// <summary>Tamil and other scripts are not in Segoe UI. Windows shapes them, and they are drawn as outlines so they look the same everywhere.</summary>
    private bool NeedsShaping(string text) => text.Any(x => !(bold ? Bold : Regular).CharacterToGlyphMap.ContainsKey(x));

    private FormattedText Shape(string text) => new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Make("Segoe UI, Nirmala UI", bold), size, Brushes.Black, 1);

    public double Measure(XGraphics g, string text) => text.Length == 0 ? 0 : NeedsShaping(text) ? Shape(text).WidthIncludingTrailingWhitespace : g.MeasureString(text, Font).Width;

    public void Draw(XGraphics g, string text, XColor colour, double x, double y)
    {
        if (text.Length == 0) return;
        if (!NeedsShaping(text))
        {
            g.DrawString(text, Font, new XSolidBrush(colour), x, y, XStringFormats.TopLeft);
            return;
        }
        var outline = new XGraphicsPath { FillMode = XFillMode.Winding };
        foreach (var figure in Shape(text).BuildGeometry(new Point(x, y)).GetFlattenedPathGeometry(0.01, ToleranceType.Absolute).Figures)
        {
            var points = figure.Segments
                .SelectMany(segment => segment switch { PolyLineSegment many => many.Points, LineSegment one => [one.Point], _ => Enumerable.Empty<Point>() })
                .Prepend(figure.StartPoint).ToArray();
            if (points.Length < 3) continue;
            outline.StartFigure();
            outline.AddLines(points);
            outline.CloseFigure();
        }
        g.DrawPath(new XSolidBrush(colour), outline);
    }

    public List<string> Wrap(XGraphics g, string text, double width)
    {
        var lines = new List<string>();
        foreach (var paragraph in text.Replace("\r", "").Replace('\t', ' ').Split('\n'))
        {
            var line = "";
            foreach (var word in paragraph.Split(' '))
            {
                var joined = line.Length == 0 ? word : line + " " + word;
                if (Measure(g, joined) <= width) { line = joined; continue; }
                if (line.Length > 0) lines.Add(line);
                line = word;
                while (line.Length > 1 && Measure(g, line) > width)
                {
                    var take = line.Length - 1;
                    while (take > 1 && Measure(g, line[..take]) > width) take--;
                    if (take > 1 && char.IsHighSurrogate(line[take - 1])) take--;
                    lines.Add(line[..take]);
                    line = line[take..];
                }
            }
            lines.Add(line);
        }
        return lines;
    }
}

/// <summary>Collects drawing steps while the page is laid out. The same steps later draw the screen, the printer page and the PDF.</summary>
internal sealed class Page(XGraphics measure)
{
    private readonly List<Action<XGraphics>> steps = [];

    public void Add(Action<XGraphics> step) => steps.Add(step);
    public void Draw(XGraphics g) { foreach (var step in steps) step(g); }

    /// <summary>Writes wrapped text and returns the position below it.</summary>
    public double Text(string text, Face face, XColor colour, double x, double y, double width, Align align = Align.Left)
    {
        foreach (var line in face.Wrap(measure, text, width))
        {
            var at = align switch { Align.Right => x + width - face.Measure(measure, line), Align.Centre => x + (width - face.Measure(measure, line)) / 2, _ => x };
            var top = y;
            steps.Add(g => face.Draw(g, line, colour, at, top));
            y += face.LineHeight;
        }
        return y;
    }

    public void Line(XColor colour, double thickness, double x1, double y1, double x2, double y2) => steps.Add(g => g.DrawLine(new XPen(colour, thickness), x1, y1, x2, y2));
    public void Fill(XColor colour, params XPoint[] corners) => steps.Add(g => g.DrawPolygon(new XSolidBrush(colour), corners, XFillMode.Winding));
    public void Box(XColor colour, double x, double y, double width, double height) => steps.Add(g => g.DrawRectangle(new XSolidBrush(colour), x, y, width, height));
}
