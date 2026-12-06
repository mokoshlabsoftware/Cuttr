# Live Bézier region fitting overhaul

Status: implemented 11 September 2026. The live vertex solver, streaming
preview, and cooperative session controls replace the raster retrace finalizer.

## Desired behavior

**Fit regions moves the existing Bézier anchors and handles in small, visible
steps. The canvas shows the evolving curves while zoom and pan remain usable.**

The interaction follows three local rules:

1. **Escape:** a vertex belonging to region R moves out of territory assigned to
   another region and back toward R's territory.
2. **Fill:** a region's free boundary advances into available space inside the
   alpha Bézier. Collectively, regions fill reachable space; each region does
   not try to occupy the entire silhouette independently.
3. **Join and relax:** compatible boundaries approaching from different regions
   attract, acquire shared vertices and cubic spans, and relax together into a
   smooth boundary. Region identities remain separate.

This is a continuous, local vertex simulation inspired by cellular automata.
Its evolving state is a curve graph, not a raster mask. Auxiliary spatial fields
may answer territory and distance queries, but must never become masks that are
edited and retraced to produce each frame or the final curves.

## What the current implementation does

`backend/region_editing.py::fit_cached_regions` invokes the existing finalizer.
`backend/region_relax.py::finalize` rasterizes cached curves, classifies overlap
bands, changes masks toward target masks, then calls `trace_network` to construct
cubic contours. Some contact classes are skipped, and final validation can roll
back the layer. Iterations are therefore not direct updates of the user's
existing vertices.

`MainWindow.CollapseSettings.cs::FitCachedRegions` waits for a complete document
through `RunBusy`, then replaces the displayed geometry. Worker progress carries
status, not intermediate curves. The screenshot's “11 regions changed · 8
unresolved · 5738 overlap pixels removed” describes a raster metric; it does not
show which anchors moved or whether the intended boundary fit was achieved.

The wheel handler in `ImageCanvas.cs` already changes the viewport without a busy
check. The observed zoom blockage therefore needs an end-to-end input/rendering
test; it must not be attributed to a nonexistent wheel guard. Inspect ancestor
interaction state, synchronous snapshot work, dispatcher load, and hit testing.

## Geometry, evidence, and territory

Use these distinct concepts throughout the implementation:

| Concept | Meaning |
| --- | --- |
| Parent region | The named region owning a vertex; not an inferred anatomical parent. |
| Evidence | Immutable saved SAM selection, or saved authored geometry when SAM evidence is absent. |
| Baseline | Fully expanded, pre-fitting contours retained for explicit reset and reproducibility. |
| Territory | A temporary fitting preference derived from evidence, region identity, and local neighbors. |
| Live geometry | The actual anchors, handles, seams, and junctions being evolved. |
| Cut ownership | The separately derived exclusive output accounting; never a mutable simulation input. |

Preserve full independent outline expansion before tracing for creation,
recalculation, and refit. Named regions and their islands may overlap at that
stage. Do not introduce sibling blockers or change `outline_region` to make
fitting easier. The explicit fitting stage may subsequently move those curves
inward or weld them; it must retain the fully expanded baseline and original
masks. Automatic fitting remains opt-in and uses the same solver.

Interpret “not of their parent” as another region's supported territory, not
simply membership inside another region's current polygon. Overlapping expanded
outlines are expected and alone do not prove that a vertex is misplaced.

Construct stable territory preferences once per session, with local updates only
when contacts change:

- Preserve uncontested evidence interiors as protected seeds. Do not erode away
  thin regions to create seeds; retain a centerline or a small supported seed.
- For each connected alpha component, propagate distance from the available
  region seeds through that component. Prefer locally supported evidence, then
  shorter geodesic distance. This prevents attraction through holes or across
  disconnected silhouette islands. Use stable region IDs only to break
  numerically equivalent ties between otherwise supported candidates.
