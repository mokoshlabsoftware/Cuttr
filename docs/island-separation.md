# Alpha-island separation

Enable **Separate alpha islands** in the inspector and press **Process**. It is
enabled by default, including when older projects are next processed. Existing
saved cuts stay as they are until processing. Turning it off rebuilds the usual
one-selection-per-prompt output from cached masks, with overlap ownership still
applied. Changing this setting does not require fresh SAM inference.

## How regions become cuts

1. Intersect the raw SAM selection with nonzero source alpha. Partial alpha is
   retained exactly in the exported pixels.
2. Find 8-connected components, so diagonally touching pixels stay connected.
3. Split when there are 2–8 substantial components. Each must contain at least
   8 pixels, 2% of the visible selection, and 10% of the largest component.
   Smaller components belong to the nearest substantial component by bounding
   box distance. No selected pixels are discarded. Very fragmented masks stay
   together to avoid generating many accidental layers.
4. Combine near-equivalent detections of the same semantic part when at least
   one detection came from an island split and their intersection over union
   is at least 90%. The higher-confidence detection wins (with deterministic
   tie-breaking), retaining the union of both regions so edge slivers do not
   become redundant layers. Different source layers are always independent.
5. Apply the existing containment/anatomy ownership rules. A small hand, eye,
   or other contained detail keeps priority over its parent. Subtracting other
   parts does not trigger another split: a newly disconnected parent may still
   represent one anatomical part.
6. Verify that overlap removal retains the complete raw selection union. Collect
   every remaining visible source pixel into a single **unlabeled** layer per
   source marked for cutting. This includes a whole source when no prompt finds
   a mask (or no prompts are connected). Unmarked sources stay outside processing.
   The combined cuts and remainder must cover each visible source coordinate
   exactly once; a failed preservation check aborts processing.

## Identity, naming, and editing

Two horizontally separated regions use **image left** and **image right** names.
Other arrangements use numbered islands. These are spatial labels, not an
anatomical-side prediction. The original prompt and model confidence remain
visible in the inspector. Confidence is inherited from the original selection;
it is not a new confidence estimate for each island.

Cut identities derive from their raw island geometry and original prompt cache
identity. Reprocessing the same masks, including after save/reopen, preserves
each cut's visibility, output folder, and outline/feather override. A prompt can
have multiple cuts but still counts as one cached SAM request. Each derived
result retains the full original mask, including Shared results, so removing a
competing prompt restores the surviving prompt's evidence.

Legacy prompt-wide outline settings continue to apply to all islands. Editing
one island materializes separate overrides, preserving its siblings' values.
Both normal and outlined PSD exports use the distinct island names. Normal
layers use the rasterized final Bezier island shapes while their exclusive
binary ownership masks remain separate. The outlined pass starts from each
Bezier raster; expansion and feathering may intentionally overlap neighboring
cuts further.

Outline data is prepared automatically at the end of Process and travels with
the portable project. Original cut opacity is protected when feathering added
edges. The unlabeled remainder is unchanged in the outlined PSD and does not
count as a SAM request. Its visibility and folder placement survive reprocessing.

Alpha separation is a heuristic for disconnected visible parts. It cannot
separate touching legs or infer which disconnected fragments belong to the same
anatomical object. Review cuts before rigging; turn splitting off if a fragmented
selection should remain a single layer.

## Verification

```powershell
.\.venv\Scripts\python.exe -m unittest discover -s tests -p 'test_*.py' -v
.\.venv\Scripts\python.exe tests/check_separation_example.py
.\.venv\Scripts\python.exe tests/create_island_fixture.py
dotnet build src/Cuttr.App/Cuttr.App.csproj -c Release
.\build\dotnet\bin\Cuttr.App\Release\net8.0-windows\Cuttr.App.exe --islands-test
```

The synthetic regressions cover alpha gaps, diagonal connectivity, tiny marks,
fragmentation limits, bilateral duplicates, near-duplicate edge recovery,
containment, source isolation, source RGB and Bezier alpha, portable cache reuse, independent
cut state, toggling, and the outlined PSD. The WPF harness checks serialization,
independent settings, the actual splitting checkbox, cached reprocessing,
isolation, and export; it writes `build/artifacts/islands/ui-report.json` and `ui.png`.
The real-example regression checks all 53 saved SAM requests without inference,
complete selected-pixel coverage, exclusive ownership, and deterministic reload.
