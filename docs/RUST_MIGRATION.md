# Rust migration and CSV editing priorities

## Recommendation

Keep improving the current C#/Avalonia editor while it meets the responsiveness users need. Revisit a Rust prototype if benchmarks show that memory use or long operations are a problem. Rust can give tighter control over memory use and background work. Selection, focus, scrolling, and CSV correctness still need explicit design and tests in either language.

This review uses TableEdit commit `2d969443ae3e766101ce9dc0e3516834ad93b740` (1.5.7), plus the changes on this branch. The comparison target is the current **Ron's Data Edit**, rather than the retired Ron's CSV Editor.

## Current capabilities and gaps

The published [Ron's feature list](https://www.ronsplace.ca/Products/RonsDataEdit/Features), [navigation guide](https://www.ronsplace.ca/articles/page/rons-data-edit/application/how-to-navigate-rons-data-edit), and [column layout guide](https://www.ronsplace.ca/articles/page/rons-data-edit/column/how-to-edit-the-column-layout-of-a-csv-file) document the reference capabilities. The next-work column also includes proposed extensions. This is a source/code comparison, not a claim that Ron's was installed and every interaction reproduced.

| Area | TableEdit today | Next work |
| --- | --- | --- |
| Mouse and Shift selection | Rectangular drag selection, Shift-click, Shift+arrows, Ctrl/Cmd+Shift+arrows, row/column selection | Specify next-data-boundary navigation, selection after edits, and navigation within ranges; verify exact Ron's behavior |
| Move rows | Drag consecutive rows together with an insertion preview, nudge up/down, cancel, undo and redo. Filtered moves preserve hidden positions | Consider first/last and move-to-position commands |
| Move columns | Header drag and Alt+Left/Right; saved CSV follows the new order | Ron's also documents first/last moves and a move panel; add these plus duplicate-column and multi-column commands |
| Copy, cut, paste | Quoted TSV rectangles, repeated paste, automatic row/column growth, one-step undo | Preserve the visible destination and selection; explicitly define overlapping moves and filtered-row behavior |
| Shift individual cells | Delete clears cells; cut copies and clears; paste overwrites | Candidate: insert cells with shift right/down, delete cells with shift left/up, and move a block. Ron's exact shift rules are not established by the sources above |
| Column layout | Resizing and reordering | Ron's documents hide/freeze and saved layouts; distinguish display layout from changes to the saved schema |
| Navigation and long text | Arrow/Tab navigation, inline editor, separate windows | Go to Row/Column, multiline cell editor, Page per Row, document tabs, configurable shortcuts |
| Sorting and filtering | Typed/natural single-column sorting, quick search, regex replace, one-column duplicate search | Advanced/saved filter views and duplicate rules across chosen columns; evaluate multi-key sorting |
| File handling | CSV/TSV, detected separators, UTF-8/UTF-16/Latin-1, preserved detected encoding/newline on save | Import/export previews, explicit encoding/newline/quoting controls; broader encoding handling |
| Restructuring | Insert/delete rows and columns, deduplicate rows, fill/clean cells | Split/merge rows and columns, pivot, delete empty columns |
| Import/export | CSV/clipboard input; JSON/HTML/XML/Markdown/SQL/TSV/CSV output | JSON/XML/HTML imports, append wizard, join by key, direct Excel export |
| Analysis and automation | Column statistics, selected-cell numeric summary, random autofill | Graphs, reusable Cleaner/macros, more text/date/number transformations |

Noncontiguous selection and session recovery are additional product candidates. They should not be described as verified Ron's parity requirements without further evidence.

## Proposed architecture

Use a pure Rust document/command library with a separate UI. For a fully Rust application, prototype **egui/eframe** first. Its grid will need explicit virtualization, editing, accessibility, and macOS input work. **Tauri 2 with a web grid** is an alternative when spreadsheet interaction is the priority, but the UI remains web technology and the grid's license and capabilities need review. Choose after an interaction prototype, not solely on language preference.

- `tableedit-core`: CSV dialect/encoding handling, string cell values, stable `RowId`/`ColumnId`, document order, transactions, and undo/redo. Keep IDs stable across filtering and sorting. Preserve leading zeros, date-like strings, long identifiers, and empty values as text.
- `tableedit-view`: visible row IDs, displayed column IDs, filter/sort jobs, selection anchors and active cells, and viewport position. View refreshes must not silently reset the document cursor or scroll position.
- `tableedit-ui`: render visible cells only; translate keyboard, mouse, clipboard, IME, and accessibility actions into commands. Keep long/multiline text in a dedicated editor.
- `tableedit-io`: background load/save/export with cancellation and document-generation checks. Decode before CSV parsing when the file is not UTF-8; use established crates such as `csv` and `encoding_rs` where their supported formats fit. Remember delimiter, BOM, newline, header mode, and quoting policy separately from cell values.

Use operation-specific undo records for changed cells and inserted/deleted/moved blocks. The current C# structural path snapshots all cell values before and after an operation; translating that design directly would keep the same memory problem in Rust. Avoid one observable object per cell. Measure the actual memory and latency before selecting flat, chunked, or indexed storage.

## Implementation sequence

1. **Stabilize and record behavior.** Land the paste/viewport fix, update the parity inventory, and preserve CSV fixtures and the existing native interaction checks as the behavioral reference. Agree on overwrite versus insert/shift and filtered/sorted edit rules before implementing them.
2. **Build the core alongside C#.** Add a separate Rust workspace only when migration begins. Implement CSV read/write, stable identities, cell edits, row/column insertion/deletion/movement, and transaction undo/redo. Compare outputs against shared fixtures; do not make Rust FFI a prerequisite for the existing application.
3. **Prove the grid.** Prototype 300,000 rows by 10 columns with both vertical and horizontal scrolling. Check bottom-of-table paste, drag/Shift selection, keyboard focus, IME, clipboard, multiline values, and macOS accessibility. Choose the UI framework after this gate. Prototype a larger dataset before claiming support for it.
4. **Deliver editing parity, then movement gaps.** Port current commands, including multi-row moves and autofill. Add multi-column moves, duplicate columns, first/last moves, Go to Row/Column, freeze/hide, and explicit insert/delete-shift commands. Keep each move undoable in one step and preserve the positions of filtered-out records.
5. **Add advanced Ron's features and ship in parallel.** Prioritize split/merge, multi-key sorting, saved filters/layouts, import preview and joins, then charts/macros as needed. Build signed macOS arm64/x64 packages and Windows packages; validate updates separately from the editing core. Keep the existing release available until real documents pass the acceptance checks.

## Acceptance gates

- Pasting at the bottom/right preserves the visible destination; growth and all overwritten values undo in one step and redo correctly. Test overwrites, row-only growth, column-only growth, both, empty documents, repeated blocks, and active filters, including background filtering.
- Copy/paste round-trips embedded tabs, commas, quotes, and multiline fields; values remain strings. Specify and test trailing empty rows/columns rather than relying on a generic parser's defaults.
- Filtering/sorting and background completion cannot apply a stale selection or mutate hidden records accidentally. Navigation and Shift extension retain their intended anchor.
- Saves preserve intended CSV values and selected format settings; use a temporary file in the destination directory and a platform-appropriate replacement strategy so a failed save leaves the original recoverable. Test failures and external file changes.
- Benchmark open, edit, filter, sort, paste, undo, save, and peak memory on the same hardware and fixtures as C#. Require a responsive UI and measured improvement before claiming Rust is faster or more solid.
- Run native macOS checks for Command shortcuts, clipboard, IME, focus, accessibility, file associations, signing, and update/relaunch. Linux automation is useful evidence, not macOS acceptance.

The paste and row movement improvements use the existing C# grid. The Rust steps above describe an optional future project.