- In contested evidence, prefer a region's distinctive seed and continuity with
  its neighboring boundary. Do not let array order decide anatomy. Preserve a
  narrow neutral interface band so neighboring boundaries can meet.
- A fully contained small region with distinctive evidence remains protected;
  a surrounding region can meet its boundary. Duplicate selections with no
  distinguishing support remain ambiguous, are highlighted, and do not silently
  disappear or receive an arbitrary anatomical partition.
- A component with no eligible named seed stays unlabeled. The unlabeled
  remainder yields to named fronts and is derived from their final union.

These preferences guide motion. They do not rewrite evidence, suppress the
initial outline, or replace the separate cut ownership pipeline. The simulation
must not enforce raster exclusivity on named outlines as a global objective.

## Solver state and one tick

Introduce a CPU solver module, proposed as `backend/region_fit_live.py`. Reuse the
existing portable `BezierVertex` coordinates and identities. Each active anchor
has a parent region, adjacent spans, position, velocity, incoming/outgoing
handles, corner/smooth constraint, and optional seam/junction or alpha attachment.
Keep stable IDs when geometry merely moves. New IDs are needed only for an
explicit local split or weld, with an old-to-new selection mapping.

Use a fixed simulation time step independent of rendering and zoom. An initial
60 Hz simulation clock is a tuning choice, not a requirement to send 60 frames
per second. Read one immutable tick snapshot and compute proposals into a second
buffer so processing order cannot make the first region win.

For each free anchor, and adaptive samples along its incident cubics, calculate:

```text
F = w_escape * direction_to_parent_territory
  + w_fill   * outward_normal_into_available_parent_space
  + w_join   * attraction_to_compatible_neighbor_boundary
  + w_smooth * constrained_local_curve_relaxation

velocity_next = damping * velocity + dt * F
proposal = position + clamp_length(dt * velocity_next, step_limit)
```

Escape strength increases with wrong-territory penetration. Fill pressure acts
only on eligible exterior fronts, stops at another protected interior or a shared
seam, and follows the territory field around concavities. Smoothness penalizes
unnecessary bending and uneven spacing; combine it with fill/evidence forces so
ordinary Laplacian shrinkage cannot erase small features. Project prohibited
normal forces away on constrained boundaries.

Translate handles with anchor motion before solving tangent and handle-length
adjustments. Apply forces sampled along a span to its control degrees of freedom
using the cubic basis; long spans must respond even when neither endpoint lies
in a problematic area. Split a span locally with de Casteljau subdivision when
its degrees of freedom cannot express the required bend. Avoid global retracing.

Each tick performs these stages:

1. Query nearby spans and territory using a spatial index and cached fields.
2. Compute forces from the previous accepted state.
3. Propose anchor and handle motion with a bounded step and damping.
4. Solve alpha, protected-seed, and shared-junction constraints together.
5. Validate changed spans and their neighboring contact components. Backtrack
   the step locally when a proposal folds, crosses, or violates a constraint.
6. Commit accepted components to the simulation state; retain the last valid
   geometry for stalled components. Recompute connectivity after welds so a
   shared junction is never accepted in only one of its participating regions.
7. Publish the newest validated curve state when the preview interval is due.

Use displacement, residual forces, unresolved constraints, and several stable
ticks to detect convergence. Zero displacement caused by rejected steps is
“stalled,” not “converged.” A time/tick limit returns the latest validated state
with the affected boundaries identified; it must not silently report success.

## The alpha Bézier is a hard constraint

Use the saved cleaned alpha Bézier as the geometric domain, including its holes
and disconnected components. It remains read-only. Retain original source alpha
and the rejection mask for output opacity and exclusion checks; do not regenerate
the alpha contour from a raster on every fitting run.

