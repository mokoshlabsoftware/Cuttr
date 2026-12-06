# Log terminal

Open **Tools → Terminal** at any time, including while a job is running. The
terminal shows timestamped application operations, worker starts, request timings,
progress, model/region diagnostics, standard output/error, and full exceptions.
Messages emitted before opening the terminal remain available.

- **Copy** copies selected text, or the visible buffer when nothing is selected.
- **Auto-scroll** follows new entries; turn it off to inspect earlier messages.
- **Clear view** clears the display without deleting the saved log.
- **Save full log…** copies the entire current session log to a chosen file.

Logs are written to `%LOCALAPPDATA%/Cuttr/logs/cuttr-<date>-<time>-<pid>.log` and
remain after closing the app. The live display and in-memory history are bounded;
the file contains the complete session. Logs can contain local paths, layer names,
and prompt text. If writing fails, the terminal reports the error while continuing
to display entries in memory. Logging begins in this build; earlier runs cannot
be reconstructed.

Worker JSON responses use a dedicated output stream so library print statements
cannot interrupt a request. Large document payloads are summarized by counts and
response size instead of dumping image/geometry JSON into the terminal.

Region-only creation skips unnecessary rasterization, reports alpha fitting, and
logs contour/vertex counts. Switching layers or replacing region models clears
stale vertex selection and cancels the previous drag.

Validation: `Cuttr.App.exe --terminal-test`, `Cuttr.App.exe --regions-test`, and
`python -m unittest discover -s tests -p test_regions.py`. The terminal harness
exercises live worker success/errors and exports, then checks region preservation
across the head/uniform workflow when the real character fixture is present.
