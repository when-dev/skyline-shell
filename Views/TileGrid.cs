using System.Windows;
using System.Windows.Controls;

namespace SkylineShell.Views;

/// <summary>
/// The Control Center's toggle grid: 3 equal columns, children placed in order, first fit (an empty cell left by a
/// 2×2 tile is filled by the next small tile, like macOS). Row height is the tallest 1-row tile; spans come from the
/// attached ColumnSpan / RowSpan. A multi-row tile is therefore always exactly as tall as the tiles stacked beside it.
/// No holes are left: a row of single-row tiles that does not fill the width shares it evenly, and any remaining gap is
/// taken by the tile to its left (wider) or above it (taller).
/// </summary>
public sealed class TileGrid : Panel
{
    public static readonly DependencyProperty ColumnSpanProperty = DependencyProperty.RegisterAttached("ColumnSpan", typeof(int), typeof(TileGrid),
        new FrameworkPropertyMetadata(1, FrameworkPropertyMetadataOptions.AffectsParentMeasure));

    public static readonly DependencyProperty RowSpanProperty = DependencyProperty.RegisterAttached("RowSpan", typeof(int), typeof(TileGrid),
        new FrameworkPropertyMetadata(1, FrameworkPropertyMetadataOptions.AffectsParentMeasure));

    public static int GetColumnSpan(DependencyObject d) => (int)d.GetValue(ColumnSpanProperty);
    public static void SetColumnSpan(DependencyObject d, int value) => d.SetValue(ColumnSpanProperty, value);
    public static int GetRowSpan(DependencyObject d) => (int)d.GetValue(RowSpanProperty);
    public static void SetRowSpan(DependencyObject d, int value) => d.SetValue(RowSpanProperty, value);

    public double Gap { get; set; } = 10;
    private const int Columns = 3;

    /// <summary>A placed tile: column position and width in cells (fractional after even sharing), row and row span.</summary>
    private sealed class Cell
    {
        public required UIElement Child;
        public double X, W;
        public int R, Rs;
    }

    private readonly List<Cell> _placed = [];
    private double _cell, _row;

    /// <summary>Last layout, for tests: (x, y, width, height) of each visible tile in DIPs.</summary>
    internal IReadOnlyList<Rect> Layout => _placed.Select(Bounds).ToList();

    protected override Size MeasureOverride(Size available)
    {
        double width = double.IsInfinity(available.Width) ? 324 : available.Width;
        _cell = (width - Gap * (Columns - 1)) / Columns;

        // 1) First fit, in order.
        _placed.Clear();
        var used = new List<Cell?[]>();
        bool Free(int c, int r, int cs, int rs)
        {
            for (int y = r; y < r + rs; y++)
                for (int x = c; x < c + cs; x++)
                    if (x >= Columns || (y < used.Count && used[y][x] != null)) return false;
            return true;
        }
        void Mark(Cell cell, int c, int r, int cs, int rs)
        {
            while (used.Count < r + rs) used.Add(new Cell?[Columns]);
            for (int y = r; y < r + rs; y++)
                for (int x = c; x < c + cs; x++) used[y][x] = cell;
        }
        foreach (UIElement child in InternalChildren)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            int cs = Math.Clamp(GetColumnSpan(child), 1, Columns), rs = Math.Max(1, GetRowSpan(child));
            for (int r = 0; ; r++)
            {
                int c = Enumerable.Range(0, Columns - cs + 1).FirstOrDefault(c => Free(c, r, cs, rs), -1);
                if (c < 0) continue;
                var cell = new Cell { Child = child, X = c, W = cs, R = r, Rs = rs };
                Mark(cell, c, r, cs, rs);
                _placed.Add(cell);
                break;
            }
        }
        int rows = used.Count;

        // 2) A row of single-row tiles that leaves cells empty shares the full width evenly.
        for (int r = 0; r < rows; r++)
        {
            var inRow = used[r].Where(c => c != null).Distinct().ToList();
            if (inRow.Count == 0 || inRow.Count == Columns || used[r].All(c => c != null)) continue;
            if (inRow.Any(c => c!.R != r || c.Rs != 1)) continue; // a taller tile reaches into this row
            var ordered = inRow.OrderBy(c => c!.X).ToList();
            double share = (double)Columns / ordered.Count;
            for (int i = 0; i < ordered.Count; i++)
            {
                ordered[i]!.X = i * share;
                ordered[i]!.W = share;
            }
            for (int x = 0; x < Columns; x++) used[r][x] = ordered[Math.Min(ordered.Count - 1, (int)(x / share))];
        }

        // 3) Any gap left (beside or below a taller tile): the tile on its left grows wider, else the tile above grows taller.
        for (int r = 0; r < rows; r++)
        {
            for (int x = 0; x < Columns; x++)
            {
                if (used[r][x] != null) continue;
                var left = x > 0 ? used[r][x - 1] : null;
                if (left != null && Enumerable.Range(left.R, left.Rs).All(y => used[y][x] == null))
                {
                    for (int y = left.R; y < left.R + left.Rs; y++) used[y][x] = left;
                    left.W += 1;
                    continue;
                }
                var above = r > 0 ? used[r - 1][x] : null;
                if (above != null)
                {
                    int from = (int)Math.Round(above.X), to = (int)Math.Round(above.X + above.W);
                    if (Enumerable.Range(from, to - from).All(c => used[r][c] == null))
                    {
                        for (int c = from; c < to; c++) used[r][c] = above;
                        above.Rs += 1;
                    }
                }
            }
        }

        // 4) Row height: the tallest single-row tile (taller tiles grow the rows they span if they need it).
        _row = 0;
        foreach (var cell in _placed)
        {
            cell.Child.Measure(new Size(CellWidth(cell.W), double.PositiveInfinity));
            if (cell.Rs == 1) _row = Math.Max(_row, cell.Child.DesiredSize.Height);
        }
        if (_row <= 0) _row = 72;
        foreach (var cell in _placed.Where(c => c.Rs > 1))
            _row = Math.Max(_row, (cell.Child.DesiredSize.Height - Gap * (cell.Rs - 1)) / cell.Rs);
        return new Size(width, rows == 0 ? 0 : rows * _row + (rows - 1) * Gap);
    }

    private double CellWidth(double cells) => _cell * cells + Gap * (cells - 1);

    private Rect Bounds(Cell cell) =>
        new(cell.X * (_cell + Gap), cell.R * (_row + Gap), CellWidth(cell.W), _row * cell.Rs + Gap * (cell.Rs - 1));

    protected override Size ArrangeOverride(Size final)
    {
        foreach (var cell in _placed) cell.Child.Arrange(Bounds(cell));
        return final;
    }
}

/// <summary>Picks the Control Center template named "Tile_" + the slot's key.</summary>
public sealed class SlotTemplateSelector : DataTemplateSelector
{
    public override DataTemplate? SelectTemplate(object item, DependencyObject container) =>
        item is SkylineShell.ViewModels.ControlCenterViewModel.Slot slot && container is FrameworkElement element
            ? element.TryFindResource("Tile_" + slot.Key) as DataTemplate
            : null;
}