An anchor inside the silhouette does not prove that its cubic is inside. Check
entire changed spans against the domain. Use a bounding-volume index, adaptive
Bézier subdivision and robust curve intersection/containment predicates with a
documented source-coordinate tolerance. Conservative subdivision bounds must
certify accepted intervals; fixed sparse sampling is insufficient. Backtrack
unproven candidates. Holes and near-tangent contacts need explicit handling.

Alpha-attached spans reference exact subcurves of the existing alpha contour and
slide along its parameterization. Their shape must agree with the reference;
handles need not themselves lie inside a concave domain if the entire cubic is
valid. Alpha containment outranks smoothing and attraction.

Expanded baselines can initially extend outside alpha. Treat them as input,
not a valid committed fit. Show a distinct **Confining curves to alpha** phase
that moves violating geometry inward and validates it before normal filling.
This phase may preview the pre-existing violation, but must introduce no new
outside excursion and cannot be kept until containment is valid. Split spans at
alpha intersections and attach valid portions to alpha where feasible. If
confinement would destroy an island, change a hole, or violate fixed geometry,
flag that component instead of deleting it. Show its unchanged baseline as a
blocked diagnostic; it is not a successful fitted component.

## Merging means shared curves

Attraction searches nearby opposing boundary spans from different regions, not
just the closest pair of anchors. Require compatible territory, neighboring
interiors on opposite sides, a reachable contact corridor inside alpha, and no
crossing of protected seeds or unrelated edges. Mere proximity across a narrow
feature or alpha hole is not enough.

When compatible spans are within capture distance, align parameter intervals and
split as needed. Establish one canonical cubic with two directed references,
reusing `SeamId`, `SeamReverse`, and `JunctionId` conventions. Both sides use
identical anchors and handles in reverse order. Simulate this seam once, using
the forces from both regions. Positional averaging of two independent curves
on every frame is not a weld.

Preserve C0 continuity everywhere; use G1 tangent continuity along ordinary
smooth boundary chains. Preserve intentional corners. At triple junctions solve
one shared position and per-branch tangents; three incident branches cannot all
form one smooth tangent. Do not force a cosmetic smoothing rule that breaks
coverage or anatomy. Alpha contacts remain governed by the alpha reference.

Prevent self-intersections, loop inversion, island deletion, hole closure, and
crossing of nonincident seams. A weld may join boundary representations without
merging region identities or disconnected islands. Use hysteresis to avoid
join/detach oscillation; accepted seams remain linked unless explicitly detached
or a validated topology operation replaces them.

## Live interaction and transaction model

Clicking **Fit regions** starts from the currently displayed saved curves. This
deliberately replaces the existing implicit restart from `UncollapsedContours`:
clicking again continues the shape the user can see. Provide an explicit
**Reset fit** action to restore the retained expanded baseline, with undo.
Respect deleted regions and explicit pins; edited/manual curves participate in
this explicit command, while automatic acquisition must preserve authored edits.

During a run:

- Keep wheel zoom, zoom controls, pan, visibility toggles, and region inspection
  responsive. Preview updates never reset the viewport or selected region.
- Display actual moving curves, anchors, and handles according to the existing
  visibility options. A temporary highlight can show escaping vertices, active
  contacts, and stalled boundaries; diagnostics must also be selectable by name.
- Offer **Pause**, **Resume**, **Keep result**, and **Cancel**. Pause retains the
  preview. Keep result commits the latest validated checkpoint, excluding blocked
  changes. Cancel restores the exact pre-run document geometry. Normal convergence
  commits automatically.
- Lock geometry mutations and competing calculation/save/export operations while
  the session is active. Keep view navigation independent of that lock. Pins and
  fitting parameters are set before starting; mid-run retuning is future scope.
- Store preview geometry separately from committed document geometry. One accepted
  run is one undo step; frames never create history or mark Output stale. Commit
  marks Output stale once and invalidates affected transferred spans/caches.

