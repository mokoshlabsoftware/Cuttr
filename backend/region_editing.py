"""CPU-only curve refitting and editable ownership partitions.

rawMask assets are immutable: SAM unions live on source regions; ownership
baselines live on part regions. Neither is replaced by rasterized edits.
"""
import copy
import hashlib
import math
import sys

import numpy as np
from PIL import Image
from scipy.ndimage import binary_fill_holes, distance_transform_edt

from regions import trace_region, rasterize, validate_regions
from region_expand import expand_region, outline_region, validate_radius as validate_outline_radius
from separation import island_regions, island_name, remove_artifact_islands
from region_relax import finalize, settings as collapse_settings

REGION_CALCULATION_VERSION = 3


def cap_region_holes(pixels, enabled):
    """Fill enclosed gaps in transient evidence without mutating its source."""
    return binary_fill_holes(pixels) if enabled and pixels.any() else pixels


def _bounds_text(pixels):
    """Integer pixel bbox as [left,top,right,bottom]; '-' when empty."""
    if not pixels.any():
        return '-'
    ys, xs = np.nonzero(pixels)
    return '[%d,%d,%d,%d]' % (xs.min(), ys.min(), xs.max()+1, ys.max()+1)


class RegionEditing:
    def fit_cached_regions(self, doc, options, emit_frame=None, control=None):
        """Fit saved Beziers only; never rerun SAM, cleanup, dilation or tracing of evidence."""
        self.validate(doc)
        options = options or {}
        layer_id = options.get('layerId')
        layer = next((l for l in doc['layers'] if l['id']==layer_id and l['hasPixels'] and l.get('kind')!='group'),None)
        if layer is None:
            raise ValueError('Select a source layer for region fitting.')
        current = [r for r in doc.get('sourceRegions',[]) if r['layerId']==layer_id]
        if not any(r.get('isAlpha') and not r.get('isRejected') for r in current):
            raise ValueError('Create regions and their cleaned alpha cutout before fitting.')
        movable = {r['id'] for r in current if not r.get('isAlpha') and not r.get('deleted') and r['contours']}
        if not movable:
            raise ValueError('This layer has no cached Bezier regions to fit.')
        updated = copy.deepcopy(doc)
        updated['collapseSharedSpaces'] = True
        for region in updated['sourceRegions']:
            if region['id'] in movable and region.get('rawMask') and not region['cacheKey'].startswith('manual:'):
                region['collapseEvidenceOwnership'] = True
        with Image.open(self.path(layer['image'])) as source:
            rgba = np.array(source.convert('RGBA'))
        rejected = np.zeros(rgba.shape[:2],bool)
        evidence = {}
        for r in current:
            if r.get('isRejected') and r.get('rawMask'):
                with Image.open(self.path(r['rawMask'])) as mask:
                    rejected |= np.asarray(mask)>0
            if r['id'] in movable and r.get('rawMask'):
                with Image.open(self.path(r['rawMask'])) as mask:
                    evidence[r['id']] = np.asarray(mask) >= 128
        alpha = rgba[:, :, 3].copy()
        alpha[rejected] = 0
        session = options.get('sessionId')
        revision = int(options.get('geometryRevision') or 0)
        fitted = finalize(updated['sourceRegions'], alpha, updated, layer_id, movable, self.progress,
                          emit_frame=emit_frame, control=control, evidence=evidence,
                          session_id=session, geometry_revision=revision)
        updated['sourceRegions'] = [r for r in updated['sourceRegions'] if r['layerId'] != layer_id] + fitted
        # This explicit action does not change the automatic-acquisition switch.
        updated['collapseSharedSpaces'] = doc.get('collapseSharedSpaces',False)
        updated['outputStale'] = True
        self.validate(updated)
        return updated

    def finish_refit_cleanup(self, doc, layer, regions, rejected):
        """Run the post-ownership artifact check from cached evidence, without SAM."""
        rgba, source_rejected, _, _ = self.clean_source(doc, layer)
        alpha = rgba[:, :, 3].copy(); alpha[source_rejected] = 0
        groups = {}
        for r in regions:
            if r['layerId'] == layer['id'] and not r.get('isAlpha') and not r.get('deleted'):
                groups.setdefault(r['prompt'].casefold(), []).append(r)
        entries = []
        for group in groups.values():
            first = group[0]
            entry = dict(id=first['cacheKey'], cacheKey=first['cacheKey'], layerId=layer['id'], layerName=layer['name'],
                         prompt=first['prompt'], confidence=first.get('confidence', 1), rawMask=first.get('rawMask'), status='Mask ready')
            _, exact = self.source_prompt_regions(doc, layer, entry, alpha, group, preserve_previous=True)
            combined = np.zeros(alpha.shape, dtype=np.uint8)
            for i, r in enumerate(group):
                mask = (exact[i].astype(np.uint8)*255 if exact is not None and exact[i] is not None else
                        np.asarray(rasterize(r, (layer['width'], layer['height']))))
                np.maximum(combined, mask, out=combined)
            entry['_regionMask'] = self.png(Image.fromarray(combined), 'masks')
            entry['rawMask'] = entry.get('rawMask') or entry['_regionMask']
            rejected |= entry.pop('_rejectedPixels', np.zeros_like(rejected))
            entries.append(entry)
        cleaned = self.filtered_layer(dict(layer, cut=True), rgba, rejected)
        counts = self.separate([cleaned], entries, doc.get('splitIslands', True))
        if any(r['layerId'] == layer['id'] and (r.get('edited') or r.get('deleted')) for r in doc.get('partRegions', [])):
            _, counts = self.editable_parts(dict(doc, layers=[cleaned]), entries, preserve_previous=True)
        self.remove_artifact_layers(entries, doc.get('artifactThreshold', 0), counts, {layer['id']:rejected})
        return rgba, rejected

    def finalize_cleaned_regions(self, doc, regions, parts, cleanup, originals, movable=None):
        """Shared cleanup barrier for acquisition and offline refit."""
        result = copy.deepcopy(regions)
        for layer in originals:
            if layer['id'] not in cleanup:
                continue
            rgba, rejected = cleanup[layer['id']]
            alpha = rgba[:, :, 3].copy()
            alpha[rejected] = 0
            current = [r for r in result if r['layerId'] == layer['id']]
            final_task = ('finalize',layer['id'])
            tracked = self.region_progress is not None and final_task in self.region_progress.tasks
            if tracked:self.region_progress.begin(final_task)
            self.progress(f"Finalizing cleaned boundaries / {layer['name']}", 0, 0)
            finalized = finalize(current, alpha, doc, layer['id'], movable, self.progress)
            result = [r for r in result if r['layerId'] != layer['id']] + finalized
            report = next(r['collapseReport'] for r in finalized if r.get('isAlpha') and not r.get('isRejected'))
            print(f"[region fitting] {layer['name']}: {report}", file=sys.stderr)
            if collapse_settings(doc)['collapseSharedSpaces']:
                named = np.zeros(alpha.shape, dtype=bool)
                for r in finalized:
                    if not r.get('isAlpha') and not r.get('deleted'):
                        named |= np.asarray(rasterize(r, (layer['width'], layer['height']))) >= 128
                for part in parts:
                    if part['layerId'] == layer['id'] and part.get('isUnlabeled') and not part.get('edited') and not part.get('deleted'):
                        # Remainder is derived last and never competes with named outlines.
                        remainder = (alpha > 0) & ~named
                        part['contours'] = trace_region(remainder, alpha, layer['id'], **self.curve_options(doc))['contours']
            if tracked:self.region_progress.advance()
        return result

    def output_from_saved_regions(self, doc, outline=0):
        """Render saved curves without acquiring evidence or refitting source regions.

        Ownership and any missing derived part boundaries are output work. Saved
        source curves (including deleted regions and rejected-pixel diagnostics)
        remain immutable, regardless of the current acquisition settings/prompts.
        """
        updated = copy.deepcopy(doc)
        layers = [self.output_layer(layer, doc.get('sourceRegions', [])) for layer in doc['layers']]
        working = dict(doc, layers=layers)
        results = []
        for layer in layers:
            if not layer['cut'] or not layer['hasPixels']:
                continue
            groups = {}
            for region in doc.get('sourceRegions', []):
                if region['layerId'] == layer['id'] and not region.get('isAlpha') and not region.get('deleted'):
                    groups.setdefault(region['prompt'].casefold(), []).append(region)
            for group in groups.values():
                first = group[0]
                pixels = np.zeros((layer['height'], layer['width']), dtype=np.uint8)
                for region in group:
                    np.maximum(pixels, np.asarray(rasterize(region, (layer['width'], layer['height']))), out=pixels)
                mask = self.png(Image.fromarray(pixels), 'masks')
                # Preserve genuine SAM evidence; curve-only selections use a
                # separate cache namespace so they cannot masquerade as SAM masks.
                raw = first.get('rawMask')
                has_evidence = raw and self.path(raw).is_file() and not first['cacheKey'].startswith('manual:')
                key = first['cacheKey'] if has_evidence else self.content_hash(
                    ['saved-curves-v1', layer['id'], first['cacheKey'], first['prompt'].casefold()])
                results.append(dict(id=key, cacheKey=key, layerId=layer['id'], layerName=layer['name'],
                    prompt=first['prompt'], confidence=first.get('confidence', 1.0), status='Mask ready',
                    rawMask=raw if has_evidence else mask, _regionMask=mask, image=None, mask=None,
                    visible=True, left=0, top=0, width=0, height=0))
        separation = self.separate(layers, results, doc.get('splitIslands', True))
        named_outlines = {}
        for layer in layers:
            union = np.zeros((layer['height'], layer['width']), dtype=bool)
            for region in doc.get('sourceRegions', []):
                if (region['layerId'] == layer['id'] and not region.get('isAlpha')
                        and not region.get('deleted')):
                    union |= np.asarray(rasterize(region, (layer['width'], layer['height']))) >= 128
            named_outlines[layer['id']] = union
        parts, coverage = self.editable_parts(working, results, preserve_previous=True,
                                              outline=outline, named_outlines=named_outlines)
        for field in ('parentChildCollapses', 'parentChildReassignedPixels'):
            coverage[field] = separation[field]
        self.remove_artifact_layers(results, doc.get('artifactThreshold', 0), coverage)
        prior = {r['id']: r for r in doc['results'] + doc['outputs']}
        for entry in results:
            previous = prior.get(entry['id']) or prior.get(entry['cacheKey']) or {}
            entry['visible'] = previous.get('visible', True)
            if 'layerFolders' in doc:
                entry['folderId'] = previous.get('folderId')
        # Force fresh rendering as well as fresh ownership, even if pixel hashes
        # match. The explicit command is the recovery path for suspect cut assets.
        render_doc = dict(working, results=[], outputs=[])
        for layer in layers:
            ready = [r for r in results if r['layerId'] == layer['id'] and r['status'] == 'Ready']
            if ready:
                self.queue_cuts(render_doc, layer, ready, doc.get('sourceRegions', []), part_regions=parts)
        for entry in results:
            entry.pop('_regionMask', None)
        updated.update(results=results, outputs=[copy.deepcopy(r) for r in results if r['status'] == 'Ready'],
                       partRegions=parts, hasProcessed=True, outputStale=False)
        updated['metrics'] = dict(generated=0, reused=0, requested=0, masks=len(updated['outputs']),
            shared=sum(r['status'] == 'Shared' for r in results),
            removedPixels=sum(r.get('removedPixels', 0) for r in results),
            **coverage, coverageVerified=coverage['artifactPixels'] == 0)
        return updated

    def clean_source(self, doc, layer):
        """Immutable source cleanup, shared by acquisition, previews and refits."""
        with Image.open(self.path(layer['image'])) as source:
            rgba = np.array(source.convert('RGBA'))
        alpha = rgba[:, :, 3]
        kept, count, area = remove_artifact_islands(alpha > 0, alpha,
            doc.get('artifactThreshold', 0), doc.get('minIslandAlpha', 4))
        rejected = (alpha > 0) & ~kept
        return rgba, rejected, count, area

    def filtered_layer(self, layer, rgba, rejected):
        """Transient processing source; original source assets stay untouched."""
        if not (rejected & (rgba[:, :, 3] > 0)).any():
            return dict(layer)
        rgba = rgba.copy()
        rgba[rejected, 3] = 0
        digest = self.content_hash([layer['image'], hashlib.sha256(np.packbits(rejected).tobytes()).hexdigest()])
        asset = 'clean-sources/' + digest + '.png'
        path = self.path(asset)
        if not path.is_file():
            path.parent.mkdir(parents=True, exist_ok=True)
            Image.fromarray(rgba).save(path)
        return dict(layer, image=asset, _originalImage=layer.get('_originalImage', layer['image']))

    def output_layer(self, layer, regions):
        diagnostic = next((r for r in regions if r['layerId'] == layer['id'] and r.get('isRejected')), None)
        if diagnostic is None or not diagnostic.get('rawMask'):
            return layer
        with Image.open(self.path(layer['image'])) as source, Image.open(self.path(diagnostic['rawMask'])) as mask:
            return self.filtered_layer(layer, np.array(source.convert('RGBA')), np.asarray(mask) > 0)

    def rejection_region(self, layer, rgba, rejected):
        region = trace_region(rejected, rgba[:, :, 3], layer['id'],
            prompt='Rejected pixels', cache_key='rejected:'+layer['fingerprint'], is_alpha=True,
            tolerance=.1)
        region.update(isRejected=True, rawMask=self.png(Image.fromarray(rejected.astype(np.uint8)*255), 'masks'))
        return region

    @staticmethod
    def log_artifact_cleanup(layer, prompt, minimum_area, minimum_alpha, dropped, dropped_pixels,
                             details, stage='before region outline'):
        """Write bounded, concrete evidence for every selection cleanup pass."""
        if not dropped:
            return
        items = []
        for item in details:
            bounds = ','.join(str(value) for value in item['bounds'])
            alpha = f"{item['meanAlpha']:.2f}%" if item['meanAlpha'] is not None else 'disabled'
            items.append(f"{item['area']}px@[{bounds}] ({'+'.join(item['reasons'])}; alpha={alpha})")
        if dropped > len(details):
            items.append(f"... {dropped - len(details)} more clumps")
        print(f"[artifact cleanup] {layer['name']} / {prompt}: deleted {dropped} clumps / "
              f"{dropped_pixels} selection pixels {stage}; area threshold=<{minimum_area}px; "
              f"alpha threshold=<{minimum_alpha:g}%; details=" + '; '.join(items) +
              "; raw SAM mask retained; deleted pixels excluded from output", file=sys.stderr)

    @staticmethod
    def region_calculation_matches(region, doc, outline):
        """True when immutable evidence was already fitted with these settings."""
        return (region.get('calculationVersion') == REGION_CALCULATION_VERSION and
                region.get('outlineRadius', 0) == outline and
                region.get('curveTolerance', 1.0) == doc.get('curveTolerance', 1.0) and
                region.get('curveMaxSpan', 64) == doc.get('curveMaxSpan', 64) and
                region.get('splitIslands', True) == doc.get('splitIslands', True) and
                region.get('capHoles', False) == doc.get('capHoles', False) and
                region.get('artifactThreshold', 0) == doc.get('artifactThreshold', 0) and
                region.get('minIslandAlpha', 4) == doc.get('minIslandAlpha', 4))

    def source_prompt_regions(self, doc, layer, entry, alpha, previous, outline=0, preserve_previous=False):
        """Split SAM evidence before ownership, keeping each island editable.

        Returns the regions plus their immutable evidence pixels for callers
        that need provenance. Ownership itself rasterizes the finished curves.
        Each raw selection gets its full outline before tracing or ownership.
        Islands retain their evidence identity but never block one another.
        """
        if preserve_previous and previous and any(not r.get('rawMask') for r in previous):
            return copy.deepcopy(previous), None
        if not entry.get('rawMask'):
            return (copy.deepcopy(previous), None) if preserve_previous else ([], [])
        stored_path = self.path(entry['rawMask'])
        if not stored_path.is_file():
            return (copy.deepcopy(previous), None) if preserve_previous else ([], [])
        with Image.open(stored_path) as mask:
            pixels = (np.asarray(mask) >= 128) & (alpha > 0)
        # Artifacts never become regions: detached components below the area
        # or mean-alpha floor drop out before island splitting and the outline.
        # Keep rejected evidence for the red diagnostic overlay, never ownership.
        minimum_area = doc.get('artifactThreshold', 0)
        minimum_alpha = doc.get('minIslandAlpha', 4)
        cap_holes = doc.get('capHoles', False)
        details = []
        original = pixels
        pixels, dropped, dropped_pixels = remove_artifact_islands(
            pixels, alpha, minimum_area, minimum_alpha, details)
        entry['_rejectedPixels'] = original & ~pixels
        if previous and not any((r.get('collapseSettings') or {}).get('collapseSharedSpaces') for r in previous) and any(r.get('artifactThreshold', 0) != minimum_area or
                            r.get('minIslandAlpha', 4) != minimum_alpha for r in previous):
            preserve_previous = False
        entry['_preOutlineArtifactIslands'] = dropped
        entry['_preOutlineArtifactPixels'] = dropped_pixels
        self.log_artifact_cleanup(layer, entry['prompt'], minimum_area, minimum_alpha,
                                  dropped, dropped_pixels, details)
        deleted = {r['islandKey']: r for r in doc.get('sourceRegions', []) if preserve_previous and r.get('islandKey') and
                   r.get('deleted') and r['layerId'] == layer['id'] and r.get('sourceFingerprint') == layer['fingerprint'] and
                   r['prompt'].casefold() == entry['prompt'].casefold()}
        islands = island_regions(pixels) if doc.get('splitIslands', True) or deleted or (preserve_previous and any(r.get('islandKey') for r in previous)) else []
        if len(islands) < 2:
            islands = [dict(bounds=(0, 0, layer['width'], layer['height']), pixels=pixels)]
        if preserve_previous and previous:
            exact = []
            for region in previous:
                if (region.get('edited') and not region.get('collapseEvidenceOwnership')) or region.get('deleted') or region['cacheKey'].startswith('manual:'):
                    exact.append(None)
                elif not region.get('islandKey'):
                    exact.append(cap_region_holes(pixels, cap_holes))
                else:
                    island = next((i for i in islands if i.get('islandKey') == region['islandKey']), None)
                    selected = None
                    if island is not None:
                        selected = np.zeros_like(pixels)
                        x, y, w, h = island['bounds']
                        selected[y:y+h, x:x+w] = island['pixels']
                        selected = cap_region_holes(selected, cap_holes)
                    exact.append(selected)
            return copy.deepcopy(previous), exact
        # Normal Output returned above and preserves saved geometry. Explicit
        # calculation replaces every old region, including edits and deletion
        # tombstones, while still allowing its immutable raw mask to be reused.
        old = {}
        result = []
        exact = []
        for index, island in enumerate(islands):
            if island.get('islandKey') in deleted:
                result.append(copy.deepcopy(deleted[island['islandKey']]))
                exact.append(None)
                continue
            selected = np.zeros_like(pixels)
            x, y, w, h = island['bounds']
            selected[y:y+h, x:x+w] = island['pixels']
            region = copy.deepcopy(old.get(island.get('islandKey')))
            # Ownership follows the exact evidence for untouched regions and the
            # authored geometry (rasterized by the caller) for edited/manual ones.
            ownership = cap_region_holes(selected, cap_holes)
            exact.append(None if region is not None and
                         (region.get('edited') or region['cacheKey'].startswith('manual:')) else ownership)
            if region is None:
                grown = outline_region(selected, outline)
                tracing = cap_region_holes(grown, cap_holes)
                # A grown outline reaches into transparent space; without one,
                # keep tracing clipped to the exact source silhouette.
                region = trace_region(tracing, alpha, layer['id'], entry['prompt'], entry['cacheKey'],
                                      clip_alpha=outline == 0 and not cap_holes, **self.curve_options(doc))
                if outline > 0:
                    region['_expansionStats'] = dict(evidencePixels=int(selected.sum()),
                        addedPixels=int((grown & ~selected).sum()))
                # Expansion proof for the [region] log: the island bbox before
                # the outline (_evidenceBounds) and the mask bbox right after
                # it (_outlineBounds) bracket the expansion step exactly, free
                # of curve-fitting tolerance and Bezier handle overshoot.
                if selected.any():
                    ys, xs = np.nonzero(selected)
                    region['_evidenceBounds'] = (int(xs.min()), int(ys.min()), int(xs.max())+1, int(ys.max())+1)
                if outline > 0 and grown.any():
                    ys, xs = np.nonzero(grown)
                    region['_outlineBounds'] = (int(xs.min()), int(ys.min()), int(xs.max())+1, int(ys.max())+1)
                    # The unlabeled remainder expands in a second step against
                    # every named region's finished outline (editable_parts).
                    region['_grownMask'] = tracing
                region['outlineRadius'] = outline
                region.update(curveTolerance=doc.get('curveTolerance', 1.0),
                              curveMaxSpan=doc.get('curveMaxSpan', 64), splitIslands=doc.get('splitIslands', True),
                              capHoles=cap_holes,
                              artifactThreshold=doc.get('artifactThreshold', 0),
                              minIslandAlpha=doc.get('minIslandAlpha', 4),
                              calculationVersion=REGION_CALCULATION_VERSION)
                if len(islands) > 1:
                    region.update(id=region['id']+':island:'+island['islandKey'], islandKey=island['islandKey'],
                                  islandIndex=index+1, islandCount=len(islands), displayName=island_name(entry['prompt'], index, islands))
            result.append(region)
        return result, exact

    @staticmethod
    def curve_options(doc):
        tolerance, span = doc.get('curveTolerance', 1.0), doc.get('curveMaxSpan', 64)
        if type(tolerance) not in (int, float) or not math.isfinite(tolerance) or not .1 <= tolerance <= 8:
            raise ValueError('Curve tolerance must be between 0.1 and 8 pixels.')
        if type(span) is not int or not 8 <= span <= 256:
            raise ValueError('Curve fit span must be between 8 and 256 pixels.')
        return dict(tolerance=tolerance, max_span=span)

    def refit_regions(self, doc, options):
        self.validate(doc)
        fitting = self.curve_options(doc)
        options = options or {}
        outline = options.get('regionOutline', 0)
        cap_holes = doc.get('capHoles', False)
        validate_outline_radius(outline)
        ids = options.get('regionIds', [])
        if not isinstance(ids, list) or not ids or any(not isinstance(i, str) for i in ids):
            raise ValueError('Select regions to recalculate.')
        updated = copy.deepcopy(doc)
        selected = [r for r in updated.get('sourceRegions', []) + updated.get('partRegions', []) if r['id'] in ids]
        if len(selected) != len(set(ids)):
            raise ValueError('A selected region no longer exists.')
        cleanup = {}
        # Refit the complete previously welded component from its saved baseline.
        # Unrelated neighbors stay fixed and never trigger SAM inference.
        if collapse_settings(doc)['collapseSharedSpaces']:
            linked = {v.get('seamId') for r in selected for c in r['contours'] for v in c['vertices']} - {None}
            changed = True
            while changed:
                changed = False
                for r in updated.get('sourceRegions', []):
                    seams = {v.get('seamId') for c in r['contours'] for v in c['vertices']} - {None}
                    if not r.get('isAlpha') and not r.get('deleted') and (not r.get('edited') or r.get('collapseEvidenceOwnership')) and r not in selected and seams & linked:
                        selected.append(r); linked |= seams; changed = True
        for region in selected:
            if region.get('deleted') or region.get('isAlpha') or not region.get('rawMask'):
                raise ValueError('This region has no stored mask to recalculate.')
            layer = next(l for l in doc['layers'] if l['id'] == region['layerId'])
            rgba, rejected, _, _ = self.clean_source(doc, layer)
            clean_alpha = rgba[:, :, 3].copy()
            clean_alpha[rejected] = 0
            # Rebuild diagnostics from immutable evidence so lowering a threshold
            # restores pixels instead of retaining an old rejection overlay.
            for evidence in doc.get('sourceRegions', []):
                if evidence['layerId'] != layer['id'] or evidence.get('isAlpha') or evidence.get('deleted') or not evidence.get('rawMask'):
                    continue
                with Image.open(self.path(evidence['rawMask'])) as raw:
                    original = (np.asarray(raw) >= 128) & (clean_alpha > 0)
                kept, _, _ = remove_artifact_islands(original, clean_alpha,
                    doc.get('artifactThreshold', 0), doc.get('minIslandAlpha', 4))
                rejected |= original & ~kept
            with Image.open(self.path(layer['image'])) as source, Image.open(self.path(region['rawMask'])) as mask:
                if mask.size != source.size:
                    raise ValueError('Stored mask dimensions do not match the source.')
                alpha = clean_alpha
                pixels = np.asarray(mask) >= 128
                if region.get('partId'):
                    alpha = np.where(rejected, 0, alpha)
                minimum_area = doc.get('artifactThreshold', 0)
                minimum_alpha = doc.get('minIslandAlpha', 4)
                details = []
                before = pixels & (alpha > 0)
                pixels, dropped, dropped_pixels = remove_artifact_islands(before, alpha,
                    minimum_area, minimum_alpha, details)
                rejected |= before & ~pixels
                self.log_artifact_cleanup(layer, region.get('prompt', 'selection'),
                                          minimum_area, minimum_alpha, dropped, dropped_pixels,
                                          details, 'before region refit outline')
                if region.get('islandKey') and not region.get('partId'):
                    island = next((i for i in island_regions(pixels) if i.get('islandKey') == region['islandKey']), None)
                    pixels = np.zeros_like(pixels)
                    if island is not None:
                        x, y, w, h = island['bounds']
                        pixels[y:y+h, x:x+w] = island['pixels']
                # Named selections get their full raw-mask outline. Only the
                # remainder yields to other regions; named parts stay exact.
                grows = outline > 0 and (not region.get('partId') or region.get('isUnlabeled'))
                if grows and not region.get('partId'):
                    pixels = outline_region(pixels & (alpha > 0), outline)
                elif grows:
                    pixels &= alpha > 0
                    others = np.zeros_like(pixels)
                    for sibling in doc.get('partRegions', []):
                        if (sibling['id'] == region['id'] or sibling.get('deleted') or sibling.get('isAlpha')
                                or sibling['layerId'] != layer['id']):
                            continue
                        stored = sibling.get('rawMask')
                        if sibling.get('edited') or sibling['cacheKey'].startswith('manual:') or not stored:
                            others |= np.asarray(rasterize(sibling, source.size)) >= 128
                            continue
                        stored_path = self.path(stored)
                        if not stored_path.is_file():
                            continue
                        with Image.open(stored_path) as stored_mask:
                            if stored_mask.size != source.size:
                                continue
                            evidence = (np.asarray(stored_mask) >= 128) & (alpha > 0)
                        others |= evidence
                    # Named outlines finish before the remainder grows.
                    for named in updated.get('sourceRegions', []):
                        if (named['layerId'] == layer['id'] and not named.get('isAlpha')
                                and not named.get('deleted')):
                            others |= np.asarray(rasterize(named, source.size)) >= 128
                    pixels = expand_region(pixels, others, outline, allow_shared_seeds=False)
                pixels = cap_region_holes(pixels, cap_holes)
                fitted = trace_region(pixels, alpha, layer['id'],
                                      clip_alpha=not grows and not cap_holes, **fitting)
            region.update(contours=fitted['contours'], transferredSpans=[], edited=True)
            if collapse_settings(doc)['collapseSharedSpaces'] and not region.get('partId'):
                region['collapseEvidenceOwnership'] = True
            region.pop('uncollapsedContours', None)
            region.update(curveTolerance=doc.get('curveTolerance', 1.0),
                          curveMaxSpan=doc.get('curveMaxSpan', 64),
                          capHoles=cap_holes,
                          artifactThreshold=doc.get('artifactThreshold', 0),
                          minIslandAlpha=doc.get('minIslandAlpha', 4),
                          calculationVersion=REGION_CALCULATION_VERSION)
            if not region.get('partId') or region.get('isUnlabeled'):
                region['outlineRadius'] = outline
            updated['sourceRegions'] = [r for r in updated.get('sourceRegions', [])
                if not (r['layerId'] == layer['id'] and r.get('isRejected'))]
            if rejected.any():
                updated['sourceRegions'].append(self.rejection_region(layer, rgba, rejected))
            cleanup[layer['id']] = (rgba, rejected)
        for layer in doc['layers']:
            if layer['id'] not in cleanup:
                continue
            rgba, rejected = self.finish_refit_cleanup(updated, layer, updated['sourceRegions'], cleanup[layer['id']][1])
            cleanup[layer['id']] = (rgba, rejected)
            updated['sourceRegions'] = [r for r in updated['sourceRegions'] if not (r['layerId'] == layer['id'] and r.get('isRejected'))]
            if rejected.any():
                updated['sourceRegions'].append(self.rejection_region(layer, rgba, rejected))
        updated['sourceRegions'] = self.finalize_cleaned_regions(updated, updated['sourceRegions'],
            updated.get('partRegions', []), cleanup, doc['layers'], {r['id'] for r in selected})
        updated['outputStale'] = True
        return updated

    def editable_parts(self, doc, results, preserve_previous=False, outline=0, named_outlines=None):
        """Build all ownership regions, then apply saved edits before rendering."""
        fitting = self.curve_options(doc)
        active = {l['id'] for l in doc['layers'] if l['cut'] and l['hasPixels']}
        parts = [copy.deepcopy(r) for r in doc.get('partRegions', []) if r['layerId'] not in active]
        counts = dict(sourcePixels=0, assignedPixels=0, unlabeledPixels=0)
        for layer in doc['layers']:
            if layer['id'] not in active:
                continue
            if self.region_progress: self.region_progress.begin(('parts', layer['id']))
            self.progress(f"Fitting part boundaries / {layer['name']}", 0, 0)
            with Image.open(self.path(layer['image'])) as source:
                alpha = np.asarray(source.getchannel('A'))
                size = source.size
            entries = [r for r in results if r['layerId'] == layer['id'] and r['status'] == 'Ready']
            old = ({r.get('partId'): r for r in doc.get('partRegions', []) if r['layerId'] == layer['id']}
                   if preserve_previous else {})
            # Derive the unlabeled base only after every named Bezier outline is
            # final. Boolean subtraction on their rasterized union gives the
            # exact same coverage boundary used by ownership and rendering.
            named = ((named_outlines or {}).get(layer['id'])
                     if named_outlines is not None else None)
            if named is None:
                named = np.zeros(alpha.shape, dtype=bool)
                for region in doc.get('sourceRegions', []):
                    if (region['layerId'] == layer['id'] and not region.get('isAlpha')
                            and not region.get('deleted')):
                        named |= np.asarray(rasterize(region, size)) >= 128
            remainder = next((e for e in entries if e.get('isUnlabeled') and e.get('mask')), None)
            preserve_remainder = False
            if remainder is not None:
                base = (alpha > 0) & ~named
                previous_remainder = old.get(remainder['id'])
                stored = previous_remainder.get('rawMask') if previous_remainder else None
                if preserve_previous and stored and self.path(stored).is_file():
                    with Image.open(self.path(stored)) as previous_mask:
                        preserve_remainder = (previous_mask.size == size and
                            np.array_equal(np.asarray(previous_mask) > 0, base))
                mask = Image.fromarray(base.astype(np.uint8)*255)
                bounds = mask.getbbox()
                if bounds is None:
                    remainder.update(status='Shared', image=None, mask=None,
                                     left=0, top=0, width=0, height=0,
                                     originalPixels=0)
                    entries.remove(remainder)
                else:
                    remainder.update(mask=self.png(mask, 'masks'), image=None,
                        left=layer['left']+bounds[0], top=layer['top']+bounds[1],
                        width=bounds[2]-bounds[0], height=bounds[3]-bounds[1],
                        originalPixels=int(base.sum()))
            # Apply the same region outline to that derived base in a second
            # step. The remainder may grow into free transparent space, but it
            # always yields to the already-finished named outlines.
            remainder_grown = None
            if outline > 0:
                remainder = next((e for e in entries if e.get('isUnlabeled') and e.get('mask')), None)
                kept = remainder is not None and (previous := old.get(remainder['id'])) and \
                    (previous.get('edited') or previous.get('deleted') or preserve_remainder)
                if remainder is not None and not kept:
                    with Image.open(self.path(remainder['mask'])) as mask:
                        before = np.asarray(mask) > 0
                    grown = expand_region(before, named, outline, allow_shared_seeds=False)
                    remainder_grown = self.png(Image.fromarray(grown.astype(np.uint8)*255), 'masks')
                    # The same before/after outline proof source regions log.
                    print(f"[region] {layer['name']} / unlabeled: outline={outline}; "
                          f"evidence={_bounds_text(before)}; grown={_bounds_text(grown)}", file=sys.stderr)
            pairs = []
            traced = {}
            if getattr(self, 'cut_jobs', None):
                pending = [entry for entry in entries if not ((previous := old.get(entry['id'])) and
                           (preserve_previous or previous.get('edited') or previous.get('deleted')))]
                jobs = [dict(source=str(self.path(layer['image'])),
                    mask=str(self.path(remainder_grown if remainder_grown and entry.get('isUnlabeled') else entry['mask'])),
                    layerId=layer['id'], prompt=entry['prompt'], cacheKey=entry['cacheKey'], fitting=fitting,
                    clipAlpha=not (remainder_grown and entry.get('isUnlabeled')),
                    pixels=layer['width']*layer['height']) for entry in pending]
                self.progress(f"Preparing output geometry / {layer['name']}", 0, len(jobs))
                traced = dict(zip((entry['id'] for entry in pending), self.cut_jobs.trace_parts(jobs,
                    lambda current, total: self.progress(f"Preparing output geometry / {layer['name']}", current, total))))
            for index, entry in enumerate(entries):
                self.progress(f"Fitting part boundaries / {layer['name']} / {entry['prompt']}", index, len(entries))
                previous = old.get(entry['id'])
                keep_previous = previous and (previous.get('edited') or previous.get('deleted') or
                    preserve_previous and (not previous.get('isUnlabeled') or preserve_remainder))
                if keep_previous:
                    region = copy.deepcopy(previous)
                else:
                    region = traced.get(entry['id'])
                    if region is None:
                        with Image.open(self.path(remainder_grown if remainder_grown and entry.get('isUnlabeled') else entry['mask'])) as mask:
                            region = trace_region(np.asarray(mask) > 0, alpha, layer['id'], entry['prompt'], entry['cacheKey'],
                                                  clip_alpha=not (remainder_grown and entry.get('isUnlabeled')), **fitting)
                    if remainder_grown and entry.get('isUnlabeled'):
                        region['outlineRadius'] = outline
                    region.update(id='part:'+entry['id'], partId=entry['id'], rawMask=entry['mask'],
                                  sourceFingerprint=layer['fingerprint'], threshold=doc['threshold'],
                                  samResolution=doc.get('samResolution', 1008),
                                  capHoles=doc.get('capHoles', False),
                                  isUnlabeled=entry.get('isUnlabeled', False), displayName=entry.get('displayName') or entry['prompt'])
                parts.append(region)
                pairs.append((entry, region))
                if self.region_progress:
                    # Reserve a final unit for saved-edit ownership and coverage.
                    self.region_progress.advance((index + 1) / (len(entries) + 1))
                    self.progress(f"Fitting part boundaries / {layer['name']} / {entry['prompt']}", index + 1, len(entries))
            # Keep tombstones/edits even when a competing cut temporarily hides a part.
            present = {r['partId'] for _, r in pairs}
            parts.extend(copy.deepcopy(r) for k, r in old.items() if k not in present and (preserve_previous or r.get('deleted') or r.get('edited')))
            if any(r.get('edited') or r.get('deleted') for _, r in pairs):
                owner = np.full(alpha.shape, -1, dtype=np.int32)
                order = sorted(range(len(pairs)), key=lambda i: (not pairs[i][1].get('edited', False), pairs[i][1].get('isUnlabeled', False), i))
                for i in order:
                    entry, region = pairs[i]
                    if region.get('deleted'):
                        continue
                    if region.get('edited'):
                        pixels = np.asarray(rasterize(region, size)) >= 128
                    else:
                        with Image.open(self.path(entry['mask'])) as mask: pixels = np.asarray(mask) > 0
                    owner[pixels & (alpha > 0) & (owner < 0)] = i
                missing = (alpha > 0) & (owner < 0)
                remainder = next((i for i, (_, r) in enumerate(pairs) if r.get('isUnlabeled') and not r.get('deleted') and not r.get('edited')), None)
                if missing.any():
                    if remainder is not None:
                        owner[missing] = remainder
                    elif (owner >= 0).any():
                        # Deleting/shrinking the remainder merges it into surviving
                        # neighbors; no transparent cracks or lost source pixels.
                        nearest = distance_transform_edt(owner < 0, return_distances=False, return_indices=True)
                        owner[missing] = owner[tuple(nearest[:, missing])]
                    else:
                        raise ValueError('Keep at least one nonempty region to preserve this layer.')
                for i, (entry, region) in enumerate(pairs):
                    mask = Image.fromarray((owner == i).astype(np.uint8)*255)
                    bounds = mask.getbbox()
                    entry.pop('outlineData', None)
                    if bounds:
                        entry.update(mask=self.png(mask, 'masks'), image=None, left=layer['left']+bounds[0],
                                     top=layer['top']+bounds[1], width=bounds[2]-bounds[0], height=bounds[3]-bounds[1])
                    else:
                        entry.update(status='Shared', mask=None, image=None, left=0, top=0, width=0, height=0)
            counts['sourcePixels'] += int(np.count_nonzero(alpha))
            for entry, _ in pairs:
                if entry['status'] == 'Ready':
                    with Image.open(self.path(entry['mask'])) as mask: area = int(np.count_nonzero(mask))
                    counts['unlabeledPixels' if entry.get('isUnlabeled') else 'assignedPixels'] += area
            if self.region_progress:
                self.region_progress.advance()
                self.progress(f"Fitting part boundaries / {layer['name']}", len(entries), len(entries))
        if counts['sourcePixels'] != counts['assignedPixels'] + counts['unlabeledPixels']:
            raise RuntimeError('Edited regions do not preserve source coverage: '
                f"source={counts['sourcePixels']}, assigned={counts['assignedPixels']}, "
                f"unlabeled={counts['unlabeledPixels']}.")
        results[:] = [r for r in results if not r.get('isUnlabeled') or r['status'] == 'Ready']
        return parts, counts
