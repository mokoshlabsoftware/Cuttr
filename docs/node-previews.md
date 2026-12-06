# Mask-first processing and asynchronous node previews

Detection stores original grayscale SAM masks, without creating intermediate RGB
cutouts. Island splitting, overlap ownership, and the unlabeled remainder operate
on masks and source alpha. The worker verifies complete source-pixel coverage
before rendering any final cuts. Normal RGB output is materialized at the final
rendering stage for Output/export, then the outline pass is prepared as before.
Source RGBA PNGs must still be decoded to read alpha, and SAM still needs RGB for
recognition. This change removes discarded intermediate RGB files and copies; it
does not eliminate the final output rendering cost.

## Using previews

In **Nodes**, leave **Live prompt preview** enabled, select a prompt list, and
place the caret on the requested line. After 650 ms without a change, the
Inspector shows a draft on each connected source marked for cutting. Source-node
labels indicate whether a candidate was found. Disable the checkbox to stop
scheduling drafts. Blank lines and disconnected or unmarked sources are skipped.

The preview highlights a raw selection over the source at no more than 256 pixels
on its longest side. It is intentionally before island splitting or overlap
ownership. Confidence comes from the original SAM request, not an independently
calibrated preview score. Small details may vanish at preview scale; no candidate
in a draft does not prove the prompt cannot work at full resolution.

## Scheduling and caches

- The UI stays editable while a preview awaits the worker. Edits invalidate
  previous results immediately. Only one preview request is in flight and the
  newest pending selection replaces earlier selections.
- The main worker and its single model handle both previews and processing.
  Foreground work takes the next worker slot after the current preview finishes;
  subsequent previews pause during foreground work. Typing does not kill/reload
  the model. Leaving Nodes or disabling previews discards late results.
- An existing raw mask is reused without inference, including Shared detections.
  Otherwise the worker reuses one source's GPU image features for new prompts.
  Switching source images replaces that feature cache. The installed model uses
  a fixed 1008px encoder input, so a 256px displayed mask does not imply a 256px
  encoder pass.
- Draft results have a separate 64-entry cache and ephemeral PNG assets. They are
  never added to the final SAM mask cache or portable projects. Evicted preview
  files are deleted; the UI retains decoded images while displaying them.
- Pressing Process still performs full-resolution mask extraction for uncached
  prompts, preserves every visible processed-source pixel, and prepares outlines.

## Verification

`tests/test_node_preview.py` verifies mask-only separation, raw/Shared mask reuse,
cache isolation, eligibility, and portable projects without draft assets. The
WPF `--node-preview-test` harness verifies actual caret events, responsive editing,
late-result rejection, newest-request scheduling, and preview controls.

`tests/check_node_preview_model.py` runs real uncached SAM previews, verifies that
they cannot replace final inference, and records timings in
`artifacts/node-preview/model-report.json`. On the local eye example, the cold
request took 15.3 seconds (including loading), another prompt using the same image
features took 135 ms, and a repeated preview took 28 ms. These measurements exclude
the UI debounce and vary with image, hardware, and model state. The full-resolution
follow-up preserved all 318,674 source pixels.
