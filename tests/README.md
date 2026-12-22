# Native mouse and keyboard integration checks

`InteractionChecks` opens the real application and sends native X11 mouse and keyboard input with XTest. It checks cell clicks, Shift ranges, drag rectangles, keyboard ranges, clearing cells, deleting/undoing rows, header sorting, current-column duplicates and filtered selection. Fixtures are created in a temporary directory; the runner does not edit a user document.

The scoped-operation checks use the actual Find & Replace dialog and cell context menu. They cover captured selection boundaries across repeated searches, sorting and filtering; single and batch replacement with undo/redo; stale or empty scopes; selected-cell transformations; and refreshing filtered results after edits.

The 1.3.1 Release build passed all 66 checks on the prepared Linux X11 display. The native clipboard round trip was reported as skipped for the limitation described below.

The range-typing and duplicate-highlighting implementation passed 75 checks. New checks verify typing over an entire rectangular selection or column, one-step undo/redo and cancellation, actual duplicate-cell background colors, selected duplicate appearance, and clearing duplicate highlights. They also catch delayed search refreshes erasing a newly clicked selection.

The multiple-document implementation passed 89 checks in total. The runner starts the actual app with three CSV arguments, then verifies simultaneous loads, reuse of only an empty window, pending/open duplicate requests, document-specific edits and undo, preservation of unsaved documents, the Window menu, and keeping documents usable after the original app window closes. The macOS packaging smoke check separately counts real document windows for both startup arguments and file-open activation in the already-running app.

The paste-growing and profile-fill implementation passed 107 checks. New checks paste a block past the last row and column, verify the added rows/columns, selection and one-step undo, then fill a 27-column bot profile sheet and check kept emails, billing-same-as-shipping, card holder names, value formats and undo.

Requirements: .NET 8, Linux with an X11 display, `libX11` and `libXtst`, and fonts usable by Avalonia. Run on an otherwise unused virtual display because these checks move its pointer and change focus.

```sh
# Use an existing virtual display, or start the cloud image's configured dummy Xorg:
Xorg :99 -config /etc/X11/xorg.conf -logfile /tmp/tableedit-test-xorg.log -nolisten tcp -noreset &
export DISPLAY=:99
# In the prepared cloud environment, also source /workspace/.setup/activate.sh.
dotnet run --project tests/InteractionChecks/InteractionChecks.csproj
# To run just the scoped-operation checks:
dotnet run --project tests/InteractionChecks/InteractionChecks.csproj -- --scope-only
# To run just startup and multi-window checks:
dotnet run --project tests/InteractionChecks/InteractionChecks.csproj -- --multiwindow-only
# To run just paste/viewport checks (including background filtering):
dotnet run --project tests/InteractionChecks/InteractionChecks.csproj -- --paste-only
# To run the row selection, drag preview and movement checks:
dotnet run --project tests/InteractionChecks/InteractionChecks.csproj -- --rows-only
```

A successful run prints each passed check and exits zero. Failures return nonzero. These checks validate the native Linux input path; they do not replace checking macOS keyboard conventions on a Mac.

The runner reports a native clipboard check as **SKIP** if even a direct platform write/read fails on the virtual display. In that case, it still validates the copied TSV and exercises the application's paste/undo logic directly; this is not an end-to-end OS clipboard pass.

The paste/viewport checks use 300-row tables wider than the window, covering row-only growth, column-only growth, both, a block taller than the viewport, and overwriting without growth. They assert that the original destination remains visible and that one Undo/Redo restores dimensions and values. Filtered cases use 300 and 20,000 document rows so selection/scroll restoration is checked after both synchronous and background filtering. These cases call the paste-text path directly; the full suite separately probes the native clipboard.

The Release interaction suite passed **204 checks** on Linux X11 (.NET 8.0.428, Noto Sans). The row movement checks verify the insertion line and destination numbers before release, moving a block in both directions, Escape, no-op drops, keyboard moves, undo/redo, CSV order, hidden rows, and scrolling across a long document. The paste viewport assertion fails on unchanged 1.5.7. Native clipboard round-trip was skipped for the display limitation above. macOS validation remains pending.

For a bare X11 server, run a window manager so native keyboard focus and activation work. For example, start `dbus-run-session -- xfwm4 --compositor=off --sm-client-disable` on the same isolated `DISPLAY` before running the checks. A desktop session already supplies this.