Model the lifecycle explicitly: preparing → confining → running ↔ paused →
validating → committed, or cancelled/failed. A worker error discards preview and
retains the pre-run document; local solver stalls can preserve other valid work.
No-op runs create no undo entry. A late result from a cancelled or replaced session
must never overwrite the document. Viewport and selection changes are not undone
by a geometry-only commit or cancellation.

## Streaming and UI scheduling

Extend `WorkerClient` with a typed `fitFrame` event alongside ordinary progress.
Each frame carries request/session ID, input geometry revision, layer ID,
monotonic sequence, simulation tick, phase, changed-region geometry, changed
seams/junctions, and a compact vertex/constraint summary. Serialize only the
affected layer; never send the entire project on every tick.

Coalesce previews to approximately 15–30 updates per second and apply at most
one per render opportunity. Maintain a background shadow graph that consumes
every delta in order, then publish an immutable latest snapshot to the UI.
Dropping dependent deltas without first folding them into that shadow state
would lose vertex motion. Topology changes carry atomic complete replacements
for the affected connected component. Include an initial and final keyframe.

Parse messages and build/freeze WPF geometry off the dispatcher. On the
dispatcher, swap only affected overlay caches and request rendering. Do not run
`RefreshInspector`, `RefreshList`, `graph.Bind`, whole-document serialization,
image reloads, or full `SetRegions` rebuilding for every frame. Keep a bounded
latest-state queue so a slow renderer cannot accumulate seconds of stale motion.

The current cancellation registration kills the worker process. Retain that as
a failure fallback, but add cooperative session commands for pause/resume/finish
and cancel. The worker needs a stdin reader/control queue separate from the
solver loop; control messages cannot wait behind `WorkerClient`'s outstanding
request gate. Check commands between bounded work batches, including preparation
and final validation. Acknowledge the chosen final checkpoint before committing.

## Controls and feedback

Replace the overlap-pixel completion message with visible geometry feedback:

- Running: **Fitting · 126 vertices moving · 8 shared boundaries**.
- Settled: **Fit settled · 11 regions updated**.
- Partial: **Fit stopped · 2 boundaries need attention**, with a selectable issue
  that focuses the relevant boundary and states its concrete constraint.
- No movement: **No vertices moved**, followed by the actionable reason when one
  exists, such as all candidates being pinned or ambiguous evidence.

These are example localized strings, not measured results. Pixel-area changes
can remain in diagnostic logs but are not the user-facing success criterion.

Expose a small set of meaningful controls: movement speed, join distance, and
smoothness, plus an advanced runtime limit. Alpha confinement is unconditional;
an optional edge-attraction setting may change how eagerly curves reach alpha,
but can never permit an escape. Retire the existing whole-run movement cap as
the default stopping barrier: a small per-tick step should allow substantial
travel over time. If a total displacement guard is retained as an advanced
option, report explicitly when it prevents further movement.

Do not reinterpret saved `collapseMaxMovement` as per-tick speed or silently turn
`collapseFollowAlpha=false` into permission to leave alpha. Add versioned live-fit
settings with explicit defaults and migration. Preserve legacy data for loading
and reset, while new runs use the new version. Persist accepted curves and shared
identities; transient velocity and queued previews are not project data.

Put explanations of force behavior and controls behind compact accessible `?`
tooltips, available on keyboard focus as well as hover. Actions, current status,
validation failures, and constraints requiring a decision remain visible.

## Implementation sequence

