# Region fitting and cleaned alpha cutout Bézier

Status: implemented in Edit curves, with optional automatic fitting during region
acquisition. See [the current Region fitting guide](region-fitting.md) for the
fitting-only command, cached baselines, recovery retry, and observed limitations.

Algorithm version 2 includes the fixes documented in
[the implementation audit](shared-space-collapse-audit.md).

## Using the feature

Open **Edit curves → Region fitting** and click **Fit regions**. Optionally enable
**Fit during region acquisition** to run it after acquisition as well. Changing a
fitting parameter marks geometry stale. Output updates consume saved geometry.

| Setting | Default | Accepted values |
| --- | --- | --- |
| Fit during region acquisition | Off | On/off |
| Iterations | 20 | 1–100 |
| Snap distance | 1 source pixel | 0–8 |
| Maximum movement | 8 source pixels | 0–64 |
| Follow alpha cutout | On | On/off within the enabled stage |

Distances use full-resolution layer coordinates, independent of zoom or SAM
inference resolution. Maximum movement is measured from the baseline, not the
previous iteration. Zero movement leaves named geometry unchanged. Accessible
`?` tooltips explain controls; validation and completion status remain visible.
The completion message reports contacts and unresolved contacts.

The contour icon beside the eye and marking controls in each **Source layer**
row shows or hides that layer's saved alpha cutout Bézier. Its state is saved per
layer and respects layer visibility and the Regions master switch. Rejected-pixel
diagnostics remain visible. Before an alpha reference exists, the icon is disabled
with an explanatory tooltip. Visibility does not affect geometry or Output freshness.

## Result and scope

Neighboring regions gradually contract an eligible shared band and finish on
one exact cubic seam. Fitting the common graph once avoids independent, disagreeing
fits along jagged borders. Eligible exterior boundaries can move inward or outward
to the cleaned alpha cutout. Attachment includes handles and whole fitted spans,
rather than moving anchors alone.

Region names, islands, layers, and editable identities remain separate. Merging
means welding boundary geometry. The supplied screenshots motivate both shared
border alignment and silhouette attachment; rejection diagnostics are never targets.

## Cleanup and evidence invariants

1. Acquire or reuse immutable SAM evidence. Apply source/selection cleanup and
   existing hole and island rules.
2. Apply the entire region-outline radius independently to every named selection
   and island before tracing and cut ownership. Siblings never limit this growth.
3. Compute ownership and finish applicable cleanup, including artifact output
   removal. Freeze the union of rejected pixels.
4. Construct cleaned alpha from original source alpha with rejected pixels zeroed.
   Its support is `alpha > 0`, retaining faint surviving pixels.
5. Run the optional finalizer. Derive the unedited unlabeled remainder afterward;
   only the remainder yields to named boundaries.
6. Validate and save complete geometry. Render cuts from those saved curves.

Acquisition and CPU-only refit share the finalizer after cleanup. Refitting needs
no new SAM inference. Single-prompt creation can use cached sibling evidence for
cleanup context while preserving unselected sibling geometry.

Raw SAM masks, original images, fully expanded baseline contours, and ownership
remain separate from finalized curves. Collapse and generated-component refit do
not feed contracted geometry back into normal evidence-based ownership. The
explicit rebuild-from-saved-curves command retains its existing semantics for
reconstructing output ownership.

## Implemented solver

`backend/region_relax.py` operates within one source layer. It retains
`uncollapsedContours` and orders regions by stable evidence/region keys. Repeated
finalization starts from this baseline rather than shrinking its previous output.

### Freeze targets

Rasterize baseline contours and find connected overlap bands. In padded local
windows, use distances to participants' exclusive interiors to construct a
deterministic target partition. Multi-region bands are solved together, so a
three-way junction does not depend on UI ordering.

Skip bands involving fixed authored geometry, near containment/duplicates,
missing exclusive interiors, excessive width, or topology-changing proposals.
These remain unresolved. Small gaps qualify only where two neighboring masks
reach the same retained-alpha pixels within the snap budget.

