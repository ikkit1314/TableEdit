using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Avalonia.Input;
using Avalonia.VisualTree;
using TableEdit;
using TableEdit.Model;

// An integration smoke runner using native X11 mouse/keyboard input. No test-only
// selection methods are called: selection input passes through Avalonia's real hit testing,
// pointer capture, native DataGrid handlers, menus and toolbar controls. Paste logic
// is also checked directly when this display cannot roundtrip the OS clipboard.
internal static class Program
{
    private static MainWindow _window = null!;
    private static DataGrid _grid = null!;
    private static NativeInput _input = null!;
    private static int _passed;
    private static int _result;
    private static string _directory = "";
    private const string Fixture = "Name,Value,Group\nDelta,40,red\nAlpha,10,blue\nCharlie,30,red\nBravo,20,green\nEcho,50,blue\nFoxtrot,60,\n";

    [STAThread]
    private static int Main(string[] args)
    {
        if (!OperatingSystem.IsLinux() || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")))
        {
            Console.Error.WriteLine("Run these native-input checks on Linux with an X11 DISPLAY (see tests/README.md).");
            return 2;
        }
        _directory = Path.Combine(Path.GetTempPath(), "tableedit-interaction-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        var startupPaths = CreateDocuments("startup", 3);
        AppBuilder.Configure<App>().UsePlatformDetect().AfterSetup(_ =>
            Dispatcher.UIThread.Post(async () =>
            {
                var desktop = (IClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!;
                try
                {
                    _window = (MainWindow)desktop.MainWindow!;
                    _window.Show();
                    _window.Activate();
                    _grid = _window.FindControl<DataGrid>("Table")!;
                    _input = new NativeInput();
                    await Pause();
                    await CheckStartupDocuments(startupPaths);
                    if (args.Contains("--scope-only"))
                    {
                        await CheckScopedFindReplace();
                        await CheckSelectedTransforms();
                    }
                    else if (args.Contains("--multiwindow-only")) await CheckMultipleDocuments();
                    else if (args.Contains("--duplicates-only")) await CheckDuplicateCrash();
                    else if (args.Contains("--grow-only")) await CheckQuickGrow();
                    else if (args.Contains("--paste-only")) await CheckPasteViewport();
                    else if (args.Contains("--rows-only")) await CheckRowMoves();
                    else if (args.Contains("--rename-only")) await CheckHeaderRename();
                    else if (args.Contains("--summary-only")) await CheckSummary();
                    else if (args.Contains("--reload-only")) await CheckReload();
                    else if (args.Contains("--reorder-only"))
                    {
                        await CheckHeaderOnly();
                        await CheckReorder();
                    }
                    else await RunChecks();
                    Console.WriteLine($"PASS: {_passed} interaction checks.");
                }
                catch (Exception error)
                {
                    _result = 1;
                    Console.Error.WriteLine(error);
                }
                finally
                {
                    _input?.Button(false);
                    _input?.Modifier("Shift_L", false);
                    _input?.Dispose();
                    if (!string.IsNullOrEmpty(_directory)) Directory.Delete(_directory, recursive: true);
                    // This process owns the test document; skip the unsaved-change prompt.
                    foreach (var document in Documents())
                        typeof(MainWindow).GetField("_forceClose", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(document, true);
                    desktop.Shutdown(_result);
                }
            })).StartWithClassicDesktopLifetime(startupPaths);
        return _result;
    }

    private static async Task CheckDuplicateCrash()
    {
        await LoadFixture();
        await ClickCell(1, 2);
        await Click(_window.FindControl<Button>("FindDuplicatesButton")!);
        True(Rows().Count == 4, "duplicate toolbar filters selected column");
        await Click(_window.FindControl<Button>("FindDuplicatesButton")!);
        True(Rows().Count == 4, "repeated duplicate search stays stable");
        await Click(_window.FindControl<Button>("ShowAllButton")!);
        for (int scenario = 0; scenario < 3; scenario++)
        {
            var path = Path.Combine(_directory, "duplicates.csv");
            File.WriteAllText(path, "Name,Group\n" + string.Join("\n", Enumerable.Range(0, 500)
                .Select(i => $"Item{i},{(i < 4 ? (scenario == 1 ? "https://example.com/path/" + new string('a', 300) : "repeated@example.com") : "unique" + i)}")));
            await _window.LoadFileAsync(path);
            await Pause();
            typeof(MainWindow).GetMethod("SelectCell", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(_window, new object[] { scenario > 0 ? 499 : 0, 1, false });
            if (scenario == 2)
                typeof(MainWindow).GetMethod("SelectCell", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .Invoke(_window, new object[] { 0, 1, true });
            await Pause();
            await Click(_window.FindControl<Button>("FindDuplicatesButton")!);
            True(Rows().Count == 4, $"duplicate search with email/URL selection scenario {scenario}");
            await Click(_window.FindControl<Button>("ShowAllButton")!);
            True(Rows().Count == 500, "show all restores rows");
        }
    }

    private static async Task CheckQuickGrow()
    {
        await LoadFixture();
        var header = _grid.GetVisualDescendants().OfType<DataGridColumnHeader>()
            .Single(h => ReferenceEquals(h.Content, _grid.Columns[^1].Header));
        _input.Move(header.PointToScreen(new Point(header.Bounds.Width + 40, header.Bounds.Height / 2)));
        _input.Button(true);
        await Task.Delay(30);
        _input.Button(false);
        await Pause();
        True(_grid.Columns.Count == 4, "empty header space adds a column");
        True(Rows().All(r => r.Cells.Count == 4 && r.Cells[3] == ""), "new column has blank cells");
        await Key("z", control: true);
        True(_grid.Columns.Count == 3, "undo removes added column");
        await ClickCell(0, 1);
        await Key("Down", control: true);
        await Key("Home");
        await Key("Right");
        await Key("Return");
        True(Rows().Count == 7, "Enter on last row appends a row");
        Equal("", SelectedText(), "new row is selected");
        await Key("z", control: true);
        True(Rows().Count == 6, "undo removes appended row");
        await ClickCell(0, 1);
        await Key("Down", control: true);
        await Key("Home");
        await Key("Right");
        await Key("F2");
        var editor = _grid.GetVisualDescendants().OfType<TextBox>().Single(t => t.IsFocused);
        editor.Text = "123";
        await Key("Return");
        True(Rows().Count == 7 && Rows()[5].Cells[1] == "123", "Enter commits last-row edit then adds exactly one row");
        await Key("z", control: true);
        True(Rows().Count == 6 && Rows()[5].Cells[1] == "123", "undo insertion preserves committed edit");
        await ClickCell(0, 1);
        await Key("Return");
        True(Rows().Count == 6, "Enter in earlier rows does not append");
        await Key("Escape");
    }

    private static async Task CheckHeaderOnly()
    {
        var path = Path.Combine(_directory, "headers.csv");
        File.WriteAllText(path, "Name,Value,Group\n");
        await _window.LoadFileAsync(path);
        await Pause();
        True(Rows().Count == 0 && _grid.Columns.Count == 3, "header-only CSV opens with three headers and zero data rows");
        await ClickHeader(0);
        True(Rows().Count == 0, "clicking a header in an empty grid is safe");
        var last = Header(2);
        _input.Move(last.PointToScreen(new Point(last.Bounds.Width + 40, last.Bounds.Height / 2)));
        _input.Button(true);
        await Task.Delay(30);
        _input.Button(false);
        await Pause();
        True(_grid.Columns.Count == 4 && Rows().Count == 0, "appending a column to a header-only grid keeps it empty");
        await Drag(Header(2), Header(0));
        Equal("Group,Name,Value,Column 4", HeaderNames(), "a header-only grid supports column reordering");
        await Key("s", control: true);
        await WaitUntil(() => File.ReadAllText(path).StartsWith("Group,", StringComparison.Ordinal));
        Equal("Group,Name,Value,Column 4", File.ReadAllText(path).TrimEnd(), "saving a header-only grid writes no phantom record");
        await Key("Return");
        True(Rows().Count == 1 && Rows()[0].Cells.Count == 4, "Enter adds the first data row after a header-only load");
    }

    private static string HeaderNames() => string.Join(',', _grid.Columns.Select(c => ((TextBlock)c.Header!).Text));

    private static async Task CheckReorder()
    {
        await LoadFixture();
        await ClickCell(0, 2);
        await ContextAction("Insert Column Right…", Header(0));
        var dialog = _window.OwnedWindows.Single();
        dialog.GetVisualDescendants().OfType<TextBox>().Single().Text = "Notes";
        await Click(dialog.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "OK")));
        Equal("Name,Notes,Value,Group", HeaderNames(), "insertion uses the right-clicked header as its anchor");
        True(Rows().All(row => row.Cells.Count == 4 && row.Cells[1] == ""), "inserting a middle column shifts cells and fills the new column with blanks");
        await Key("z", control: true);
        Equal("Delta,40,red", string.Join(',', Rows()[0].Cells), "undo restores cells after inserting a middle column");
        await Key("z", control: true, shift: true);
        Equal("Name,Notes,Value,Group", HeaderNames(), "redo restores middle column insertion");
        await Key("z", control: true);

        var filterColumn = _window.FindControl<ComboBox>("FilterColumn")!;
        filterColumn.SelectedIndex = 2;
        await Pause();
        await Drag(Header(2), Header(0));
        Equal("Group,Name,Value", HeaderNames(), "dragging a column moves it ahead of intervening columns");
        Equal("red,Delta,40", string.Join(',', Rows()[0].Cells), "column drag moves the cell values with the header");
        True(filterColumn.SelectedIndex == 3, "column filter follows its field after a drag");
        await Key("z", control: true);
        Equal("Name,Value,Group", HeaderNames(), "undo restores the original column order");
        True(filterColumn.SelectedIndex == 2, "undo moves the column filter back with its field");
        await Key("z", control: true, shift: true);
        Equal("Group,Name,Value", HeaderNames(), "redo reapplies a column drag");

        async Task DragRow(int from, int to)
        {
            await WaitForGridHit(RowHeader(from));
            await Drag(RowHeader(from), RowHeader(to));
        }
        string Order() => string.Join(',', Rows().Select(row => row.Cells[1]));
        await DragRow(0, 3);
        Equal("Alpha,Charlie,Bravo,Delta,Echo,Foxtrot", Order(), "dragging a row number down moves the whole row");
        await Key("z", control: true);
        Equal("Delta,Alpha,Charlie,Bravo,Echo,Foxtrot", Order(), "undo restores the original row order");
        await Key("z", control: true, shift: true);
        Equal("Alpha,Charlie,Bravo,Delta,Echo,Foxtrot", Order(), "redo reapplies a row drag");
        await DragRow(4, 0);
        Equal("Echo,Alpha,Charlie,Bravo,Delta,Foxtrot", Order(), "dragging a row number up inserts before its target");
        await Key("s", control: true);
        var path = Path.Combine(_directory, "fixture.csv");
        await WaitUntil(() => File.ReadAllText(path).StartsWith("Group,", StringComparison.Ordinal));
        Equal("blue,Echo,50", File.ReadLines(path).Skip(1).First(), "CSV save uses the reordered columns and rows");
        filterColumn.SelectedIndex = 0;
    }

    private static DataGridRowHeader RowHeader(int row) => Cell(row, 0).GetVisualAncestors().OfType<DataGridRow>().First()
        .GetVisualDescendants().OfType<DataGridRowHeader>().First();

    private static async Task CheckRowMoves()
    {
        await LoadFixture();
        string Order() => string.Join(',', Rows().Select(row => row.Cells[0]));
        const string initial = "Delta,Alpha,Charlie,Bravo,Echo,Foxtrot";
        var block = Lines("Alpha\t10\tblue", "Charlie\t30\tred", "Bravo\t20\tgreen");
        var overlay = _window.FindControl<Canvas>("RowMoveOverlay")!;
        var line = _window.FindControl<Border>("RowMoveLine")!;
        var label = _window.FindControl<TextBlock>("RowMoveLabel")!;
        static PixelPoint At(int index, double fraction)
        {
            var header = RowHeader(index);
            return header.PointToScreen(new Point(header.Bounds.Width / 2, header.Bounds.Height * fraction));
        }
        async Task StartDrag(int from, int to, double fraction)
        {
            await WaitForGridHit(RowHeader(from));
            _input.Move(At(from, .5));
            await Task.Delay(40);
            _input.Button(true);
            await Task.Delay(50);
            _input.Move(At(to, fraction));
            await Pause();
        }
        async Task Release()
        {
            _input.Button(false);
            await Pause();
        }

        await Click(RowHeader(1));
        Equal("Alpha\t10\tblue", SelectedText(), "clicking the first row number sets the anchor");
        await Click(RowHeader(3), shift: true);
        Equal(block, SelectedText(), "Shift-click selects the whole block before dragging");
        await StartDrag(2, 5, .25);
        Equal(initial, Order(), "drag preview does not change data");
        Equal(block, SelectedText(), "grabbing the middle of a Shift selection keeps all rows");
        True(overlay.IsVisible && !overlay.IsHitTestVisible && line.Bounds.Width > _grid.Bounds.Width * .9,
            "an insertion line spans the table during a move");
        var boundary = RowHeader(5).TranslatePoint(default, overlay)!.Value.Y;
        True(Math.Abs(line.Bounds.Center.Y - boundary) <= 2, "upper half targets the gap above the hovered row");
        Equal("Rows 2–4  →  Rows 3–5", label.Text!, "preview shows final positions after removal of the source");
        _input.Move(At(5, .75));
        await Pause();
        True(Math.Abs(line.Bounds.Center.Y - boundary - RowHeader(5).Bounds.Height) <= 2,
            "lower half targets the gap below the hovered row");
        Equal("Rows 2–4  →  Rows 4–6", label.Text!, "preview follows the pointer to the last gap");
        await Release();
        True(!overlay.IsVisible && Order() == "Delta,Echo,Foxtrot,Alpha,Charlie,Bravo",
            "drop inserts the entire block in order at the previewed position");
        Equal(block, SelectedText(), "all moved rows stay selected");
        await Key("z", control: true);
        True(Order() == initial && SelectedText() == block, "one Undo restores all moved rows and selection");
        await Key("z", control: true, shift: true);
        True(Order() == "Delta,Echo,Foxtrot,Alpha,Charlie,Bravo" && SelectedText() == block,
            "one Redo moves and selects the same rows");
        await StartDrag(5, 0, .25);
        await WaitUntil(() => overlay.IsVisible);
        await Key("Escape");
        await Release();
        True(!overlay.IsVisible && Order() == "Delta,Echo,Foxtrot,Alpha,Charlie,Bravo" && SelectedText() == block,
            "Escape cancels the move and keeps the selection");
        await StartDrag(4, 3, .75);
        True(!overlay.IsVisible, "no insertion marker inside the moving range");
        await Release();
        await Key("z", control: true);
        Equal(initial, Order(), "dropping inside the range adds no Undo entry");

        await Click(RowHeader(3));
        await Key("Up", shift: true);
        await Key("Up", shift: true);
        Equal(block, SelectedText(), "repeated Shift+Up extends whole rows from a fixed anchor");
        await Key("Down", alt: true);
        True(Order() == "Delta,Echo,Alpha,Charlie,Bravo,Foxtrot" && SelectedText() == block,
            "Alt+Down nudges the selected rows together");
        await Key("Up", alt: true);
        Equal(initial, Order(), "Alt+Up moves a block back one position");
        _input.Modifier("Shift_L", true);
        await StartDrag(1, 0, .25);
        await Release();
        _input.Modifier("Shift_L", false);
        True(Order() == "Alpha,Charlie,Bravo,Delta,Echo,Foxtrot" && SelectedText() == block,
            "Shift-dragging a selected header moves a reverse selection to the very top");
        await Key("s", control: true);
        await WaitUntil(() => File.ReadLines(Path.Combine(_directory, "fixture.csv")).Skip(1).First() == "Alpha,10,blue");
        Equal(Order(), string.Join(',', File.ReadLines(Path.Combine(_directory, "fixture.csv")).Skip(1)
            .Select(s => s.Split(',')[0])), "saved CSV preserves the complete moved order");

        await LoadFixture();
        _window.FindControl<TextBox>("FilterBox")!.Text = "red blue";
        _window.FindControl<ComboBox>("FilterMode")!.SelectedIndex = 1;
        await WaitUntil(() => Rows().Count == 4);
        await Click(RowHeader(1));
        await Click(RowHeader(2), shift: true);
        await StartDrag(2, 3, .75);
        await Release();
        Equal("Delta,Echo,Alpha,Charlie", Order(), "drag reorders only the filtered results");
        await Click(_window.FindControl<Button>("ShowAllButton")!);
        Equal("Delta,Echo,Alpha,Bravo,Charlie,Foxtrot", Order(), "hidden rows keep their original file positions");
        await Key("z", control: true);
        Equal(initial, Order(), "Undo after clearing a filter restores all file positions");
        _window.FindControl<ComboBox>("FilterMode")!.SelectedIndex = 0;

        var path = Path.Combine(_directory, "long-rows.csv");
        File.WriteAllText(path, "Name,Value,Group\n" + string.Join('\n', Enumerable.Range(1, 300)
            .Select(i => $"Item{i},{i},g{i}")));
        await _window.LoadFileAsync(path);
        await Pause();
        await WaitForGridHit(RowHeader(1));
        await Click(RowHeader(1));
        await Click(RowHeader(3), shift: true);
        var original = Rows();
        await StartDrag(2, 6, .25);
        var presenter = _grid.GetVisualDescendants().OfType<DataGridRowsPresenter>().First();
        _input.Move(presenter.PointToScreen(new Point(30, presenter.Bounds.Height - 5)));
        await WaitUntil(() => CellInViewport(original[25], 0));
        _input.Move(At(25, .75));
        await WaitUntil(() => label.Text == "Rows 2–4  →  Rows 24–26");
        await Release();
        var moved = Rows();
        True(moved.Skip(23).Take(3).SequenceEqual(original.Skip(1).Take(3)) && moved[26] == original[26],
            "edge scrolling keeps the original block and commits at the previewed gap");
        True(CellInViewport(original[1], 0) && CellInViewport(original[3], 0),
            "the whole moved block is visible after scrolling and dropping");
        await Key("z", control: true);
        True(Rows().SequenceEqual(original) && CellInViewport(original[1], 0),
            "Undo after a long drag restores the source order and brings it back into view");
    }

    private static async Task CheckHeaderRename()
    {
        await LoadFixture();
        await ClickCell(0, 0);
        var label = (TextBlock)_grid.Columns[1].Header!;
        await Click(label);
        await Click(label);
        var dialog = _window.OwnedWindows.Single();
        True(dialog.Title == "Rename Column", "double click opens rename dialog");
        var box = dialog.GetVisualDescendants().OfType<TextBox>().Single();
        Equal("Value", box.Text!, "rename targets clicked header rather than selected cell");
        box.Text = "Amount";
        await Click(dialog.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "OK")));
        True(((TextBlock)_grid.Columns[1].Header!).Text!.Contains("Amount"), "rename updates column heading");
        await Key("z", control: true);
        True(((TextBlock)_grid.Columns[1].Header!).Text!.Contains("Value"), "header rename supports undo");
        await Task.Delay(600);
        label = (TextBlock)_grid.Columns[2].Header!;
        await Click(label);
        await Click(label);
        dialog = _window.OwnedWindows.Single();
        await Click(dialog.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Cancel")));
        True(((TextBlock)_grid.Columns[2].Header!).Text!.Contains("Group"), "cancel keeps original header");
        await Task.Delay(600);
        await ClickHeader(0);
        Equal("Alpha", Rows()[0].Cells[0], "single click still sorts ascending");
    }

    private static async Task CheckSummary()
    {
        await LoadFixture();
        True(_window.Icon != null, "window icon loads from embedded asset");
        await ClickCell(0, 1);
        await ClickCell(2, 1, shift: true);
        string Summary() => _window.FindControl<TextBlock>("SelectionSummary")!.Text!;
        Equal("Numbers: 3 · Sum: 80 · Average: 26.6666666666667", Summary(), "selected numeric range sum and average");
        await ClickCell(2, 2, shift: true);
        Equal("Numbers: 3 · Sum: 80 · Average: 26.6666666666667", Summary(), "text cells excluded from average");
        await Key("Delete");
        Equal("Numbers: 0 · Sum: 0 · Average: —", Summary(), "cleared cells have no numeric average");
        await Key("z", control: true);
        Equal("Numbers: 3 · Sum: 80 · Average: 26.6666666666667", Summary(), "undo recalculates summary");
        await ClickCell(0, 1);
        PasteText("-2.5");
        Equal("Numbers: 1 · Sum: -2.5 · Average: -2.5", Summary(), "paste recalculates negative decimal");
        await LoadFixture();
        True(!_window.FindControl<TextBlock>("SelectionSummary")!.IsVisible, "reloading clears summary");
    }

    private static async Task CheckReload()
    {
        await LoadFixture();
        var path = Path.Combine(_directory, "fixture.csv");
        File.WriteAllText(path, Fixture.Replace("Delta", "Disk"));
        var binding = _window.KeyBindings.Single(b => b.Gesture.Key == Avalonia.Input.Key.R && b.Gesture.KeyModifiers == KeyModifiers.Control);
        binding.Command!.Execute(null);
        await Task.Delay(500);
        Equal("Disk", Rows()[0].Cells[0], "reload shortcut reads changed disk contents");
        await ClickCell(0, 0);
        PasteText("Unsaved");
        var reload = (Task)typeof(MainWindow).GetMethod("ReopenAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(_window, new object?[] { null })!;
        await Pause();
        var dialog = _window.OwnedWindows.Single();
        True(dialog.Title == "Reopen file", "dirty reload prompts before discarding");
        dialog.Close("Cancel");
        await reload;
        True(Rows().Any(r => r.Cells[0] == "Unsaved"), "cancel preserves edits");
        reload = (Task)typeof(MainWindow).GetMethod("ReopenAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(_window, new object?[] { null })!;
        await Pause();
        _window.OwnedWindows.Single().Close("Reopen");
        await reload;
        Equal("Disk", Rows()[0].Cells[0], "confirmed reload restores disk contents");
    }

    private static async Task RunChecks()
    {
        await CheckHeaderOnly();
        await CheckReorder();
        await CheckRowMoves();
        await LoadFixture();
        await ClickCell(1, 1);
        Equal("10", SelectedText(), "single click selects one cell, not the row");

        await ClickCell(4, 1, shift: true);
        Equal(Lines("10", "30", "20", "50"), SelectedText(), "Shift-click selects a column interval from the anchor");
        await ClickCell(2, 2, shift: true);
        Equal(Lines("10\tblue", "30\tred"), SelectedText(), "Shift-click preserves anchor and resizes the rectangle");

        await Drag(Cell(0, 0), Cell(2, 1));
        Equal(Lines("Delta\t40", "Alpha\t10", "Charlie\t30"), SelectedText(), "mouse drag selects a rectangle across rows and columns");
        await Drag(Cell(4, 2), Cell(2, 1));
        Equal(Lines("30\tred", "20\tgreen", "50\tblue"), SelectedText(), "reverse drag normalizes rectangle bounds");

        await ClickCell(1, 1);
        await Key("Down", control: true, shift: true);
        Equal(Lines("10", "30", "20", "50", "60"), SelectedText(), "Ctrl+Shift+Down extends only the current column");
        await Key("Up", control: true, shift: true);
        Equal(Lines("40", "10"), SelectedText(), "Ctrl+Shift+Up preserves the range anchor");

        await ClickCell(2, 1);
        await Key("space", control: true);
        Equal(Lines("40", "10", "30", "20", "50", "60"), SelectedText(), "Ctrl+Space selects the whole visible column");
        await Key("space", shift: true);
        Equal("Charlie\t30\tred", SelectedText(), "Shift+Space selects the active row");

        await ClickCell(1, 1);
        await ClickCell(2, 2, shift: true);
        await Key("Delete");
        var rows = Rows();
        True(rows.Count == 6 && rows[1].Cells[0] == "Alpha" && rows[1].Cells[1] == "" && rows[1].Cells[2] == "" &&
             rows[2].Cells[1] == "" && rows[2].Cells[2] == "" && rows[3].Cells[1] == "20",
            "Delete clears selected cells without deleting rows or neighboring values");
        await Key("z", control: true);
        Equal("10\tblue", string.Join('\t', Rows()[1].Cells.Skip(1)), "Undo restores cleared cells");

        await ClickCell(1, 1);
        await ClickCell(2, 2, shift: true);
        await Click(_window.FindControl<Button>("DeleteRowsButton")!);
        Equal(Lines("Delta", "Bravo", "Echo", "Foxtrot"), Lines(Rows().Select(r => r.Cells[0]).ToArray()),
            "Delete Rows removes the rows intersecting the selected cells");
        await Key("z", control: true);
        True(Rows().Count == 6 && Rows()[1].Cells[0] == "Alpha" && Rows()[2].Cells[0] == "Charlie",
            "Undo restores deleted rows at their original positions");

        await ClickHeader(0);
        await WaitUntil(() => Rows()[0].Cells[0] == "Alpha");
        Equal(Lines("Alpha", "Bravo", "Charlie", "Delta", "Echo", "Foxtrot"), Lines(Rows().Select(r => r.Cells[0]).ToArray()),
            "first header click sorts A to Z");
        await Task.Delay(600);
        await ClickHeader(0);
        await WaitUntil(() => Rows()[0].Cells[0] == "Foxtrot");
        Equal(Lines("Foxtrot", "Echo", "Delta", "Charlie", "Bravo", "Alpha"), Lines(Rows().Select(r => r.Cells[0]).ToArray()),
            "second header click sorts Z to A");

        await LoadFixture();
        await ClickCell(1, 2);
        await Click(_window.FindControl<Button>("FindDuplicatesButton")!);
        Equal(Lines("Delta", "Alpha", "Charlie", "Echo"), Lines(Rows().Select(r => r.Cells[0]).ToArray()),
            "Find Duplicates shows repeated current-column values even when complete rows differ");
        var duplicateBrush = (_grid.Columns[2].GetCellContent(Rows()[0]) as Border)!.Background;
        True(duplicateBrush != null && Rows().All(r => (_grid.Columns[2].GetCellContent(r) as Border)!.Background != null) &&
             (_grid.Columns[1].GetCellContent(Rows()[0]) as Border)!.Background == null,
            "duplicate results visibly highlight every repeated cell in the target column only");
        True(_window.FindControl<TextBlock>("StatusText")!.Text!.Contains("2"), "duplicate result describes duplicate groups");
        await ClickCell(0, 2);
        True(!Equals(duplicateBrush, (_grid.Columns[2].GetCellContent(Rows()[0]) as Border)!.Background),
            "a selected duplicate remains visually distinct from an unselected duplicate");
        await Click(_window.FindControl<Button>("DeleteRowsButton")!);
        Equal(Lines("Alpha", "Echo"), Lines(Rows().Select(r => r.Cells[0]).ToArray()),
            "deleting a duplicate hides its now-unique partner without deleting that partner");
        await Key("z", control: true);
        True(Rows().Count == 4, "Undo restores duplicate groups after row deletion");
        await Click(_window.FindControl<Button>("ShowAllButton")!);
        True(Rows().Count == 6, "Show All restores every row after duplicate filtering");
        True((_grid.Columns[2].GetCellContent(Rows()[0]) as Border)!.Background == null,
            "Show All clears duplicate highlighting as well as the duplicate filter");
        await ClickCell(0, 0);
        await Click(_window.FindControl<Button>("FindDuplicatesButton")!);
        True(Rows().Count == 6 && _window.FindControl<TextBlock>("StatusText")!.Text!.Contains("No duplicate", StringComparison.OrdinalIgnoreCase),
            "unique column reports no duplicates and leaves rows visible");

        await LoadFixture();
        var headerRow = Cell(1, 0).GetVisualAncestors().OfType<DataGridRow>().First();
        await Click(headerRow.GetVisualDescendants().OfType<DataGridRowHeader>().First());
        Equal("Alpha\t10\tblue", SelectedText(), "row-number click selects all cells in that row");
        var laterRow = Cell(3, 0).GetVisualAncestors().OfType<DataGridRow>().First();
        await Click(laterRow.GetVisualDescendants().OfType<DataGridRowHeader>().First(), shift: true);
        Equal(Lines("Alpha\t10\tblue", "Charlie\t30\tred", "Bravo\t20\tgreen"), SelectedText(),
            "Shift-click on row numbers selects a row interval");
        await Key("Delete", control: true);
        Equal(Lines("Delta", "Echo", "Foxtrot"), Lines(Rows().Select(r => r.Cells[0]).ToArray()),
            "Ctrl+Delete deletes selected rows exactly once");
        await Key("z", control: true);
        True(Rows().Count == 6, "Undo restores rows deleted by keyboard");

        await ClickCell(1, 1);
        await Key("F2");
        await Key("a", control: true);
        await Key("7");
        await Key("7");
        await Key("Return");
        Equal("77", Rows()[1].Cells[1], "F2 edits the selected cell and Enter commits");
        await Key("z", control: true);
        Equal("10", Rows()[1].Cells[1], "Undo restores an edited cell");
        await ClickCell(0, 0);
        await Key("q");
        await Key("Return");
        Equal("q", Rows()[0].Cells[0], "typing replaces a selected cell and commits");
        await Key("z", control: true);
        Equal("Delta", Rows()[0].Cells[0], "Undo restores typed replacement");

        await ClickCell(1, 1);
        await ClickCell(2, 2, shift: true);
        await Key("a");
        await Key("b");
        await Key("Return");
        True(Rows()[1].Cells.Skip(1).All(v => v == "ab") && Rows()[2].Cells.Skip(1).All(v => v == "ab") &&
             Rows()[1].Cells[0] == "Alpha" && Rows()[3].Cells[1] == "20",
            "typing a new value fills every selected cell without appending old text or changing neighbors");
        await Key("z", control: true);
        True(Rows()[1].Cells[1] == "10" && Rows()[1].Cells[2] == "blue" &&
             Rows()[2].Cells[1] == "30" && Rows()[2].Cells[2] == "red",
            "one Undo restores the different original values of all typed-over cells");
        await Key("z", control: true, shift: true);
        True(Rows()[1].Cells.Skip(1).All(v => v == "ab") && Rows()[2].Cells.Skip(1).All(v => v == "ab"),
            "Redo fills the same selected cells as one operation");
        await Key("z", control: true);
        await ClickCell(1, 1);
        await ClickCell(2, 2, shift: true);
        await Key("q");
        await Key("Escape");
        True(Rows()[1].Cells[1] == "10" && Rows()[1].Cells[2] == "blue" &&
             Rows()[2].Cells[1] == "30" && Rows()[2].Cells[2] == "red",
            "Escape cancels typing over a range without changing any selected cell");
        await ClickCell(2, 1);
        await Key("space", control: true);
        await Key("9");
        await Key("8");
        await Key("Return");
        True(Rows().All(r => r.Cells[1] == "98") && Rows()[0].Cells[0] == "Delta",
            "typing after selecting a whole column replaces all visible cells in that column");
        await Key("z", control: true);
        Equal(Lines("40", "10", "30", "20", "50", "60"), Lines(Rows().Select(r => r.Cells[1]).ToArray()),
            "one Undo restores a typed-over whole column");

        await ClickCell(1, 1);
        await ClickCell(2, 2, shift: true);
        var copied = SelectedText();
        await _window.Clipboard!.SetTextAsync("baseline");
        bool clipboardAvailable = await _window.Clipboard.GetTextAsync() == "baseline";
        if (clipboardAvailable)
        {
            await Key("c", control: true);
            Equal(Lines("10\tblue", "30\tred"), await _window.Clipboard.GetTextAsync() ?? "<null>",
                "native clipboard receives only the rectangular cell selection");
        }
        else Console.WriteLine("SKIP native clipboard roundtrip: direct platform SetText/GetText fails on this display.");
        await ClickCell(3, 1);
        if (clipboardAvailable) await Key("v", control: true);
        else typeof(MainWindow).GetMethod("PasteCellsText", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(_window, new object[] { copied });
        Equal("10\tblue", string.Join('\t', Rows()[3].Cells.Skip(1)), "paste inserts clipboard rectangle at selected cell");
        Equal("30\tred", string.Join('\t', Rows()[4].Cells.Skip(1)), "paste preserves all rows of the copied rectangle");
        await Key("z", control: true);
        Equal("20\tgreen", string.Join('\t', Rows()[3].Cells.Skip(1)), "Undo restores overwritten paste values");

        await CheckPasteGrowsTable();

        var filter = _window.FindControl<TextBox>("FilterBox")!;
        await Click(filter);
        await Key("a");
        await WaitUntil(() => Rows().Count == 4);
        await ClickCell(0, 1);
        await Key("space", control: true);
        Equal(Lines("40", "10", "30", "20"), SelectedText(), "whole-column selection respects the visible filtered rows");
        await Click(_window.FindControl<Button>("ShowAllButton")!);

        await CheckScopedFindReplace();
        await CheckSelectedTransforms();
        await CheckProfileFill();

        var largePath = Path.Combine(_directory, "long.csv");
        File.WriteAllText(largePath, "Name,Value,Group\n" + string.Join('\n', Enumerable.Range(0, 200).Select(i => $"Item{i},{i},g{i}")));
        await _window.LoadFileAsync(largePath);
        await Pause();
        var presenter = _grid.GetVisualDescendants().OfType<DataGridRowsPresenter>().First();
        var start = Cell(0, 1).PointToScreen(new Point(20, 12));
        var beyond = presenter.PointToScreen(new Point(200, presenter.Bounds.Height + 12));
        _input.Move(start);
        await Pause();
        _input.Button(true);
        await Task.Delay(150);
        _input.Move(beyond);
        await Task.Delay(900);
        _input.Button(false);
        await Pause();
        True(SelectedText().Split(Environment.NewLine).Length > 20, "dragging below the viewport scrolls and extends the cell range");
        await Key("Home", control: true);
        await Pause();
        await ClickCell(1, 1);
        await Key("BackSpace", control: true);
        True(Rows().Count == 199 && Rows()[1].Cells[0] == "Item2", "Ctrl+Backspace deletes a row once despite the menu shortcut");
        await Key("z", control: true);
        True(Rows().Count == 200, "Undo restores the Ctrl+Backspace deletion");
        await CheckPasteViewport();
        await CheckMultipleDocuments();
    }

    private static MainWindow[] Documents() => ((IClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!)
        .Windows.OfType<MainWindow>().ToArray();

    private static List<Row> Rows(MainWindow window) => window.FindControl<DataGrid>("Table")!.ItemsSource!.Cast<Row>().ToList();

    private static string[] CreateDocuments(string prefix, int count) => Enumerable.Range(0, count).Select(index =>
    {
        var name = $"{prefix} document {index}";
        var path = Path.Combine(_directory, name + ".csv");
        File.WriteAllText(path, $"Name,Value,Group\n{name},{101 + index},group\n");
        return path;
    }).ToArray();

    private static MainWindow Document(string path) => Documents().Single(w => w.Title == Path.GetFileName(path));

    private static bool DocumentsLoaded(IEnumerable<string> paths) => paths.All(path =>
        Documents().Any(w => w.Title == Path.GetFileName(path) &&
            Rows(w).FirstOrDefault()?.Cells[0] == Path.GetFileNameWithoutExtension(path)));

    private static NativeMenu WindowMenu(MainWindow window) => NativeMenu.GetMenu(window)!.Items.OfType<NativeMenuItem>()
        .Single(item => item.Header == "Window").Menu!;

    private static async Task CheckStartupDocuments(string[] paths)
    {
        await WaitUntil(() => DocumentsLoaded(paths));
        True(Documents().Length == paths.Length, "startup opens every command-line CSV in its own window");
        True(paths.All(path => Rows(Document(path)).Count == 1 && Rows(Document(path))[0].Cells[0] == Path.GetFileNameWithoutExtension(path)),
            "simultaneous startup loads preserve each CSV's own content");
        True(Documents().All(w => WindowMenu(w).Items.OfType<NativeMenuItem>().Select(item => item.Header)
            .OrderBy(h => h).SequenceEqual(paths.Select(Path.GetFileName).OrderBy(h => h))),
            "every Window menu lists all the open CSV documents");
        foreach (var document in Documents().Where(w => w != _window)) document.Close();
        await Pause();
        True(Documents().Length == 1 && WindowMenu(_window).Items.Count == 1,
            "closing a document removes its Window menu entry without closing the remaining document");
        _window.Activate();
        await Pause();
    }

    private static async Task CheckMultipleDocuments()
    {
        var original = _window;
        string originalValue = Rows(original)[0].Cells[0];
        var blank = new MainWindow();
        blank.Show();
        var paths = CreateDocuments("batch", 2);
        int before = Documents().Length;
        MainWindow.OpenInBestWindow(paths[0]);
        MainWindow.OpenInBestWindow(paths[1]);
        MainWindow.OpenInBestWindow(Path.Combine(_directory, ".", Path.GetFileName(paths[0])));
        True(Documents().Length == before + 1,
            "batch opening reserves the empty window immediately and coalesces duplicate pending paths");
        await WaitUntil(() => DocumentsLoaded(paths));
        var first = Document(paths[0]);
        var second = Document(paths[1]);
        True(first == blank && first != second, "only the first batch file reuses an empty window");
        True(Rows(first)[0].Cells[0] == "batch document 0" && Rows(second)[0].Cells[0] == "batch document 1" &&
             Rows(original)[0].Cells[0] == originalValue, "opening multiple CSVs preserves all three documents independently");
        second.WindowState = WindowState.Minimized;
        var entry = WindowMenu(first).Items.OfType<NativeMenuItem>().Single(item => item.Header == second.Title);
        entry.Command!.Execute(null);
        await Pause();
        True(second.WindowState == WindowState.Normal && Documents().Length == before + 1,
            "the Window menu restores the selected document without creating another window");

        _window = first;
        _grid = first.FindControl<DataGrid>("Table")!;
        first.Activate();
        await Pause();
        await ClickCell(0, 1);
        await Key("9");
        // Enter on the last row also inserts a row; isolate the edit's Undo entry here.
        await Key("Tab");
        True(Rows(first)[0].Cells[1] == "9" && Rows(second)[0].Cells[1] == "102",
            "native editing changes only the active CSV window");
        MainWindow.OpenInBestWindow(paths[0]);
        await Pause();
        True(Documents().Length == before + 1 && Rows(first)[0].Cells[1] == "9",
            "opening an already-open CSV focuses it and preserves unsaved edits");
        await Key("z", control: true);
        True(Rows(first)[0].Cells[1] == "101" && Rows(second)[0].Cells[1] == "102",
            "Undo history belongs to its document window");

        var unsaved = new MainWindow();
        unsaved.Show();
        _window = unsaved;
        _grid = unsaved.FindControl<DataGrid>("Table")!;
        unsaved.Activate();
        await Pause();
        await ClickCell(0, 0);
        await Key("q");
        await Key("Tab");
        var extraPath = CreateDocuments("extra", 1)[0];
        int withUnsaved = Documents().Length;
        MainWindow.OpenInBestWindow(extraPath);
        await WaitUntil(() => DocumentsLoaded(new[] { extraPath }));
        True(Documents().Length == withUnsaved + 1 && Rows(unsaved)[0].Cells[0] == "q",
            "opening another CSV never replaces an unsaved new document");

        typeof(MainWindow).GetField("_forceClose", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(original, true);
        original.Close();
        await Pause();
        True(Documents().Contains(first) && Documents().Contains(second) && Rows(second)[0].Cells[0] == "batch document 1",
            "closing the original application window leaves the other CSV windows usable");
        True(Documents().All(w => WindowMenu(w).Items.Count == Documents().Length),
            "document menus stay synchronized after opening, editing, and closing windows");
        _window = second;
        _grid = second.FindControl<DataGrid>("Table")!;
        second.Activate();
        await Pause();
    }

    private static async Task CheckScopedFindReplace()
    {
        var path = Path.Combine(_directory, "search-scope.csv");
        File.WriteAllText(path, "Name,Value,Group\nFirst,red,red\nSecond,red,red\nThird,red,red\nFourth,red,red\n");
        await _window.LoadFileAsync(path);
        await Pause();
        await ClickCell(1, 2);
        await ClickCell(2, 2, shift: true);
        await Key("f", control: true, alt: true);
        var find = ((IClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!).Windows
            .OfType<FindReplaceWindow>().Single();
        T Named<T>(string name) where T : Control => find.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
        Button Button(string label) => find.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, label));
        string Status() => Named<TextBlock>("SearchStatus").Text ?? "";
        await Key("r");
        await Key("e");
        await Key("d");
        await Click(Named<ComboBox>("SearchScope"));
        await Key("Down");
        await Key("Down");
        await Key("Return");
        True(Named<ComboBox>("SearchScope").SelectedIndex == 2, "scope dropdown selects Selected cells through keyboard input");
        await Click(Button("Count"));
        Equal("2 matching cells.", Status(), "selected-cell search excludes matching neighboring columns and rows");
        await Click(Button("Find Next"));
        Equal("red", SelectedText(), "Find Next moves the cell cursor within the captured selection");
        True(Status().Contains("row 2"), "selected search wraps from its original last cell to its first match");
        await Click(Button("Count"));
        Equal("2 matching cells.", Status(), "finding a single match does not shrink the captured search region");
        await Click(Button("Find Next"));
        True(Status().Contains("row 3"), "repeated Find Next visits the next cell in the captured selection");
        await Click(Button("Find Next"));
        True(Status().Contains("row 2"), "Find Next wraps only within the captured selection");
        await Click(Named<TextBox>("ReplaceText"));
        await Key("x");
        await Click(Button("Replace"));
        True(Rows()[1].Cells[2] == "x" && Rows()[2].Cells[2] == "red" && Rows()[1].Cells[1] == "red",
            "Replace changes one matching selected cell and preserves its neighboring values");
        await ClickCell(0, 0);
        await Key("z", control: true);
        Equal("red", Rows()[1].Cells[2], "Undo restores a scoped single replacement");
        await Click(Button("Replace All"));
        Equal("Replaced in 2 cells.", Status(), "Replace All uses the captured region after cursor and grid selection changes");
        True(Rows()[0].Cells[2] == "red" && Rows()[1].Cells[2] == "x" && Rows()[2].Cells[2] == "x" &&
             Rows()[3].Cells[2] == "red" && Rows().All(r => r.Cells[1] == "red"),
            "scoped Replace All preserves every unselected row and column");
        await ClickCell(0, 0);
        await Key("z", control: true);
        True(Rows().All(r => r.Cells[2] == "red"), "one Undo restores every scoped replacement");
        await Key("z", control: true, shift: true);
        True(Rows()[1].Cells[2] == "x" && Rows()[2].Cells[2] == "x" && Rows()[0].Cells[2] == "red",
            "Redo reapplies only the captured cell changes");
        await Key("z", control: true);

        // Captured row identities remain meaningful when sorting changes their visible positions.
        await ClickHeader(0);
        await WaitUntil(() => Rows()[1].Cells[0] == "Fourth");
        await Click(Button("Replace All"));
        True(Rows().All(r => r.Cells[2] == (r.Cells[0] is "Second" or "Third" ? "x" : "red")),
            "sorting does not redirect a captured selection to different records");
        await ClickCell(0, 0);
        await Key("z", control: true);

        var filter = _window.FindControl<TextBox>("FilterBox")!;
        await Click(filter);
        foreach (char c in "Second") await Key(char.ToLowerInvariant(c).ToString());
        await WaitUntil(() => Rows().Count == 1);
        await Click(Button("Count"));
        Equal("1 matching cell.", Status(), "selected search intersects its captured region with currently visible rows");
        await Click(Button("Replace All"));
        Equal("Replaced in 1 cell.", Status(), "selected replacement does not change captured rows hidden by a filter");
        await Click(_window.FindControl<Button>("ShowAllButton")!);
        True(Rows().Single(r => r.Cells[0] == "Second").Cells[2] == "x" &&
             Rows().Single(r => r.Cells[0] == "Third").Cells[2] == "red",
            "a hidden matching record remains unchanged after scoped replacement");

        await _window.LoadFileAsync(path);
        await Pause();
        await Click(Button("Replace All"));
        True(Status().Contains("table changed") && Rows().All(r => r.Cells[2] == "red"),
            "a captured region from an old document is rejected without changing data");
        await Click(Named<Button>("UseSelection"));
        await Click(Button("Replace All"));
        True(Status().Contains("Select cells") && Rows().All(r => r.Cells[2] == "red"),
            "an empty selected scope never falls back to replacing the whole table");
        await ClickCell(0, 2);
        await Click(Named<Button>("UseSelection"));
        await Click(Button("Count"));
        Equal("1 matching cell.", Status(), "Use current selection explicitly captures a new search region");

        await ClickCell(0, 1);
        await Click(Named<ComboBox>("SearchScope"));
        await Key("Home");
        await Key("Down");
        await Key("Return");
        await Click(Button("Replace All"));
        True(Rows().All(r => r.Cells[1] == "x" && r.Cells[2] == "red"),
            "current-column replacement remains limited to the current visible column");
        await Click(Named<ComboBox>("SearchScope"));
        await Key("Home");
        await Key("Return");
        await Click(Button("Count"));
        Equal("4 matching cells.", Status(), "visible-cell search remains available independently of the captured selection");
        find.Close();
        await Pause();
    }

    private static async Task CheckSelectedTransforms()
    {
        var path = Path.Combine(_directory, "transform-scope.csv");
        File.WriteAllText(path, "Name,Value,Group\nFirst, untouched , untouched \nSecond, keep , red \nThird, keep , blue \nFourth, untouched , untouched \n");
        await _window.LoadFileAsync(path);
        await Pause();
        await ClickCell(1, 2);
        await ClickCell(2, 2, shift: true);
        await ContextAction("Trim Selected Cells", Cell(2, 2));
        True(Rows()[1].Cells[2] == "red" && Rows()[2].Cells[2] == "blue" &&
             Rows()[1].Cells[1] == " keep " && Rows()[0].Cells[2] == " untouched ",
            "context-menu trim changes only the selected rectangle");
        await ContextAction("UPPERCASE Selected Cells", Cell(2, 2));
        True(Rows()[1].Cells[2] == "RED" && Rows()[2].Cells[2] == "BLUE" && Rows()[1].Cells[1] == " keep ",
            "context-menu uppercase preserves selection and unselected values");
        await Key("z", control: true);
        True(Rows()[1].Cells[2] == "red" && Rows()[2].Cells[2] == "blue", "one Undo restores a selected-cell transformation");
        await Key("z", control: true, shift: true);
        True(Rows()[1].Cells[2] == "RED" && Rows()[2].Cells[2] == "BLUE", "Redo restores the whole selected-cell transformation");
        await ContextAction("lowercase Selected Cells", Cell(2, 2));
        True(Rows()[1].Cells[2] == "red" && Rows()[2].Cells[2] == "blue", "context-menu lowercase applies to the retained rectangle");

        var filter = _window.FindControl<TextBox>("FilterBox")!;
        await Click(filter);
        foreach (char c in "blue") await Key(c.ToString());
        await WaitUntil(() => Rows().Count == 1);
        await ClickCell(0, 2);
        await Key("Delete");
        await WaitUntil(() => Rows().Count == 0);
        True(Rows().Count == 0, "clearing selected cells refreshes active search results");
        await Key("z", control: true);
        await WaitUntil(() => Rows().Count == 1);
        Equal("blue", Rows()[0].Cells[2], "Undo restores a changed cell and its matching filtered row");
        await Click(_window.FindControl<Button>("ShowAllButton")!);
        True(Rows().Count == 4 && Rows()[1].Cells[2] == "red" && Rows()[0].Cells[2] == " untouched ",
            "filtering and clearing leave every unselected record unchanged");
    }

    private static void PasteText(string text) =>
        typeof(MainWindow).GetMethod("PasteCellsText", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(_window, new object[] { text });

    private static async Task CheckPasteViewport()
    {
        var path = Path.Combine(_directory, "paste-viewport.csv");
        const int rowCount = 300, columnCount = 16;
        File.WriteAllText(path, string.Join(',', Enumerable.Range(0, columnCount).Select(c => $"Field{c}")) + "\n" +
            string.Join('\n', Enumerable.Range(0, rowCount).Select(r =>
                string.Join(',', Enumerable.Range(0, columnCount).Select(c => $"value-{r}-{c}")))));

        foreach (var (column, block, addedRows, addedColumns, label) in new[]
        {
            (0, "p1\np2\n", 1, 0, "row growth"),
            (columnCount - 1, "p1\tq1", 0, 1, "column growth"),
            (columnCount - 1, "p1\tq1\np2\tq2\n", 1, 1, "row and column growth"),
            (0, string.Join('\n', Enumerable.Range(1, 80).Select(i => $"p{i}")), 79, 0, "large block"),
            (0, "p1", 0, 0, "overwrite")
        })
        {
            await _window.LoadFileAsync(path);
            await Pause();
            await WaitForGridHit(Cell(0, 0));
            await ClickCell(0, 0);
            await Key("Down", control: true);
            if (column > 0) await Key("End");
            Equal($"value-299-{column}", SelectedText(), $"{label}: navigate to the bottom paste target");
            await WaitUntil(() => _grid.Columns[column].GetCellContent(Rows()[rowCount - 1]) != null);
            await WaitForGridHit(Cell(rowCount - 1, column));
            var anchor = Rows()[rowCount - 1];
            PasteText(block);
            await Pause();
            True(Rows().Count == rowCount + addedRows && _grid.Columns.Count == columnCount + addedColumns,
                $"{label}: paste grows only the required rows and columns");
            True(anchor.Cells[column] == "p1", $"{label}: paste starts at the selected bottom row");
            True(CellInViewport(anchor, column),
                $"{label}: pasted bottom cell stays visible instead of jumping to the top");
            await Key("z", control: true);
            True(Rows().Count == rowCount && _grid.Columns.Count == columnCount && anchor.Cells[column] == $"value-299-{column}",
                $"{label}: one Undo restores table dimensions and overwritten values");
            await Key("z", control: true, shift: true);
            True(Rows().Count == rowCount + addedRows && _grid.Columns.Count == columnCount + addedColumns && anchor.Cells[column] == "p1",
                $"{label}: Redo restores the paste");
        }

        // Exercise synchronous filtering and the background path (20,000+ document rows).
        foreach (int count in new[] { 300, 20_000 })
        {
            File.WriteAllText(path, "Name,Value,Group\n" + string.Join('\n', Enumerable.Range(0, count)
                .Select(i => $"Item{i},{i},{(i % 2 == 0 ? "keep" : "hide")}")));
            await _window.LoadFileAsync(path);
            _window.FindControl<TextBox>("FilterBox")!.Text = "keep";
            await WaitUntil(() => Rows().Count == count / 2);
            await WaitForGridHit(Cell(0, 2));
            await ClickCell(0, 2);
            await Key("Down", control: true);
            var anchor = Rows()[^1];
            const string block = "keep\tq1\nkeep\tq2";
            PasteText(block);
            await WaitUntil(() => Rows().Count == count / 2 + 1 && SelectedText() == Lines("keep\tq1", "keep\tq2"));
            True(CellInViewport(anchor, 2), $"{count}-row filtered paste keeps its destination visible after refresh");
            True(_grid.Columns.Count == 4 && anchor.Cells[3] == "q1" && Rows()[^1].Cells[3] == "q2",
                $"{count}-row filtered paste selects the complete grown block");
            await Key("z", control: true);
            await WaitUntil(() => Rows().Count == count / 2 && _grid.Columns.Count == 3);
            True(anchor.Cells.Count == 3 && anchor.Cells[2] == "keep", $"{count}-row filtered paste undoes in one step");
        }
    }

    private static bool CellInViewport(Row row, int column)
    {
        var content = _grid.Columns[column].GetCellContent(row);
        if (content == null || !content.IsEffectivelyVisible) return false;
        var presenter = _grid.GetVisualDescendants().OfType<DataGridRowsPresenter>().First();
        var point = content.TranslatePoint(new Point(content.Bounds.Width / 2, content.Bounds.Height / 2), presenter);
        return point.HasValue && new Rect(presenter.Bounds.Size).Contains(point.Value);
    }

    private static async Task CheckPasteGrowsTable()
    {
        // Six rows, three columns: paste eight rows of two values starting at row 4, column 2 (Group).
        await ClickCell(4, 2);
        var block = string.Join("\n", Enumerable.Range(1, 8).Select(i => $"p{i}\tq{i}")) + "\n";
        PasteText(block);
        await Pause();
        Equal("12", Rows().Count.ToString(), "pasting past the last row adds the rows it needs (trailing newline ignored)");
        Equal("Name,Value,Group,Column 4", string.Join(',', _grid.Columns.Select(c => c.Header is TextBlock t ? t.Text : c.Header?.ToString())),
            "pasting past the last column adds a column");
        Equal("p1\tq1", string.Join('\t', Rows()[4].Cells.Skip(2)), "pasted block starts at the selected cell");
        Equal("p8\tq8", string.Join('\t', Rows()[11].Cells.Skip(2)), "the last pasted row lands in a new row");
        Equal("Delta,40,red,", string.Join(',', Rows()[0].Cells), "rows above the paste only gain an empty cell");
        Equal(string.Join(Environment.NewLine, Enumerable.Range(1, 8).Select(i => $"p{i}\tq{i}")), SelectedText(),
            "the grown paste is selected afterwards");
        await Key("z", control: true);
        await Pause();
        Equal("6", Rows().Count.ToString(), "one Undo removes the rows added by the paste");
        Equal("3", _grid.Columns.Count.ToString(), "the same Undo removes the added column");
        Equal("Echo,50,blue", string.Join(',', Rows()[4].Cells), "Undo restores values under the grown paste");

        // One copied row with a taller selection: the row repeats down every selected row.
        await ClickCell(1, 0);
        await ClickCell(4, 0, shift: true);
        PasteText("X\tY\n");
        await Pause();
        True(Enumerable.Range(1, 4).All(i => Rows()[i].Cells[0] == "X" && Rows()[i].Cells[1] == "Y"),
            "one copied row fills every selected row, spreading right as wide as the row");
        Equal("Delta,40", string.Join(',', Rows()[0].Cells.Take(2)), "rows above the selection are untouched");
        Equal("Foxtrot,60", string.Join(',', Rows()[5].Cells.Take(2)), "rows below the selection are untouched");
        Equal("6", Rows().Count.ToString(), "a repeated paste inside the table adds no rows");
        await Key("z", control: true);
        await Pause();
        Equal("Alpha,10", string.Join(',', Rows()[1].Cells.Take(2)), "one Undo restores a repeated paste");
    }

    private static async Task CheckProfileFill()
    {
        var headers = "PROFILE_NAME;EMAIL;PHONE;SHIPPING_FIRST_NAME;SHIPPING_LAST_NAME;SHIPPING_ADDRESS;SHIPPING_ADDRESS_2;SHIPPING_CITY;SHIPPING_ZIP;SHIPPING_STATE;SHIPPING_COUNTRY;BILLING_FIRST_NAME;BILLING_LAST_NAME;BILLING_ADDRESS;BILLING_ADDRESS_2;BILLING_CITY;BILLING_ZIP;BILLING_STATE;BILLING_COUNTRY;BILLING_SAME_AS_SHIPPING;CARD_HOLDER_NAME;CARD_TYPE;CARD_NUMBER;CARD_MONTH;CARD_YEAR;CARD_CVV;ONE_CHECKOUT_PER_PROFILE";
        var path = Path.Combine(_directory, "profiles.csv");
        File.WriteAllText(path, headers + "\n;00-stale.tonics@icloud.com" + new string(';', 25) + "\n;01guided.trophy@icloud.com" + new string(';', 25) + "\n");
        await _window.LoadFileAsync(path);
        await WaitUntil(() => _grid.Columns.Count == 27 && Rows().Count == 2);
        var names = headers.Split(';');
        int Col(string name) => Array.IndexOf(names, name);

        _window.ApplyProfileFill(new ProfileFillRequest(FillScope.AllRows, OnlyEmpty: true, AddRows: 3, AddStandardColumns: false,
            new ProfileOptions(Canada: false, Codes: true, BillingSameAsShipping: true, FourDigitYear: false)));
        await Pause();
        var rows = Rows();
        Equal("5", rows.Count.ToString(), "profile fill adds the requested new profiles");
        True(rows.All(r => r.Cells.Select((v, i) => (v, i)).All(x => x.v.Length > 0 || x.i == Col("SHIPPING_ADDRESS_2") || x.i == Col("BILLING_ADDRESS_2"))),
            "profile fill leaves no recognised column empty except address line 2");
        Equal("00-stale.tonics@icloud.com", rows[0].Cells[Col("EMAIL")], "existing emails are kept");
        Equal("00-stale.tonics@icloud.com", rows[0].Cells[Col("PROFILE_NAME")], "profile name defaults to the row's email");
        True(rows.All(r => r.Cells[Col("BILLING_ADDRESS")] == r.Cells[Col("SHIPPING_ADDRESS")] && r.Cells[Col("BILLING_ZIP")] == r.Cells[Col("SHIPPING_ZIP")]
            && r.Cells[Col("BILLING_SAME_AS_SHIPPING")] == "TRUE"), "billing copies shipping when same-as-shipping is on");
        True(rows.All(r => r.Cells[Col("CARD_HOLDER_NAME")] == r.Cells[Col("SHIPPING_FIRST_NAME")] + " " + r.Cells[Col("SHIPPING_LAST_NAME")]),
            "card holder is the profile's own name");
        True(rows.All(r => r.Cells[Col("PHONE")].Length == 10 && r.Cells[Col("PHONE")].All(char.IsDigit)
            && r.Cells[Col("SHIPPING_ZIP")].Length == 5 && r.Cells[Col("SHIPPING_STATE")].Length == 2 && r.Cells[Col("SHIPPING_COUNTRY")] == "US"
            && r.Cells[Col("CARD_MONTH")].Length == 2 && r.Cells[Col("CARD_YEAR")].Length == 2),
            "phones, ZIPs, states, country and expiry use the short bot-friendly formats");
        await Key("z", control: true);
        await Pause();
        Equal("2", Rows().Count.ToString(), "one Undo removes filled profiles and added rows");
        Equal("", Rows()[0].Cells[Col("PHONE")], "Undo clears the filled cells");

        True(names.All(n => FillPattern.Suggest(n) != null), "Auto-Fill suggests a pattern for every standard profile column");
        Equal("%zip%", FillPattern.Suggest("Postal Code") ?? "<null>", "Auto-Fill matches common header spellings");
        var picked = new[] { "EMAIL", "PHONE", "SHIPPING_FIRST_NAME", "SHIPPING_LAST_NAME", "SHIPPING_CITY", "SHIPPING_STATE", "SHIPPING_ZIP", "CARD_HOLDER_NAME", "CARD_CVV" };
        _window.ApplyFill(new FillRequest(
            picked.Select(n => new ColumnFill(Col(n), FillPattern.TryParse(FillPattern.Suggest(n)!, out _)!)).ToList(),
            "", FillScope.EmptyCells, AddRows: 1));
        await Pause();
        rows = Rows();
        Equal("3", rows.Count.ToString(), "multi-column Auto-Fill adds the requested rows");
        Equal("00-stale.tonics@icloud.com", rows[0].Cells[Col("EMAIL")], "Only empty cells keeps existing values in every column");
        True(rows.All(r => picked.All(n => r.Cells[Col(n)].Length > 0)), "every ticked column is filled in every row");
        True(rows.All(r => r.Cells[Col("CARD_HOLDER_NAME")] == r.Cells[Col("SHIPPING_FIRST_NAME")] + " " + r.Cells[Col("SHIPPING_LAST_NAME")]),
            "columns filled together describe the same person in each row");
        True(rows.All(r => r.Cells[Col("PROFILE_NAME")] == ""), "unticked columns are left alone");
        await Key("z", control: true);
        await Pause();
        Equal("2", Rows().Count.ToString(), "one Undo reverts a multi-column Auto-Fill");
    }

    private static async Task ContextAction(string label, Control cell)
    {
        _input.Move(cell.PointToScreen(new Point(cell.Bounds.Width / 2, cell.Bounds.Height / 2)));
        _input.Button(true, 3);
        await Task.Delay(30);
        _input.Button(false, 3);
        await Pause();
        var item = _grid.ContextMenu!.GetVisualDescendants().OfType<MenuItem>().Single(m => Equals(m.Header, label));
        await Click(item);
    }

    private static async Task LoadFixture()
    {
        var path = Path.Combine(_directory, "fixture.csv");
        File.WriteAllText(path, Fixture);
        await _window.LoadFileAsync(path);
        await Pause();
        await WaitForGridHit(Cell(0, 0));
    }

    private static Task WaitForGridHit(Control control) => WaitUntil(() =>
    {
        var point = control.PointToScreen(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2));
        return _grid.InputHitTest(_grid.PointToClient(point)) is Visual hit &&
               (hit == control || hit.GetVisualAncestors().Contains(control));
    });

    private static List<Row> Rows() => _grid.ItemsSource!.Cast<Row>().ToList();
    private static string SelectedText() => (string)typeof(MainWindow)
        .GetMethod("SelectedCellsText", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(_window, null)!;
    private static Control Cell(int row, int column) => _grid.Columns[column].GetCellContent(Rows()[row])!
        .GetVisualAncestors().OfType<DataGridCell>().First();
    private static string Lines(params string[] rows) => string.Join(Environment.NewLine, rows);
    private static Task Pause() => Task.Delay(100);
    private static void Equal(string expected, string actual, string name) => True(expected == actual,
        name + $" (expected {expected.Replace("\n", "|")}; got {actual.Replace("\n", "|")})");
    private static void True(bool value, string name)
    {
        if (!value) throw new InvalidOperationException("FAIL " + name);
        _passed++;
        Console.WriteLine("PASS " + name);
    }

    private static async Task ClickCell(int row, int column, bool shift = false) => await Click(Cell(row, column), shift);
    private static DataGridColumnHeader Header(int column) => _grid.GetVisualDescendants().OfType<DataGridColumnHeader>()
        .Single(h => h.IsVisible && ReferenceEquals(h.Content, _grid.Columns[column].Header));

    private static Task ClickHeader(int column) => Click(Header(column));
    private static async Task Click(Control control, bool shift = false)
    {
        _input.Move(control.PointToScreen(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2)));
        if (shift) _input.Modifier("Shift_L", true);
        _input.Button(true);
        await Task.Delay(30);
        _input.Button(false);
        if (shift) _input.Modifier("Shift_L", false);
        await Pause();
    }
    private static async Task Drag(Control first, Control last)
    {
        var start = first.PointToScreen(new Point(first.Bounds.Width / 2, first.Bounds.Height / 2));
        var end = last.PointToScreen(new Point(last.Bounds.Width / 2, last.Bounds.Height / 2));
        _input.Move(start);
        _input.Button(true);
        await Task.Delay(30);
        for (var i = 1; i <= 8; i++)
        {
            _input.Move(new PixelPoint(start.X + (end.X - start.X) * i / 8, start.Y + (end.Y - start.Y) * i / 8));
            await Task.Delay(20);
        }
        _input.Button(false);
        await Pause();
    }
    private static async Task Key(string key, bool control = false, bool shift = false, bool alt = false)
    {
        if (control) _input.Modifier("Control_L", true);
        if (shift) _input.Modifier("Shift_L", true);
        if (alt) _input.Modifier("Alt_L", true);
        _input.Modifier(key, true);
        _input.Modifier(key, false);
        if (alt) _input.Modifier("Alt_L", false);
        if (shift) _input.Modifier("Shift_L", false);
        if (control) _input.Modifier("Control_L", false);
        await Pause();
    }
    private static async Task WaitUntil(Func<bool> condition)
    {
        for (int attempt = 0; attempt < 40; attempt++)
        {
            if (condition()) { await Pause(); return; }
            await Task.Delay(50);
        }
        throw new TimeoutException("UI did not reach the expected state.");
    }

    private sealed class NativeInput : IDisposable
    {
        private readonly IntPtr _display = XOpenDisplay(IntPtr.Zero);
        public NativeInput()
        {
            if (_display == IntPtr.Zero) throw new InvalidOperationException("Cannot open X11 display.");
        }
        public void Move(PixelPoint point) { XTestFakeMotionEvent(_display, -1, point.X, point.Y, 0); XFlush(_display); }
        public void Button(bool down, uint button = 1) { XTestFakeButtonEvent(_display, button, down, 0); XFlush(_display); }
        public void Modifier(string key, bool down)
        {
            var code = XKeysymToKeycode(_display, XStringToKeysym(key));
            if (code == 0) throw new InvalidOperationException("No X11 keycode for " + key);
            XTestFakeKeyEvent(_display, code, down, 0); XFlush(_display);
        }
        public void Dispose() => XCloseDisplay(_display);
        [DllImport("libX11.so.6")] private static extern IntPtr XOpenDisplay(IntPtr name);
        [DllImport("libX11.so.6")] private static extern int XCloseDisplay(IntPtr display);
        [DllImport("libX11.so.6")] private static extern int XFlush(IntPtr display);
        [DllImport("libX11.so.6")] private static extern nuint XStringToKeysym(string name);
        [DllImport("libX11.so.6")] private static extern byte XKeysymToKeycode(IntPtr display, nuint symbol);
        [DllImport("libXtst.so.6")] private static extern int XTestFakeMotionEvent(IntPtr display, int screen, int x, int y, nuint delay);
        [DllImport("libXtst.so.6")] private static extern int XTestFakeButtonEvent(IntPtr display, uint button, [MarshalAs(UnmanagedType.Bool)] bool down, nuint delay);
        [DllImport("libXtst.so.6")] private static extern int XTestFakeKeyEvent(IntPtr display, uint keycode, [MarshalAs(UnmanagedType.Bool)] bool down, nuint delay);
    }
}