| Step | Files and concrete deliverable |
| --- | --- |
| 1. Session and protocol | `Models.cs`, `WorkerClient.cs`, `backend/worker.py`: versioned session DTOs, ordered curve frames, cooperative controls, stale-result rejection. |
| 2. Responsive preview | `MainWindow.CollapseSettings.cs`, `MainWindow.cs`, `Controls/ImageCanvas.Regions.cs`, `Controls/ImageCanvas.cs`: dedicated fitting lifecycle, navigation independent of edit lock, transient overlay patches and viewport preservation. |
| 3. Vertex solver | New `backend/region_fit_live.py`, integrated through `backend/region_editing.py`: synchronous local ticks, territory fields, escape/fill forces, anchor/handle motion, certified alpha constraints and local backtracking. |
| 4. Shared boundaries | New solver plus `SharedRegionGeometry.cs`: canonical seams, local subdivision, junction constraints and constrained smoothing. |
| 5. Commit and persistence | `HistorySnapshot.cs`, `Models.cs`, region editing and output invalidation: one undo transaction, explicit baseline reset, save/load parity and evidence preservation. |
| 6. Replace old flow | `MainWindow.CollapseSettings.cs`, `Localization/strings.csv`, acquisition/refit integration: geometry status, new settings, shared solver for all fitting entry points, updated current feature documentation. |

Deliver a visible moving-vertex fixture with working zoom at step 2, using
synthetic streamed geometry, before wiring the complete solver. Then verify real
force-driven motion at step 3. Do not treat a new status label on the old raster
finalizer as completion of this overhaul.

## Acceptance tests and performance targets

Tests must prove geometry behavior and interaction, not just counters:

1. A misplaced boundary visibly escapes wrong territory. Assert anchor/handle
   coordinate changes and preserved IDs across multiple intermediate frames.
2. Two seeded regions advance across an interior gap, meet, and share one exact
   cubic. The remaining free exterior reaches alpha without either region
   absorbing the other's protected seed.
3. A cubic with endpoints inside alpha but a bulge outside is rejected or
   corrected. Repeat with a hole, concavity, near-tangent contact, and two nearby
   disconnected alpha islands. Verify the saved alpha geometry is unchanged.
4. Expanded curves outside alpha enter the explicit confinement phase. An
   impossible component is visibly blocked; unrelated valid motion survives.
5. Thin regions, contained regions, intentional corners, islands, and triple
   junctions survive. Unsupported duplicate evidence produces an inspectable
   ambiguity instead of silent deletion or a random split.
6. Merge differently sampled boundaries and assert exact reversed control points
   on both sides. Save/load, subsequent shared editing, and undo/redo retain this.
7. Exercise actual WPF zoom/pan event paths repeatedly while real frames arrive.
   Assert viewport changes, curve updates before completion, stable selection,
   and no unbounded dispatcher queue. Include a physical interaction walkthrough.
8. Pause/resume, keep, cancel, worker failure, and stale/out-of-order responses
   preserve transaction rules. Cancellation restores exact starting geometry;
   accepted fitting creates exactly one undo step and marks Output stale once.
9. Evidence assets remain byte-identical. Creation, recalculation and refit still
   apply full independent expansion before optional fitting. Exclusive cut
   accounting remains separate and the unlabeled remainder yields to named curves.
10. Output uses the committed displayed curves without a hidden fitting retrace.
    Verify exclusive accounting separately from overlapping visible coverage,
    retained source RGB, source-alpha limits, and saved rejection exclusions.

Initial performance targets, to measure rather than claim: status/cancel available
within 100 ms; first geometric update within 500 ms on a warm representative
fixture; navigation response under 50 ms at p95; UI frame application under 8 ms
at p95; moving previews at least 15 Hz on that fixture; cooperative stop/pause
acknowledgment within 250 ms. Show preparing/validation progress immediately when
cold startup or complex constraints exceed these targets.

Benchmark both small synthetic cases and the previously documented 1,585 × 2,967
saved layer if its fixture is available. Record hardware, cold/warm state, region
and vertex counts, preparation time, first-motion latency, frame cadence, input
latency, validation time, memory, and time to settle. Broad-phase spatial queries,
local dirty sets, cached territory fields, and adaptive span checks should dominate
the implementation; repeated full-layer rasterization must not dominate each tick.

The overhaul is complete when the user can watch the real Bézier vertices flee,
fill and join while navigating the canvas, then keep or undo exactly those curves.
