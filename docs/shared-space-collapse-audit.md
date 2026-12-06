# Shared-space collapse implementation audit

Audited acquisition/refit, shared geometry, desktop editing, project validation,
and queued Output rendering. Fixes are covered by reproducible regressions.

| Issue reproduced | Fix |
| --- | --- |
| Single-prompt creation with collapse crashed in unplanned ownership progress | Schedule ownership/parts work and finalization for that acquisition path |
| Progress could reach completion before relaxation ran | Track finalization as pending work until geometry and remainder finish |
| An unrelated contour was refitted when another pair overlapped | Restrict replacement to changed masks or actual incident shared edges |
| Partial refit fitted a conflicting copy of an authored seam and produced unsavable geometry | Validate the complete proposed shared graph and roll back on disagreement; discard links to rejected alpha proposals |
| Legacy/part regions serialized nullable algorithm versions that validation rejected | Accept missing/null versions while rejecting invalid non-null values |
| Editing beside a deleted neighbor failed shared-curve validation | Exclude tombstones from live graph agreement checks |
| Detaching one participant removed the remaining neighbors' junction identity | Retain a node while another shared edge is incident to it |
| Split button remained enabled for welded geometry although the action was blocked | Disable it until detachment |
| Output cache ignored seams, junctions, evidence mode, and fill groups | Include them and the algorithm version in the build signature |
| Independent mask rounding erased faint alpha or accumulated compositing error | Quantize visible contributions first and assign the residual to a deterministic participant |
| Quantization could leave an empty cut and abort rendering | Keep evidence/ownership, mark it Shared, omit it from Output, and bypass image/GPU preparation |
| Malformed duplicate edges, mismatched nodes, or invalid diagnostics could pass loading | Validate graph identities, node positions, and report values |

Algorithm version is now 2. Existing enabled results show as stale until an
explicit recalculation/refit; ordinary Output continues to use saved geometry.
Rollback diagnostics describe committed movement and count only edges with more
than one remaining participant. The queue reserves more memory for joint coverage.

## Verification

Final audit run: **137 backend tests passed**, **17 desktop checks passed**, and
the Release build completed with zero warnings and errors. The backend total is
92 region/progress/outline tests plus 45 project, cleanup, cache, Output, and cut-job
tests. `git diff --check` reported no whitespace errors.

`tests/test_region_relax.py` includes partial refit and single-prompt merge,
unrelated geometry preservation, nullable legacy metadata, deleted neighbors,
malformed graph/report rejection, cache invalidation, alpha values 1–255 with
3 and 16 overlapping participants, and empty-cut rendering/save/reload/cache reuse.
The desktop `--shared-space-test` also checks remaining junction movement after
detachment and saving an edit beside a deleted region.

Relevant integration suites cover regions/outline/progress, cleanup, project
rules, incremental Output, explicit Output recalculation, and asynchronous cut
jobs. Reports and screenshots are in `artifacts/shared-space` and audit test logs
in `artifacts/collapse-audit-*`.

## Remaining limits

The solver retains its documented conservative skips and layer-level rollback.
Curve safety relies on bounded fitting, sampled displacement, raster topology,
and graph agreement; it is not a full analytic cubic-intersection proof. Large
production documents still need performance profiling. A faint output participant
can receive no representable 8-bit contribution; its ownership is retained while
its empty rendered cut is omitted. Composited alpha is conserved within one byte.
