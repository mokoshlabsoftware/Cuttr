# Main window movement and close fix

The top toolbar previously had no main-window drag behavior. It now returns the
native Windows caption hit-test result for the logo, document label and empty
toolbar space, including its margins. Buttons, editable controls, tabs and canvases
remain ordinary client controls. Windows handles caption dragging, double-click,
snapping and dragging a maximized window into its restored state. WPF does not
retain a separate drag capture, and screen coordinates use the window's DPI mapping.

The logs also contained a real reentrant-close error: the save decision could finish
synchronously inside Closing, then call Close while the first Close was still in
progress. Confirmation now runs in a subsequent dispatcher callback, and repeated
close requests share one pending confirmation.

New log entries include a timestamp and operation. Test errors now go to
`artifacts/test-errors.log`; normal errors remain in `artifacts/app-errors.log`.
Legacy log entries were preserved. Invalid-archive and long-prompt entries matching
the test fixtures came from deliberate recovery tests.

The main toolbar also provides visible Minimize, Maximize/Restore, and Close
buttons at the upper right. They invoke Windows system commands, remain outside
the caption drag region, and preserve the normal unsaved-project close handler.
The maximize icon and accessible label follow the current window state.

Startup protection now validates the complete native window rectangle after WPF
creates it. If DPI scaling caused Windows to center the original oversized window
with its title bar above the screen, Cuttr both shrinks and repositions it inside
the selected monitor's work area. The same guard handles stale coordinates from a
disconnected monitor and runs again after display/DPI changes or restoring the
window, while retaining valid positions on monitors with negative coordinates.

The Release build passed with no warnings or errors. `--window-test` passed all
checks, including actual startup bounds and WM_NCHITTEST messages from the displayed window,
button exclusions, maximize/restore/minimize/close button events, toolbar fit at
minimum width, and synchronous repeated-close recovery. The rendered toolbar was
visually checked in `artifacts/window-test/window-controls.png`.
Evidence: `artifacts/window-test/report.json`.

External physical mouse testing remains unavailable through the Windows automation
helper: after refreshing the window selection it still misidentified Cuttr as
SocialButterfly and rejected its returned handle. These results establish native
caption routing and application lifecycle behavior, not an external mouse walkthrough.
