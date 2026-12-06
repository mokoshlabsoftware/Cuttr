# Implementation audit — 8 September 2026

The audit covered project persistence, mask caching, worker recovery, PSD rendering,
graph gestures, undo, and the complete example workflow.

## Issues fixed

| Area | Finding and correction |
| --- | --- |
| Failed project loads | Loading previously extracted directly into the current session before checking completeness. Assets are now staged and decoded first. Invalid archives cannot change the current project's pixels. |
| Filename collisions | Valid imported projects could replace images referenced by the previous document or undo history. Different contents at an existing path now receive a new path. |
| Project completeness | A missing archive image could silently reuse a file already in the session. Every referenced image must now be present in the archive. |
| Validation | Added checks for graph viewport and prompt positions, parent cycles, cut/result consistency, image dimensions, fingerprints, duplicate archive names, unsafe Windows filenames and mask identities. |
| Cache integrity | Project loading rebuilds the active cache from verified results. A missing mask invalidates a cached cut and triggers regeneration. Saving packages the active document's results rather than unrelated worker cache records. |
| SAM initialization | Processor and model initialization now commit together, allowing retry after initialization failure. Long prompts receive a readable token-limit error. |
| Cancellation | The client waits for the terminated worker before allowing another request, disposes replaced process handles, and handles cancellation-related pipe failures as cancellation. |
| Source rendering | Complex documents now use PSD compositing for the full source view. Group opacity, blending and clipping are no longer reduced to ordinary image stacking. Embedded source PSDs support visibility changes after portable reload. |
| Folder visibility | Import preserves each child's own visibility, so showing a hidden parent restores its visible children. Isolated group rasterization respects hidden children. |
| Graph gestures | Escape, mode changes, disabling the graph and window deactivation release pending gestures. Capture loss ends panning; interrupted node drags retain their edit history. |
| Graph selection | Selecting a noodle clears node highlighting and refreshes the inspector. Prompt edits update inspector counts immediately. |
| Opening documents | Filter text, collapsed folders and mask-preview state reset when another document opens. |
| Image decoding | A failed bitmap decode leaves the previous canvas intact and renderable. |
| Controls | Node actions wrap at narrow widths. The threshold slider represents the full saved range of 1–99%. Processing clears obsolete redo states. |
| Test reliability | Worker errors now fail application tests instead of being swallowed by an error dialog. Reports reset at test start. Review tests save under artifacts instead of overwriting the prepared example. |

## Verification

See `docs/validation.md` and the fresh reports under `artifacts/` for results.
The regression suite contains 21 CPU tests. The WPF audit adds 16 checks, including
complex-source visibility, undo and portable reload. The complete backend and WPF
lifecycle tests use the actual local SAM 3 checkpoint and example PSD.

Completed results: 21 CPU regressions, 16 WPF audit checks, 24 WPF lifecycle
checks and 17 WPF review/recovery checks passed. The real-model backend lifecycle
passed in 127 seconds, producing 46 cuts from 53 prompts and using 2166 MiB of
PyTorch-reserved GPU memory. The Release build reported zero warnings and errors;
the Python dependency check reported no broken requirements.

The UI tests exercise WPF controls, event handlers and worker requests, with rendered
screenshots inspected. They do not establish a physical mouse-and-keyboard walkthrough
of native file dialogs. PSD compositing depends on psd-tools' supported Photoshop
features; editable Photoshop effects and adjustment layers are not exported.
SAM mask semantics still require review, particularly anatomical left/right and
overlapping parts. Seven requested example prompts returned no mask at 25% confidence.

## Reproduce

```powershell
dotnet build Cuttr.sln -c Release
.\.venv\Scripts\python.exe -m pip check
.\.venv\Scripts\python.exe -m unittest discover -s tests -p 'test_*.py' -v
.\.venv\Scripts\python.exe tests/test_lifecycle.py
.\build\dotnet\bin\Cuttr.App\Release\net8.0-windows\Cuttr.App.exe --audit-test
.\build\dotnet\bin\Cuttr.App\Release\net8.0-windows\Cuttr.App.exe --self-test
.\build\dotnet\bin\Cuttr.App\Release\net8.0-windows\Cuttr.App.exe --review-test
```

Run GPU tests one at a time. The self-test and review test leave a window open for
inspection; close that test instance before starting the next GPU test. The audit
test closes itself. Expected failure cases can appear in `build/artifacts/app-errors.log`;
the corresponding test report records whether recovery passed.
