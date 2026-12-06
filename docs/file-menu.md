# File menu and project commands

Cuttr uses TracerLab's compact upper-window layout: a 32-pixel menu/title row,
a document tab strip and an action toolbar. File, View, Tools and Help use the shared palette and
localization. The title displays the current project filename and marks unsaved
changes with an asterisk. Window controls, native caption dragging and resize
edges remain available.

File contains Open PSD (Ctrl+O), Open project (Ctrl+Alt+O), Open Recent, Save project (Ctrl+S),
Save project as (Ctrl+Alt+S, also Ctrl+Shift+S), Export PSD, Open project folder,
Preferences and Exit. The toolbar offers direct Open PSD, Open project and Save
project buttons. Help contains the example files, shortcut reference and licenses.

Tools has a recalculation section between separators: **Recalculate Bézier
regions** updates regions using current acquisition settings; **Recalculate output
layers** forces fresh cuts from saved curves without SAM acquisition or source
curve refitting; **Recalculate all** runs regions followed by cuts in one
cancellable operation. Output-only uses saved regions even when prompts or
acquisition settings have changed; use the other commands to acquire new regions.
Terminal is always the final item, below the section's closing separator.

Open Recent lists the 10 most recently opened PSD/PSB files and opened or saved
Cuttr projects, newest first. Full paths distinguish identical filenames and are
also available in tooltips. History persists in `%LOCALAPPDATA%/Cuttr/recent-files.json`.
Selecting multiple PSD, PSB or Cuttr files opens one tab per document. Opening
the same path selects its existing tab. Each tab keeps its edits, undo history,
selection and view. Ctrl+Tab and Ctrl+Shift+Tab cycle through tabs. Ctrl+W or
the tab's close button closes the selected document and prompts for unsaved
changes. PNG drops and clipboard images continue to add layers to the active tab.
Failed or cancelled opens and saves do not add entries. Missing files use the
normal open error and remain in the list so temporarily unavailable files can be retried.

These commands reuse Cuttr's existing portable `.cuttr` archive format. A project
contains its source assets and saved document state, including prompts, graph
connections, masks and calculated cuts. Loading does not require the original PSD.
Save As selects a new destination and subsequent saves update that copy. Failed
saves preserve the previous archive, and replacing or closing a modified document
offers Save, Discard or Cancel through the existing confirmation flow.

Validation: Release build, `tests/test_project_rules.py`, `--file-menu-test`,
`--window-test`, and `tools/audit-localization.py`. The File menu integration test
imports a real layered PSD, saves through the menu click handler and reopens in a
fresh worker session. It also renders the dropdown and minimum-width header.
Reports and images are under `artifacts/file-menu` and `artifacts/window-test`.
Native file dialogs were not exercised by the automated tests.
