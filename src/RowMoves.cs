using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using TableEdit.Model;

namespace TableEdit;

public partial class MainWindow
{
    private int SelectedRowCount => _cells.Bottom - _cells.Top + 1;
    private bool WholeRowsSelected => _cells.HasSelection && _cells.Left == 0 && _cells.Right == _headers.Count - 1;
    private static string RowRange(int start, int count) =>
        count == 1 ? $"Row {start + 1:N0}" : $"Rows {start + 1:N0}–{start + count:N0}";

    private void UpdateRowHeader(DataGridRow row)
    {
        row.Header = (row.Index + 1).ToString("N0");
        row.Classes.Set("wholeRow", WholeRowsSelected && row.Index >= _cells.Top && row.Index <= _cells.Bottom);
    }

    private void RefreshRowHeaders()
    {
        var presenter = Table.GetVisualDescendants().OfType<DataGridRowsPresenter>().FirstOrDefault();
        if (presenter == null) return;
        foreach (var row in presenter.GetVisualChildren().OfType<DataGridRow>())
            UpdateRowHeader(row);
    }

    // The insertion line marks a gap in the current view. Start is the first row
    // of the block in the result, after removing it from its old position.
    private readonly record struct RowDrop(int Start, double LineY, Rect Viewport);

    private RowDrop? GetRowDrop(Point point)
    {
        var presenter = Table.GetVisualDescendants().OfType<DataGridRowsPresenter>().FirstOrDefault();
        if (presenter?.TranslatePoint(default, Table) is not Point origin) return null;
        var bounds = new Rect(origin, presenter.Bounds.Size);
        if (bounds.Height < 3 || !bounds.Contains(point) || _sorting || !WholeRowsSelected) return null;
        var hit = Table.InputHitTest(point) as Visual;
        var container = hit?.FindAncestorOfType<DataGridRow>(includeSelf: true);
        int gap;
        double y;
        if (container?.DataContext is Row row && _visibleIndices.TryGetValue(row, out int index) &&
            container.TranslatePoint(default, Table) is Point top)
        {
            // Split each row into before/after targets. For a center hit keep
            // the original behavior of dragging directly onto another row.
            double offset = point.Y - top.Y - container.Bounds.Height / 2;
            bool after = offset > 0.5 || (offset >= -0.5 && index > _cells.Bottom);
            gap = after ? index + 1 : index;
            y = top.Y + (after ? container.Bounds.Height : 0);
        }
        else
        {
            // Empty space below a short document is also a valid last gap.
            var last = presenter.GetVisualChildren().OfType<DataGridRow>()
                .FirstOrDefault(r => r.IsVisible && ReferenceEquals(r.DataContext, _visible[^1]));
            if (last?.TranslatePoint(default, Table) is not Point lastTop ||
                point.Y < lastTop.Y + last.Bounds.Height) return null;
            gap = _visible.Count;
            y = lastTop.Y + last.Bounds.Height;
        }

        if (gap >= _cells.Top && gap <= _cells.Bottom + 1) return null;
        int start = gap < _cells.Top ? gap : gap - SelectedRowCount;
        return new RowDrop(start, y, bounds);
    }

    private void ShowRowDrop()
    {
        if (GetRowDrop(_dragPosition) is not { } drop)
        {
            RowMoveOverlay.IsVisible = false;
            return;
        }

        var bounds = drop.Viewport;
        double y = Math.Clamp(drop.LineY - 1.5, bounds.Top, bounds.Bottom - 3);
        RowMoveOverlay.IsVisible = true;
        RowMoveLine.Width = bounds.Width;
        Canvas.SetLeft(RowMoveLine, bounds.Left);
        Canvas.SetTop(RowMoveLine, y);
        RowMoveLabel.Text = $"{RowRange(_cells.Top, SelectedRowCount)}  →  {RowRange(drop.Start, SelectedRowCount)}";
        RowMoveBadge.Measure(bounds.Size);
        var size = RowMoveBadge.DesiredSize;
        // Keep the label away from the row numbers and the value under the pointer.
        double x = bounds.Right - size.Width - 12;
        if (_dragPosition.X > x - 20) x = bounds.Left + Table.RowHeaderWidth + 12;
        Canvas.SetLeft(RowMoveBadge, x);
        Canvas.SetTop(RowMoveBadge, y - size.Height - 5 >= bounds.Top ? y - size.Height - 5 : y + 8);
    }

    private void NudgeRows(int delta)
    {
        if (!Table.CommitEdit() || !_cells.HasSelection) return;
        MoveSelectedRows(_cells.Top + delta);
    }

    private void MoveSelectedRows(int start)
    {
        int from = _cells.Top, count = SelectedRowCount;
        if (!_cells.HasSelection || _sorting || start == from || start < 0 || start + count > _visible.Count) return;

        // Reorder just the affected visible positions. Hidden rows keep their
        // exact positions, even when the selection spans a gap in the file.
        int low = Math.Min(from, start);
        int length = Math.Abs(start - from) + count;
        var positions = new List<int>(length);
        if (_visible.Count == _rows.Count)
            positions.AddRange(Enumerable.Range(low, length));
        else
            for (int i = 0; i < _rows.Count && positions.Count < length; i++)
                if (_visibleIndices.TryGetValue(_rows[i], out int index) && index >= low && index < low + length)
                    positions.Add(i);
        if (positions.Count != length) return;
        // Reject a stale view while a document or filter is being replaced.
        var before = new List<Row>(length);
        for (int i = 0; i < length; i++)
        {
            if (_rows[positions[i]] != _visible[low + i]) return;
            before.Add(_visible[low + i]);
        }
        var block = before.GetRange(from - low, count);
        var after = before.ToList();
        after.RemoveRange(from - low, count);
        after.InsertRange(start - low, block);
        var (sortColumn, ascending) = (_sortColumn, _sortAscending);
        bool upwards = _cells.AnchorRow > _cells.Row;

        void Apply(bool undo)
        {
            var order = undo ? before : after;
            for (int i = 0; i < positions.Count; i++) _rows[positions[i]] = order[i];
            (_sortColumn, _sortAscending) = undo ? (sortColumn, ascending) : (-1, true);
            RefreshHeaders();
            ApplyFilter(() =>
            {
                // A different filter at Undo time can hide or separate the moved rows.
                if (_isClosed || !_visibleIndices.TryGetValue(block[0], out int first) || first + count > _visible.Count) return;
                for (int i = 1; i < count; i++)
                    if (_visible[first + i] != block[i]) return;
                int last = first + count - 1;
                SelectRowRange(upwards ? last : first, upwards ? first : last);
                // The selection summary takes space away from the grid. Measure
                // with it visible before bringing both ends of the block into view.
                Table.UpdateLayout();
                Table.ScrollIntoView(_visible[last], null);
                Table.ScrollIntoView(_visible[first], null);
            });
        }

        Apply(false);
        Push(new UndoEntry(count == 1 ? "Move Row" : "Move Rows", () => Apply(true), () => Apply(false), 2L * length));
    }
}
