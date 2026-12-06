# Region fitting

Region fitting moves existing Bézier anchors and handles in small live steps.
The canvas shows the evolving curves while zoom and pan stay usable. The solver
is a local vertex simulation (`backend/region_fit_live.py`), not a raster mask
that is retraced each frame.

For the design that replaced the earlier shared-space collapse finalizer, see
[Live Bézier region fitting overhaul](region-fitting-overhaul.md).

## Fitting without reacquisition

Click **Fit regions** to fit all live source regions on the selected layer.
The run starts from the curves currently on screen. Clicking again continues
that shape. **Reset fit** restores the retained expanded baseline and is
undoable. Deleted regions stay excluded. Automatic **Fit during region
acquisition** uses the same solver after full independent outline expansion.

This command does not run SAM, source cleanup, outline expansion, or raw-mask
tracing. It uses the original image alpha minus the saved rejection mask and
the current region geometry. Create/recalculate regions first when cleanup or
source acquisition needs changing. An alpha reference must already exist.

Pause, resume, keep result, and cancel control a live session. Cancel restores
the exact pre-run document. A successful run is one undo step and marks Output
stale once. Preview frames are not history.

## Controls

Movement speed, join distance, smoothness, and an advanced time limit are the
live-fit settings. Alpha confinement is always on. Attracting outer edges to
alpha never permits leaving the silhouette. Legacy `collapseMaxMovement` and
`collapseFollowAlpha` values still load, but they are not reinterpreted as
per-tick speed or as permission to leave alpha.

## Status

The fitting report describes vertices and shared boundaries, not overlap
pixels. Selectable issues name a blocked or ambiguous boundary when the solver
cannot finish that component.

## Verification

- Live fit tests: `tests/test_region_fit_live.py`.
- Worker protocol tests still require cooperative `fit_control` messages to be
  readable while a session is in progress.
