using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TableEdit.Model;

namespace TableEdit;

public partial class MainWindow
{
    private readonly CellSelection _cells = new();
    private readonly Dictionary<Row, int> _visibleIndices = new();
    private List<(Row Row, int Col, string Old)>? _typingTargets;
    private IPointer? _dragPointer;
    private bool _dragRows;
    private int? _pressedRow;
    private bool _shiftPressed;
    private double _rowDragStart;
    private bool _movingRow;
    private static readonly Cursor RowMoveCursor = new(StandardCursorType.SizeNorthSouth);
    private int _columnCursorRow = -1;
    private Point _dragPosition;
    private readonly DispatcherTimer _dragTimer = new() { Interval = TimeSpan.FromMilliseconds(70) };

    private void WireSelection()
    {
        _highlight.IsSelected = (row, col) => _visibleIndices.TryGetValue(row, out int index) && _cells.Contains(index, col);
        _highlight.IsDuplicate = IsDuplicateCell;
        // Native DataGrid selection tracks only the editing cursor. Our cell range owns selection visuals.
        foreach (var key in new[] { "DataGridRowSelectedBackgroundBrush", "DataGridRowSelectedHoveredBackgroundBrush",
                     "DataGridRowSelectedUnfocusedBackgroundBrush", "DataGridRowSelectedHoveredUnfocusedBackgroundBrush" })
            Table.Resources[key] = Brushes.Transparent;
        Table.AddHandler(PointerPressedEvent, (_, pointer) =>
        {
            if (pointer.Source is not Visual source) return;
            var cell = source as DataGridCell ?? source.GetVisualAncestors().OfType<DataGridCell>().FirstOrDefault();
            if (cell?.DataContext is not Row row || cell.Content is not Control { Tag: int column } ||
                !_visibleIndices.TryGetValue(row, out int index)) return;
            var point = pointer.GetCurrentPoint(Table);
            if (_editRow == row && _editCol == column && pointer.Source is Visual visual &&
                (visual is TextBox || visual.GetVisualAncestors().Any(v => v is TextBox))) return;
            if (point.Properties.IsRightButtonPressed)
            {
                pointer.Handled = true;
                if (!_cells.Contains(index, column)) SelectCell(index, column);
                return;
            }
            if (!point.Properties.IsLeftButtonPressed) return;
            pointer.Handled = true;
            if (!Table.CommitEdit()) return;
            SelectCell(index, column, pointer.KeyModifiers.HasFlag(KeyModifiers.Shift));
            if (pointer.ClickCount == 2 && !pointer.KeyModifiers.HasFlag(KeyModifiers.Shift))
            {
                Table.BeginEdit();
                return;
            }
            BeginSelectionDrag(pointer, false);
        }, RoutingStrategies.Tunnel);
        Table.AddHandler(PointerPressedEvent, OnRowHeaderPressed, RoutingStrategies.Tunnel);
        Table.AddHandler(PointerMovedEvent, OnSelectionPointerMoved, RoutingStrategies.Tunnel);
        Table.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (_dragPointer != e.Pointer || e.InitialPressMouseButton != MouseButton.Left) return;
            var click = _movingRow ? null : _pressedRow;
            var drop = _movingRow ? GetRowDrop(e.GetPosition(Table)) : null;
            EndSelectionDrag();
            if (drop is { } target) MoveSelectedRows(target.Start);
            else if (click is int index) SelectRowRange(_shiftPressed ? _cells.AnchorRow : index, index);
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        Table.PointerCaptureLost += (_, _) => EndSelectionDrag();
        Deactivated += (_, _) => EndSelectionDrag();
        _dragTimer.Tick += (_, _) => AutoScrollSelection();
        Closed += (_, _) => EndSelectionDrag();
        AddHandler(KeyDownEvent, OnSelectionKeyDown, RoutingStrategies.Tunnel);
        AddHandler(TextInputEvent, OnSelectionTextInput, RoutingStrategies.Tunnel);
        SelectRowButton.Click += (_, _) => SelectCurrentRow();
        SelectColumnButton.Click += (_, _) => SelectColumn(CurrentCol);
        DeleteRowsButton.Click += (_, _) => DeleteRows();
        FindDuplicatesButton.Click += (_, _) => FindColumnDuplicates();
        ShowAllButton.Click += (_, _) => ClearFilter();

        MenuItem Action(string title, Action run)
        {
            var item = new MenuItem { Header = title };
            item.Click += (_, _) => run();
            return item;
        }
        int? contextColumn = null;
        Table.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(Table).Properties.IsRightButtonPressed) return;
            var header = (e.Source as Visual)?.FindAncestorOfType<DataGridColumnHeader>(includeSelf: true);
            contextColumn = header == null ? null : Table.Columns.ToList()
                .FindIndex(column => ReferenceEquals(column.Header, header.Content));
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        Table.ContextMenu = new ContextMenu
        {
            ItemsSource = new Control[]
            {
                Action("Copy Cells", () => _ = CopyCellsAsync()),
                Action("Paste Cells", () => _ = PasteCellsAsync()),
                Action("Clear Cells", ClearSelectedCells),
                Action("Trim Selected Cells", () => TransformSelectedCells("Trim Selected Cells", s => s.Trim())),
                Action("UPPERCASE Selected Cells", () => TransformSelectedCells("Uppercase Selected Cells", s => s.ToUpper(System.Globalization.CultureInfo.CurrentCulture))),
                Action("lowercase Selected Cells", () => TransformSelectedCells("Lowercase Selected Cells", s => s.ToLower(System.Globalization.CultureInfo.CurrentCulture))),
                new Separator(),
                Action("Insert Row Above", InsertRowAbove),
                Action("Insert Row Below", InsertRow),
                Action("Move Rows Up", () => NudgeRows(-1)),
                Action("Move Rows Down", () => NudgeRows(1)),
                Action("Insert Column Left…", () => _ = InsertColumnAsync(contextColumn ?? CurrentCol, left: true)),
                Action("Insert Column Right…", () => _ = InsertColumnAsync(contextColumn ?? CurrentCol, left: false)),
                Action("Select Row", SelectCurrentRow),
                Action("Select Column", () => SelectColumn(CurrentCol)),
                Action("Delete Rows", DeleteRows),
                new Separator(),
                Action("Find Duplicates in Column", FindColumnDuplicates),
            }
        };
        Table.ContextMenu.Closed += (_, _) => contextColumn = null;
    }

    private void ReindexVisibleRows()
    {
        _visibleIndices.Clear();
        for (int i = 0; i < _visible.Count; i++) _visibleIndices[_visible[i]] = i;
    }

    private void ClearCellSelection()
    {
        EndSelectionDrag();
        _cells.Clear();
        RefreshRowHeaders();
        UpdateSelectionSummary();
        _columnCursorRow = -1;
        _highlight.Refresh();
    }

    private void SelectCell(int row, int column, bool extend = false)
    {
        if (_visible.Count == 0 || _headers.Count == 0) return;
        row = Math.Clamp(row, 0, _visible.Count - 1);
        column = Math.Clamp(column, 0, _headers.Count - 1);
        _columnCursorRow = -1;
        _cells.Select(row, column, extend);
        RefreshRowHeaders();
        Table.SelectedItem = _visible[row];
        Table.CurrentColumn = Table.Columns[column];
        _highlight.Refresh();
        Table.Focus();
        UpdateCellStatus();
    }

    private int CursorRow => _columnCursorRow >= 0 ? _columnCursorRow : _cells.HasSelection ? _cells.Row :
        Table.SelectedItem is Row row && _visibleIndices.TryGetValue(row, out int index) ? index : 0;

    private void SelectCurrentRow()
    {
        if (!Table.CommitEdit() || _visible.Count == 0 || _headers.Count == 0) return;
        int top = _columnCursorRow >= 0 ? _columnCursorRow : _cells.HasSelection ? _cells.Top : CursorRow;
        int bottom = _columnCursorRow >= 0 ? top : _cells.HasSelection ? _cells.Bottom : top;
        SelectRowRange(top, bottom);
    }

    private void SelectRowRange(int anchor, int end)
    {
        _cells.Select(anchor, 0);
        SelectCell(end, _headers.Count - 1, true);
    }

    private void SelectColumn(int column, bool fromCurrent = false, bool upwards = false)
    {
        if (column < 0 || column >= _headers.Count || !Table.CommitEdit() || _visible.Count == 0) return;
        int cursor = CursorRow;
        int anchor = fromCurrent ? (_cells.HasSelection ? _cells.AnchorRow : CursorRow) : 0;
        SelectCell(anchor, column);
        SelectCell(upwards ? 0 : _visible.Count - 1, column, true);
        if (fromCurrent) ScrollToCell();
        else
        {
            _columnCursorRow = cursor;
            Table.SelectedItem = _visible[cursor];
        }
    }

    private void SelectAllCells()
    {
        if (!Table.CommitEdit() || _visible.Count == 0 || _headers.Count == 0) return;
        SelectCell(0, 0);
        SelectCell(_visible.Count - 1, _headers.Count - 1, true);
    }

    private void OnRowHeaderPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is not Visual source) return;
        var header = source as DataGridRowHeader ?? source.GetVisualAncestors().OfType<DataGridRowHeader>().FirstOrDefault();
        if (header?.DataContext is not Row row || !_visibleIndices.TryGetValue(row, out int index)) return;
        var properties = e.GetCurrentPoint(Table).Properties;
        if (!properties.IsLeftButtonPressed && !properties.IsRightButtonPressed) return;
        e.Handled = true;
        if (!Table.CommitEdit()) return;
        if (properties.IsRightButtonPressed && _cells.HasSelection && index >= _cells.Top && index <= _cells.Bottom) return;
        _shiftPressed = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        // A press inside selected rows may be the start of a move. Only narrow the
        // selection on release if the pointer never crossed the drag threshold.
        bool inSelection = _cells.HasSelection && _columnCursorRow < 0 && (WholeRowsSelected || SelectedRowCount > 1)
            && index >= _cells.Top && index <= _cells.Bottom;
        if (!inSelection)
            SelectRowRange(_shiftPressed && _cells.HasSelection ? _cells.AnchorRow : index, index);
        if (properties.IsLeftButtonPressed)
            BeginSelectionDrag(e, true, _shiftPressed && !inSelection ? null : index);
    }

    private void BeginSelectionDrag(PointerPressedEventArgs e, bool rows, int? pressedRow = null)
    {
        _dragRows = rows;
        _dragPosition = e.GetPosition(Table);
        _pressedRow = pressedRow;
        _rowDragStart = _dragPosition.Y;
        _dragPointer = e.Pointer;
        e.Pointer.Capture(Table);
        _dragTimer.Start();
    }

    private void EndSelectionDrag()
    {
        _dragTimer.Stop();
        var pointer = _dragPointer;
        _dragPointer = null;
        _pressedRow = null;
        RowMoveOverlay.IsVisible = false;
        if (_movingRow) Table.ClearValue(CursorProperty);
        _movingRow = false;
        if (pointer?.Captured == Table) pointer.Capture(null);
    }

    private void OnSelectionPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragPointer != e.Pointer) return;
        if (!e.GetCurrentPoint(Table).Properties.IsLeftButtonPressed) { EndSelectionDrag(); return; }
        _dragPosition = e.GetPosition(Table);
        if (_pressedRow == null) ExtendDragAt(_dragPosition);
        else if (!_movingRow && Math.Abs(_dragPosition.Y - _rowDragStart) >= 5)
        {
            if (!WholeRowsSelected) SelectRowRange(_cells.AnchorRow, _cells.Row);
            _movingRow = true;
            Table.Cursor = RowMoveCursor;
        }
        if (_movingRow) ShowRowDrop();
        e.Handled = true;
    }

    private void ExtendDragAt(Point point)
    {
        if (Table.InputHitTest(point) is not Visual hit) return;
        var cell = hit as DataGridCell ?? hit.GetVisualAncestors().OfType<DataGridCell>().FirstOrDefault();
        var rowContainer = hit as DataGridRow ?? hit.GetVisualAncestors().OfType<DataGridRow>().FirstOrDefault();
        if (rowContainer?.DataContext is not Row row || !_visibleIndices.TryGetValue(row, out int index)) return;
        if (_dragRows) SelectCell(index, _headers.Count - 1, true);
        else if (cell?.Content is Control { Tag: int col }) SelectCell(index, col, true);
    }

    private void AutoScrollSelection()
    {
        if (_dragPointer == null || !_cells.HasSelection || (_pressedRow != null && !_movingRow)) return;
        var presenter = Table.GetVisualDescendants().OfType<DataGridRowsPresenter>().FirstOrDefault();
        if (presenter?.TranslatePoint(default, Table) is not Point origin) return;
        var bounds = new Rect(origin, presenter.Bounds.Size);
        int row = _cells.Row, col = _cells.Column;
        double edge = _movingRow ? 10 : 0;
        bool scrollUp = _dragPosition.Y < bounds.Top + edge;
        bool scrollDown = _dragPosition.Y > bounds.Bottom - edge;
        if (scrollUp || scrollDown)
        {
            var visibleRows = presenter.GetVisualDescendants().OfType<DataGridRow>()
                .Where(r => r.IsVisible && r.DataContext is Row && r.TranslatePoint(default, Table) is Point p &&
                            p.Y + r.Bounds.Height > bounds.Top && p.Y < bounds.Bottom)
                .Select(r => _visibleIndices.GetValueOrDefault((Row)r.DataContext!, row));
            // While moving a block, the original selection stays behind when scrolling.
            if (!_movingRow) visibleRows = visibleRows.Append(row);
            row = scrollUp ? visibleRows.DefaultIfEmpty(row).Min() - 1 : visibleRows.DefaultIfEmpty(row).Max() + 1;
        }
        if (!_dragRows)
        {
            if (_dragPosition.X < bounds.Left) col--;
            else if (_dragPosition.X > bounds.Right) col++;
        }
        row = Math.Clamp(row, 0, _visible.Count - 1);
        col = Math.Clamp(col, 0, _headers.Count - 1);
        if (_movingRow)
        {
            if (scrollUp || scrollDown)
            {
                Table.ScrollIntoView(_visible[row], null);
                Table.UpdateLayout();
            }
            ShowRowDrop();
            return;
        }
        if (row == _cells.Row && col == _cells.Column) return;
        SelectCell(row, col, true);
        ScrollToCell();
    }

    private void ScrollToCell()
    {
        if (_cells.HasSelection) Table.ScrollIntoView(_visible[_cells.Row], Table.Columns[_cells.Column]);
    }

    private async void OnSelectionKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Source is not Control source || (source != Table && !source.GetVisualAncestors().Contains(Table))) return;
        if (_pressedRow != null)
        {
            if (e.Key == Key.Escape) EndSelectionDrag();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None &&
            (_visible.Count == 0 || (_editRow != null ? _visible.IndexOf(_editRow) : CursorRow) == _visible.Count - 1))
        {
            e.Handled = true;
            var committed = Table.CommitEdit();
            if (committed) InsertRow();
            return;
        }
        if (_editRow != null) return;
        bool control = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(Cmd);
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        int row = CursorRow, col = Math.Max(0, CurrentCol);
        if (e.KeyModifiers == KeyModifiers.Alt && e.Key is Key.Up or Key.Down)
        {
            e.Handled = true;
            NudgeRows(e.Key == Key.Up ? -1 : 1);
        }
        else if (control && (e.Key is Key.C or Key.X))
        {
            e.Handled = true;
            if (await CopyCellsAsync() && e.Key == Key.X) ClearSelectedCells();
        }
        else if (control && e.Key == Key.V && !shift) { e.Handled = true; await PasteCellsAsync(); }
        else if (control && e.Key == Key.A) { e.Handled = true; SelectAllCells(); }
        else if (e.Key == Key.Space && control) { e.Handled = true; SelectColumn(col); }
        else if (e.Key == Key.Space && shift) { e.Handled = true; SelectCurrentRow(); }
        else if (e.Key is Key.Delete or Key.Back)
        {
            e.Handled = true;
            if (control) DeleteRows(); else ClearSelectedCells();
        }
        else if (e.Key is Key.Up or Key.Down or Key.Left or Key.Right or Key.Home or Key.End or Key.Tab)
        {
            e.Handled = true;
            switch (e.Key)
            {
                case Key.Up: row = control ? 0 : row - 1; break;
                case Key.Down: row = control ? _visible.Count - 1 : row + 1; break;
                case Key.Left: col = control ? 0 : col - 1; break;
                case Key.Right: col = control ? _headers.Count - 1 : col + 1; break;
                case Key.Home: col = 0; if (control) row = 0; break;
                case Key.End: col = _headers.Count - 1; if (control) row = _visible.Count - 1; break;
                case Key.Tab:
                    col += shift ? -1 : 1;
                    if (col >= _headers.Count) { col = 0; row++; }
                    else if (col < 0) { col = _headers.Count - 1; row--; }
                    break;
            }
            SelectCell(row, col, shift && e.Key != Key.Tab);
            ScrollToCell();
        }
        else if (e.Key is Key.F2 or Key.Enter)
        {
            e.Handled = true;
            SelectCell(row, col);
            Table.BeginEdit();
        }
        else if (e.Key == Key.Escape && _cells.HasSelection)
        {
            e.Handled = true;
            SelectCell(_cells.AnchorRow, _cells.AnchorColumn);
        }
    }

    private void OnSelectionTextInput(object? sender, TextInputEventArgs e)
    {
        if (_editRow != null || string.IsNullOrEmpty(e.Text) || !_cells.HasSelection ||
            e.Source is not Control source || (source != Table && !source.GetVisualAncestors().Contains(Table))) return;
        e.Handled = true;
        _typingTargets = CaptureTypingTargets();
        int row = CursorRow, column = _cells.Column;
        Table.SelectedItem = _visible[row];
        Table.CurrentColumn = Table.Columns[column];
        if (Table.BeginEdit() && Table.Columns[column].GetCellContent(_visible[row]) is TextBox editor)
        {
            editor.Text = e.Text;
            editor.CaretIndex = editor.Text.Length;
        }
        else _typingTargets = null;
    }

    private List<(Row Row, int Col, string Old)> CaptureTypingTargets()
    {
        var targets = new List<(Row Row, int Col, string Old)>();
        if (!_cells.HasSelection) return targets;
        for (int r = _cells.Top; r <= _cells.Bottom; r++)
            for (int c = _cells.Left; c <= _cells.Right; c++)
                targets.Add((_visible[r], c, _visible[r].Cells[c]));
        return targets;
    }

    private string SelectedCellsText()
    {
        if (!_cells.HasSelection) return "";
        static string Escape(string s) => s.IndexOfAny(['\t', '\r', '\n', '"']) >= 0
            ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        return string.Join(Environment.NewLine, Enumerable.Range(_cells.Top, _cells.Bottom - _cells.Top + 1)
            .Select(r => string.Join('\t', Enumerable.Range(_cells.Left, _cells.Right - _cells.Left + 1)
                .Select(c => Escape(_visible[r].Cells[c])))));
    }

    private async Task<bool> CopyCellsAsync()
    {
        if (!_cells.HasSelection || Clipboard == null) return false;
        try { await Clipboard.SetTextAsync(SelectedCellsText()); return true; }
        catch (Exception ex) { StatusText.Text = $"Could not copy cells: {ex.Message}"; return false; }
    }

    private void ClearSelectedCells() => TransformSelectedCells("Clear Cells", _ => "");

    private void TransformSelectedCells(string name, Func<string, string> transform)
    {
        if (!Table.CommitEdit()) return;
        if (!_cells.HasSelection) { StatusText.Text = "Select the cells to change first."; return; }
        var changes = new List<(Row Row, int Col, string Old, string New)>();
        for (int r = _cells.Top; r <= _cells.Bottom; r++)
            for (int c = _cells.Left; c <= _cells.Right; c++)
            {
                var value = _visible[r].Cells[c];
                var transformed = transform(value);
                if (value != transformed) changes.Add((_visible[r], c, value, transformed));
            }
        ApplyCellChanges(name, changes);
        if (changes.Count == 0) StatusText.Text = $"{name}: no cells changed.";
    }

    private async Task PasteCellsAsync()
    {
        if (!Table.CommitEdit() || !_cells.HasSelection || Clipboard == null) return;
        string? text;
        try { text = await Clipboard.GetTextAsync(); }
        catch (Exception ex) { StatusText.Text = $"Could not paste cells: {ex.Message}"; return; }
        if (text != null) PasteCellsText(text);
    }

    private void PasteCellsText(string text)
    {
        if (!Table.CommitEdit()) return;
        // An empty table has nothing to click on, so paste at its first cell.
        bool emptyTable = !_cells.HasSelection && _visible.Count == 0 && _headers.Count > 0 && CurrentSearch().IsEmpty;
        if (!_cells.HasSelection && !emptyTable) return;
        var records = Csv.Parse(text, '\t');
        // Text copied from a spreadsheet ends with a newline; don't turn it into an extra blank row.
        while (records.Count > 1 && records[^1].All(string.IsNullOrEmpty)) records.RemoveAt(records.Count - 1);
        if (records.Count == 0) return;
        int top = emptyTable ? 0 : _cells.Top, left = emptyTable ? 0 : _cells.Left;
        // A block smaller than the selection repeats to fill it: one copied value fills every selected cell, and
        // one copied row fills every selected row (spreading right as far as the row is wide).
        int blockHeight = records.Count, blockWidth = records.Max(r => r.Length);
        int height = Math.Max(blockHeight, emptyTable ? 0 : _cells.Bottom - top + 1);
        int width = Math.Max(blockWidth, emptyTable ? 0 : _cells.Right - left + 1);
        string ValueAt(int r, int c)
        {
            var record = records[r % blockHeight];
            int column = c % blockWidth;
            return column < record.Length ? record[column] : "";
        }

        if (top + height > _visible.Count || left + width > _headers.Count)
        {
            PasteGrowingTable(top, left, height, width, ValueAt);
            return;
        }
        var changes = new List<(Row Row, int Col, string Old, string New)>();
        for (int r = 0; r < height; r++)
            for (int c = 0; c < width; c++)
            {
                string value = ValueAt(r, c);
                var row = _visible[top + r];
                if (row.Cells[left + c] != value) changes.Add((row, left + c, row.Cells[left + c], value));
            }
        ApplyCellChanges("Paste Cells", changes);
    }

    /// <summary>
    /// Pastes a block that runs past the last visible row or column: new rows go at the end of the
    /// table and new columns on the right, all in one undoable step.
    /// </summary>
    private void PasteGrowingTable(int top, int left, int height, int width, Func<int, int, string> valueAt)
    {
        var targets = _visible.Skip(top).Take(height).ToList();
        int addedRows = height - targets.Count;
        int addedColumns = Math.Max(0, left + width - _headers.Count);
        Structural("Paste Cells", () =>
        {
            for (int i = 0; i < addedColumns; i++) _headers.Add(UniqueColumnName(_headers.Count + 1));
            foreach (var r in _rows) r.EnsureWidth(_headers.Count);
            double order = _rows.Count > 0 ? _rows.Max(r => r.Order) : 0;
            for (int i = 0; i < addedRows; i++)
            {
                var row = new Row(Enumerable.Repeat("", _headers.Count)) { Order = ++order };
                _rows.Add(row);
                targets.Add(row);
            }
            for (int r = 0; r < height; r++)
                for (int c = 0; c < width; c++)
                    targets[r].Cells[left + c] = valueAt(r, c);
            return true;
        }, afterRefresh: () =>
        {
            // Wait for both filtering and the rebuilt grid's layout. Selecting or scrolling
            // earlier is overwritten by the grid's pending reset to its first row/column.
            var visible = _visible;
            int generation = _filterGeneration;
            Dispatcher.UIThread.Post(() =>
            {
                if (_isClosed || !ReferenceEquals(visible, _visible) || generation != _filterGeneration ||
                    !_visibleIndices.TryGetValue(targets[0], out int first)) return;
                int last = first;
                for (int r = targets.Count - 1; r > 0; r--)
                    if (_visibleIndices.TryGetValue(targets[r], out last)) break;
                SelectCell(first, left);
                SelectCell(Math.Max(first, last), left + width - 1, true);
                // Measure with the selection summary visible so it can't push the
                // first pasted row below the bottom of the grid on the next layout.
                Table.UpdateLayout();
                Table.ScrollIntoView(targets[0], Table.Columns[left]);
            }, DispatcherPriority.Loaded);
        });
        var grew = new List<string>();
        if (addedRows > 0) grew.Add(addedRows == 1 ? "1 row" : $"{addedRows:N0} rows");
        if (addedColumns > 0) grew.Add(addedColumns == 1 ? "1 column" : $"{addedColumns:N0} columns");
        StatusText.Text = $"Paste Cells: {(long)height * width:N0} cells, added {string.Join(" and ", grew)}.";
    }

    private string UniqueColumnName(int number)
    {
        var name = $"Column {number}";
        while (_headers.Contains(name, StringComparer.OrdinalIgnoreCase)) name = $"Column {++number}";
        return name;
    }

    private void ApplyCellChanges(string name, List<(Row Row, int Col, string Old, string New)> changes, bool deferFilter = false)
    {
        if (changes.Count == 0) return;
        void Apply(bool undo, bool defer = false)
        {
            foreach (var (row, col, old, value) in changes) row.Cells[col] = undo ? old : value;
            if (DuplicateFilterActive || !CurrentSearch().IsEmpty)
            {
                if (defer) Dispatcher.UIThread.Post(ApplyFilter);
                else ApplyFilter();
            }
        }
        Apply(false, deferFilter);
        Push(new UndoEntry(name, () => Apply(true), () => Apply(false), changes.Count));
        StatusText.Text = $"{name}: {changes.Count:N0} cells.";
    }
}
