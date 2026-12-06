# Editable PSD layer masks: implementation audit

Audited: 11 September 2026.

## Resolution update

F1 and F2 were fixed after this audit. Export requests now provide their GUID to
the PSD writer as the temporary-file token, and interrupted cleanup deletes only
that request's exact temporary path. The export-settings popup now handles Escape
on its own WPF surface, closes the popup, marks the event handled, and restores
focus to the toolbar button. Regressions cover cleanup ownership and Escape from
the checkbox, ring field, and both help icons.

F3 remains an observation rather than an implementation defect: raw RGBA and mask
bytes are exact, while the audited compositors can differ by one channel level.
Its acceptance policy still needs to be defined before changing rendering behavior.

## Assessment

The core feature is implemented: export settings sit beside acquisition settings,
masking defaults to enabled, and Mask ring defaults to 100 px with a validated
100–4096 px range. The writer retains original source RGBA in a padded rectangular
crop and attaches the prepared Bézier coverage as a separate PSD pixel mask.

Two actionable issues were reproduced: Escape does not dismiss the popup from its
ring field, and interrupted-export cleanup can delete another export's temporary
file. A separate strict fidelity probe found one-byte-level composite differences
between masked and baked exports. Original pixel channels and mask samples passed
the preservation checks.

The app build, 59 existing backend tests, and all 86 checks in the existing outline
UI harness passed. Six additional backend audit probes produced five passes and
one failure on strict composite equality, detailed below. This is not complete
Photoshop acceptance: actual Photoshop painting, movement/linking, and reopen
behavior were not exercised.

## Scope and snapshot

Reviewed the working tree against [the feature plan](export-layer-masks.md),
including the subsequent 100 px minimum requirement and `AGENTS.md` constraints.
The base commit was `251253c1b3559377d808a0cb51ad3052f0924c3c`; the implementation
and unrelated region work were uncommitted. Findings describe that working tree,
not just the base commit.

Primary files:

- [Export settings UI](../src/Cuttr.App/MainWindow.ExportSettings.cs), toolbar,
  key routing, save/export guards, document fields, history, and localization.
- [Export preparation](../backend/psd_export.py), worker export/save/load/validation,
  current curve/outline preparation, and source cleanup handling.
- [Worker client](../src/Cuttr.App/WorkerClient.cs), specifically export cancellation.
- Existing outline, cleanup, island, preservation, folder, merge, and stale-region
  tests, plus independent probes in `artifacts/export-mask-audit/`.

No production code was changed during this audit. Diagnostic probes and their
outputs are local ignored artifacts; this document is the audit deliverable.

## Findings

### F1 — P2: cleanup is not scoped to the cancelled export

**Location:** `src/Cuttr.App/WorkerClient.cs:40–54`, called from cancellation and
general error handling at lines 138 and 143.

`CleanupInterruptedExport` enumerates every file matching
`<destination>.<GUID>.tmp` and deletes each one. It receives no request ID or exact
temporary path. Two application instances exporting to the same destination use
the same naming pattern with different GUIDs; a failure or cancellation in one
can remove the other's completed temporary file before verification/replacement.
The per-client semaphore does not coordinate different instances. An open file
lock may prevent deletion during writing, but does not protect the subsequent
unlocked interval.

**Reproduction:** the audit harness invoked the actual private helper through
reflection in an isolated artifact directory. It created an existing destination
and two valid GUID temporary files representing separate requests. Both temporary
files were removed; the destination itself remained intact. This proves the
deletion scope, without claiming to have reproduced the timing of two live writers.

**Impact:** an unrelated export can fail or lose its prepared output. The normal
single-request destination-preservation path passed the backend failure probes.

**Recommended correction:** communicate or deterministically derive the exact
temporary path for each export request and delete only that request's file after
its worker exits. A request/session identifier must be shared by writer and
cleanup. Add a regression with two requests targeting the same destination where
cancelling one leaves the other's temporary file intact.

### F2 — P2: Escape does not dismiss the popup while editing Mask ring

**Location:** `src/Cuttr.App/MainWindow.ExportSettings.cs:12–13,67` and
`src/Cuttr.App/MainWindow.cs:673–674`.