Alpha attraction clips bounded exterior halos inward and assigns nearby unclaimed
silhouette pixels outward. It never takes another named region's pixels or fills
transparent alpha holes. Component/hole checks and final displacement validation
constrain the result. Targets stay frozen during iteration.

### Contract, then weld

Each iteration removes a progressively deeper strip toward the target using a
remaining-offset factor of `0.7^iteration`. Accept intermediate proposals only
when component/hole topology remains unchanged. An insufficient iteration budget
leaves a partial result and unresolved contacts; it does not force an oversized
snap. Accept the final target when the conservative residual estimate fits the
configured snap distance.

Build a common directed boundary graph for final masks and cleaned alpha. Split
chains at junctions and changes in incident regions, fit each canonical chain
once, and materialize it in each region with reversed direction/handles as needed.
Alpha fitting tolerance is at most 0.35 source pixels; internal cuts use at most
1 pixel, further restricted by the movement budget. Invalid fits fall back to
exact pixel-edge cubics.

Vertices carry outgoing `seamId`/`seamReverse` and optional `junctionId` values.
Neighbors share exact canonical cubic coordinates, including alpha-following
spans. The opposite side never receives an independent approximation.

### Validate and commit

Check bounded curve fits, raster component/hole topology, preserved interiors,
retained baseline coverage, and sampled bidirectional boundary displacement.
On failure, restore the layer's baseline named contours and report a rollback.
Layer-level rollback is deliberately conservative.

These are raster and sampled-curve safeguards, not an analytic proof that every
possible cubic configuration is intersection-free. This implementation does not
include the original proposal's continuous normal-correspondence optimizer,
adaptive step search, or analytic self-intersection solver.

## Editing, persistence, and Output

- Moving a welded anchor or handle propagates to incident named contours in one
  undo step. The cleaned alpha reference stays fixed.
- Insert/delete/split operations are disabled while linked. **Detach shared edges**
  in the region inspector restores independent topology editing and is undoable.
- Refit includes connected generated neighbors and can retrace that generated
  component. Authored neighbors remain fixed; attachment to arbitrary authored
  curves is not implemented.
- Settings, baseline curves, shared IDs, cleaned-alpha hash, algorithm version,
  and finalization signatures are portable. Loading validates finite geometry
  and agreement between shared cubic copies. History includes baseline geometry.
- Turning collapse off and explicitly recalculating/refitting generated geometry
  restores the baseline. Settings changes alone never discard authored edits.
- Cancellation propagates between components and iterations without committing
  a partially finalized document.
- Output uses actual saved output-part geometry for joint shared-edge coverage.
  Fractional pixels distribute optical density so source-over compositing
  reconstructs source alpha within 8-bit rounding. Unlabeled coverage yields
  before allocation. Empty derived remainders produce no cut.
  Contributions are quantized before a stable participant receives the residual,
  preserving even faint alpha within one byte. A participant with no representable
  contribution retains its ownership but produces no empty image.
- Render-time Outline/Feather stays separate and can intentionally introduce
  overlap beyond the base welded geometry.

## Diagnostics, limits, and verification

The alpha reference records contacts, unresolved count, iterations, welded edges,
rollback state, overlap before/after, alpha pixels added/removed, and maximum
sampled displacement. Raster threshold overlap can remain at an antialiased edge
even when vector copies are identical. There is no animated iteration preview,
per-reason diagnostics panel, or measured large-document performance target yet.
Contact distance work is cropped; masks and some alpha/gap queries remain full-layer.

`tests/test_region_relax.py` exercises exact reversed seams, three-way ordering,
fixed/contained regions, gap limits, iteration caps, zero movement, repeat/disable,
faint alpha and holes, alpha attraction, joint compositing with a yielding
remainder, cancellation, post-ownership cleanup, save/load, refit, and unchanged
evidence-based exclusive ownership.

`tests/create_relax_fixture.py` creates an offline fixture with three jagged,
overlapping regions. The app's `--shared-space-test` harness checks settings and
validation, linked handle propagation, fixed alpha, portable saving, undo,
detachment, and alpha visibility. Screenshots and its report are written under
`artifacts/shared-space`. Existing region, outline, cleanup, Output recalculation,
and cut-job suites cover integration with acquisition and rendering.
