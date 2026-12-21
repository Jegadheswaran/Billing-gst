using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Billing.App;

/// <param name="Width">0 takes the remaining space.</param>
/// <param name="Sort">Names the order this column can give. Null when it cannot be sorted.</param>
/// <param name="Build">Draws the cell. The text is still what a screen reader hears.</param>
public sealed record Col<T>(string Name, double Width, Func<T, string> Text, bool Right = false, string? Sort = null, Func<T, FrameworkElement>? Build = null, bool Strong = false);

/// <summary>A read-only list. Enter or a double click opens the row, and a click on a heading sorts.</summary>
public sealed class Table<T> : DataGrid where T : class
{
    private sealed record Row(T Item, string[] Cells)
    {
        public override string ToString() => string.Join(", ", Cells.Where(x => x.Length > 0)); // read out by screen readers
    }

    private sealed class Cells(Col<T> column, int index) : DataGridColumn
    {
        protected override FrameworkElement GenerateElement(DataGridCell cell, object item)
        {
            if (item is not Row row) return new TextBlock();
            if (column.Build is not null)
            {
                var built = column.Build(row.Item);
                built.Margin = new Thickness(10, 0, 10, 0);
                return built;
            }
            return new TextBlock { Text = row.Cells[index], Style = Ui.Style(column.Right ? "NumberCell" : "TextCell"), FontWeight = column.Strong ? FontWeights.SemiBold : FontWeights.Normal };
        }

        protected override FrameworkElement GenerateEditingElement(DataGridCell cell, object item) => GenerateElement(cell, item);
    }

    private readonly Col<T>[] columns;
    private readonly List<(string Sort, TextBlock Mark)> marks = [];
    public string? SortedBy { get; private set; }
    public bool Descending { get; private set; }
    public event Action? Sorted;
    public event Action<T?>? Chosen;

    public Table(string name, Action<T>? open, Col<T>[] columns)
    {
        this.columns = columns;
        Style = Ui.Style("Table");
        AutomationProperties.SetName(this, name);
        for (var i = 0; i < columns.Length; i++)
        {
            var column = columns[i];
            object header = column.Name;
            var style = Ui.Style(column.Right ? "NumberHeader" : "TextHeader");
            if (column.Sort is { } sort)
            {
                var mark = new TextBlock { Style = Ui.Style("Icon"), FontSize = 9, Margin = new Thickness(5, 1, 0, 0), Visibility = Visibility.Collapsed };
                marks.Add((sort, mark));
                header = new StackPanel { Orientation = Orientation.Horizontal, Children = { new TextBlock { Text = column.Name }, mark } };
                style = new Style(typeof(DataGridColumnHeader), style);
                style.Setters.Add(new Setter(CursorProperty, Cursors.Hand));
                style.Setters.Add(new Setter(AutomationProperties.NameProperty, $"Sort by {column.Name}"));
            }
            Columns.Add(new Cells(column, i)
            {
                Header = header, HeaderStyle = style, MinWidth = column.Width == 0 ? 130 : column.Width, Width = column.Width == 0 ? new DataGridLength(1, DataGridLengthUnitType.Star) : column.Width,
            });
        }
        AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((_, e) =>
        {
            if (e.OriginalSource is not DataGridColumnHeader { Column: { } clicked } || columns[Columns.IndexOf(clicked)].Sort is not { } sort) return;
            SetSort(sort, SortedBy == sort ? !Descending : columns[Columns.IndexOf(clicked)].Right || sort == "Date");
            Sorted?.Invoke();
        }));
        SelectionChanged += (_, _) => Chosen?.Invoke(Selected);
        if (open is null) return;
        Cursor = Cursors.Hand;
        MouseDoubleClick += (_, e) => { if (ContainerFromElement(this, (DependencyObject)e.OriginalSource) is DataGridRow && Selected is { } item) open(item); };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || Selected is not { } item) return;
            e.Handled = true;
            open(item);
        };
    }

    /// <summary>For a short list inside a longer page: the mouse wheel moves the page.</summary>
    public void Flow() => PreviewMouseWheel += (_, e) =>
    {
        e.Handled = true;
        (System.Windows.Media.VisualTreeHelper.GetParent(this) as UIElement)?.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent });
    };

    public void SetSort(string sort, bool descending)
    {
        (SortedBy, Descending) = (sort, descending);
        foreach (var (key, mark) in marks) (mark.Text, mark.Visibility) = (descending ? Glyph.Down : Glyph.Up, key == sort ? Visibility.Visible : Visibility.Collapsed);
    }

    public T? Selected => (SelectedItem as Row)?.Item;

    /// <param name="keep">Finds the row to leave selected.</param>
    public void Show(IEnumerable<T> items, Func<T, bool>? keep = null)
    {
        var rows = items.Select(x => new Row(x, [.. columns.Select(column => column.Text(x))])).ToList();
        ItemsSource = rows;
        if (keep is not null) SelectedItem = rows.FirstOrDefault(x => keep(x.Item));
    }
}