The popup has `StaysOpen=true`. Escape dismissal is registered on the main window,
while the ring field only handles Enter. Key routing from the separately hosted
popup field does not reach the window's handler.

**Reproduction:** with the actual export popup open and the ring control enabled,
the audit WPF harness raised a routed `PreviewKeyDown` Escape event from that
control. The event did not reach the window, remained unhandled, and left the
popup open. This tests the real WPF route; it is not a physical keyboard test.

**Impact:** keyboard users cannot dismiss the settings with Escape from the field,
contrary to the planned keyboard behavior. The existing 86-check harness verifies
popup presence and controls but does not exercise this route.

**Recommended correction:** handle Escape on the popup content root, mark it
handled, close the popup, and restore focus to the settings button. Exercise
Escape from the checkbox, ring field, and both focusable help icons.

### F3 — P3 observation: composite equality is not byte-exact

**Location:** PSD composition during `backend/worker.py:1848`, after masked layer
creation at lines 1823–1825. The serialization verifier at lines 1855–1871 checks
raw RGBA and mask data, not equality with the baked composite.

The audit exported the same cleanup fixture in masked and baked modes, with
100 px output outline and zero feather. Cleanup-rejected pixels remained hidden
and their original underlying alpha was retained. However, reopening the files
and comparing the default merged RGB composites found **9 differing channel
values out of 12,288**, each with an absolute difference of **1 on the 0–255 scale**.
Forcing recomposition produced **10 differing RGBA channel values**, also with a
maximum difference of 1.

This is a small measured rendering difference, not evidence that the source pixels
or mask bytes were damaged. It is consistent with different compositing paths,
but the exact arithmetic responsible was not isolated. The additional strict
equality test deliberately remains failing to expose this limitation.

An independent 256 × 256 fixture covering **all 65,536 combinations of source
alpha and mask byte** produced exact expected single-layer visible alpha and
preserved raw RGBA. That result rules out double application of mask alpha in
that fixture; it does not establish byte-exact multi-layer compositing.

**Recommended follow-up:** define whether visible equivalence allows a one-level
compositor rounding difference. If exact composite bytes are required, investigate
and normalize the merged-preview/compositor path. Keep raw RGBA and mask checks
exact, and test composite fidelity separately rather than silently weakening all
pixel assertions.

## Requirements review

| Requirement | Result and evidence |
| --- | --- |
| Export settings beside acquisition settings | Implemented in toolbar construction; existing UI harness passes placement and minimum-window checks. |
| Masking enabled by default | C# model and backend import/default handling agree; legacy project test passes. |
| Ring defaults to and requires at least 100 px | UI and backend enforce 100–4096; fractions, booleans, strings, and out-of-range backend inputs rejected. |
| Ring disabled when masking is off | UI harness passes; last valid value is retained and invalid pending text no longer blocks saving. |
| Save/load and undo/redo | Existing backend and UI round trips pass, including false, valid ring values, and legacy values below 100 normalized on load. |
| No SAM invalidation for ring edits | UI retains `OutputStale`; backend cached-processing/settings test passes without model inference. |
| Compact accessible explanatory help | Uses focusable `?` help icons with hover/focus tooltips and automation names. No persistent explanatory paragraphs added. Escape has F2. |
| Padded rectangular original-source crop | Helper expands the coverage box by ring and clamps to source dimensions; retained original RGBA and offsets pass. |
| Separate rasterized Bézier mask | Export consumes prepared final curve coverage through existing outline preparation, and calls `PixelLayer.create_mask`. Raw masks and ownership are not substituted. |
| Preserve outline, feather, holes, islands, and overrides | Reuses the current prepared mask path; focused outline/island tests pass. Not every geometry case received an independent PSD pixel comparison. |
| Independent named overlap and remainder behavior | No new ownership subtraction in export; current overlap tests pass and effective remainder settings remain zero. |
| Cleanup remains hidden without destroying retained source | Dedicated probe verifies rejected coverage is zero while original underlying alpha is nonzero. Its later strict composite comparison exposes F3. |
| No double alpha multiplication | Raw RGBA and separate mask checks pass, including exhaustive single-layer alpha combinations. |
| Mask enabled, non-inverted, black outside, no extra feather | Serialized verification checks these fields, mask bounds, and exact pixel/mask hashes. |
| Mask editing can reveal hidden artwork | Library-level disabling and replacing the mask with white reveal source alpha after save/reopen. Photoshop interaction remains unverified. |
| Linked movement in Photoshop | Not established. Writer uses library defaults; verifier and current tests do not check movement/linking. |
| Single file and preserved hierarchy | Existing export, folder, island, and merge regressions pass. Baked-mode export remains available. |
| Atomic destination preservation | Injected write and mask-verification failures preserve the destination and remove their temporary file. Cross-request cleanup has F1. |
| Export leaves project state unchanged | Independent masked-export deep-equality probe passes. |
| Bounding-box performance advantage | No representative dense/sparse benchmark was run; no speed or memory improvement is established. |

