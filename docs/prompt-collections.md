# Prompt collections

The layer prompt panel shows each prompt as a separate button. Click one to select
its region or create it if missing. Use **×** at the right of a prompt to remove it
from the attached list; Undo restores it. Use the pencil beside the list name to edit
one prompt per line, and the checkmark to return to the buttons. Empty lists open
in edit mode. The source inspector keeps its multiline prompt-list editor.
Use the **Load…** and **Save…** buttons below each list, or **⋯** beside
its name for **Save to collection…**. The selected prompt node's inspector also
provides **Load…** and **Save…**. Edit one prompt per line and use **Create all regions**
below the list. Edits in either panel update the attached node and the other panel.

Each expanded **Prompt list** node has **Load…** and **Save…** buttons.
**Load…** opens the library: choose **Character parts**, select **Body parts**
or **Head details**, then click **Load into list**. These presets live in the
collection library instead of the upper toolbar. Other saved collections work
the same way. **Load file…** imports a `.cuttr-prompts` collection or `.txt` file;
choose one list from a collection to load into the current node.
Save a single list as a `.cuttr-prompts` file (keeps its name and exact text),
or choose **Text file** for a `.txt` file with one prompt per line. Load replaces
the node's name and text while keeping its position and connections; Undo restores
the previous list. Text files use their filename as the list name. Empty lists
cannot be saved, and invalid files leave the node untouched. To add multiple
new nodes together, use the collection manager below. Direct node saves write to the
chosen file; use **Save to collection…** to also add a list to the local library.

Open **Nodes → Prompt collections…**, or use the top **File** menu. The Library
tab keeps reusable sets across projects and includes the body/head starter set.
Search matches collection names, list names, and prompt text. Check the lists
you need, preview their contents, then choose **Add to canvas**. Connect the new
nodes to source layers and process normally.

To create a collection, open **Project lists**, check the lists to include, name
the collection, and choose **Save collection…**. Choose any destination folder.
The portable `.cuttr-prompts` file is also copied into the local library.
Selecting a node and choosing **Save to collection…** in the inspector opens
this view with that list checked. Empty lists cannot be included.

**Load collection…** imports an external file into the library. **Export
collection…** saves the entire selected library collection to another location.
Collection imports do not replace the graph. Insertion creates independent IDs,
names and text in one undo step; later edits do not change saved presets.
Projects continue embedding their own lists and connections.

Library location: `%LOCALAPPDATA%/Cuttr/prompt-collections`. Files are versioned
JSON with format `cuttr-prompt-collection`, version `1`, a collection `name`, and
`lists` containing `name` and `text`. There are no PSD assets, connections, or
node IDs. Writes use a flushed temporary file and atomic replacement. Repeated
imports with identical content share a library entry. Invalid/unsupported files
leave the current selection intact; invalid local entries are skipped with a
visible notice. Limits: 4 MB, 500 lists, 200-character names, 100,000 characters
per list.

## Validation

`Cuttr.App.exe --collections-test` exercises 44 checks, including portable
Unicode round trips, atomic validation failure, corrupt and unsupported input,
library persistence/deduplication, search, minimum window layout, actual Add
button event, independent insertion, undo/redo, connection creation, and project
save/reload, single-list and plain-text file round trips, replacement with
connections preserved, load undo/redo, and node button layout and events.
Report: `artifacts/collections-test/report.json`. Rendered captures are at
`artifacts/collections-test/library.png` and `artifacts/collections-test/prompt-list.png`.

The existing 16-check UI audit and 13-check native window behavior test also
passed with the added node toolbar control. Build completed with zero warnings
and errors. Tests exercise WPF controls and file operations in the app; native
file chooser interactions and physical mouse movement were not automated.