## Executed verification

| Check | Result |
| --- | --- |
| `dotnet build src/Cuttr.App/Cuttr.App.csproj --no-restore -v minimal` | Passed; 0 warnings, 0 errors. |
| `test_outline.py` | 13 tests passed. |
| `test_artifact_cleanup`, `test_islands`, `test_preservation`, `test_layer_folders`, `test_layer_merge`, `test_stale_regions` | 46 tests passed. |
| App `--outline-test` using the existing local fixture | Passed all 86 checks, including real worker export. |
| Independent backend probes | 6 tests: 5 passed; strict cleanup-composite equality failed as F3. No errors. |
| Independent WPF/helper probes | Reproduced F1 and F2. |
| `tools/audit-localization.py` | Blocked by `FIsTog`: “ID is not uint-backed.” Confirmed this ID already exists in base HEAD; this is not introduced by export settings. The full localization audit is not green. |

Local evidence:

- [Additional backend probe source](../artifacts/export-mask-audit/backend_probes.py),
  [results](../artifacts/export-mask-audit/backend-probes.json), and
  [log](../artifacts/export-mask-audit/backend-probes.log).
- [WPF/helper probe source](../artifacts/export-mask-audit/Program.cs) and
  [results](../artifacts/export-mask-audit/ui-probes.json).
- [Existing UI harness report](../artifacts/ui-outline/report.json),
  [46-test regression log](../artifacts/export-mask-audit-regressions.log), and
  [localization log](../artifacts/export-mask-audit/localization.log).

The existing minimum-ring versus 4096 PSD round trip uses a 16 × 20 source, so both
crops clamp to the same full source. A separate 500 × 400 helper test proves that
ring 100 versus 200 changes crop bounds, but does not serialize those larger crops.
Add a larger-source PSD round trip to establish crop-size-dependent composite
invariance end to end.

The build and tests exercise the current mixed working tree. They do not replace
a full application regression run or prove unrelated region changes correct.

## Remaining acceptance work

1. Fix F1 and F2 and add focused regressions for their reproduced conditions.
2. Resolve the exact-versus-tolerant composite contract identified by F3.
3. Open a generated PSD in Photoshop; disable/paint its mask, move the layer with
   its mask linked, save, and reopen. Confirm padding remains editable and aligned.
4. Exercise larger crops, off-canvas/negative source positions, multiple holes and
   contours, mask painting within padding, and actual interrupted writes through
   the client. Helper bounds tests alone do not cover all serialized cases.
5. Measure export time, peak memory, and file size for rings 100, 200, and 400 on
   dense and sparse projects. Current preparation copies and checks full-source
   coverage before cropping; rectangular PSD storage and save-time compositing
   still incur costs. See the [earlier performance audit](export-performance-audit.md).

## Snapshot fingerprints

SHA-256 values for the principal reviewed implementation files:

```text
backend/psd_export.py
DB22360C45718A2D858E51719438CAFA45EBBEE1D5627346ED8541FD3A926443
backend/worker.py
E699B45FEEE715F84B27D582E80AEFC27B927C13FD2267E621F986F2BC38E53B
src/Cuttr.App/MainWindow.ExportSettings.cs
807EA54C0920E901066294663CBBFE1E18910D376F9B0F40219A10EAC1A46228
src/Cuttr.App/WorkerClient.cs
9C51F3C78CC3C5DF0D7CD5F5538B18E08252A345B22D07EDD43E2F7729EF5A15
```
