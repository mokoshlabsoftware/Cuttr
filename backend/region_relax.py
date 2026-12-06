"""Legacy collapse settings plus the live vertex fitting entry point.

Shared cubics are produced by region_fit_live. Raster retracing is not used.
"""
import copy
import hashlib
import json
import math
from collections import Counter, defaultdict

import numpy as np
from scipy.ndimage import binary_erosion, binary_fill_holes, distance_transform_edt, label, find_objects
from scipy.spatial import cKDTree

from regions import _fit, rasterize, trace_region, sample_contour, validate_regions

VERSION = 4
DEFAULTS = dict(collapseSharedSpaces=False, collapseIterations=20,
                collapseSnapDistance=1., collapseMaxMovement=8., collapseFollowAlpha=True)


def settings(doc):
    result = {key: doc.get(key, default) for key, default in DEFAULTS.items()}
    for key in ('collapseSharedSpaces', 'collapseFollowAlpha'):
        if type(result[key]) is not bool:
            raise ValueError('Invalid region fitting switch.')
    if type(result['collapseIterations']) is not int or not 1 <= result['collapseIterations'] <= 100:
        raise ValueError('Region fitting iterations must be an integer from 1 to 100.')
    for key, maximum in (('collapseSnapDistance', 8), ('collapseMaxMovement', 64)):
        value = result[key]
        if type(value) not in (int, float) or not math.isfinite(value) or not 0 <= value <= maximum:
            raise ValueError(f'{key} must be a finite distance from 0 to {maximum} pixels.')
    return result


def digest(value):
    return hashlib.sha256(json.dumps(value, sort_keys=True, separators=(',', ':')).encode()).hexdigest()


def signature(doc):
    return digest([VERSION, settings(doc)])


def topology(mask):
    # Pad explicitly: a component touching the canvas still has a real exterior.
    padded = np.pad(mask, 1)
    return label(padded)[1], label(binary_fill_holes(padded) & ~padded)[1]


def padded_window(window, shape, padding):
    return tuple(slice(max(0, s.start-padding), min(size, s.stop+padding)) for s, size in zip(window, shape))


def bounded_fit(points, tolerance):
    """Reject between-sample overshoot and folded control polygons."""
    points = np.asarray(points, dtype=float)
    curves = _fit(points, tolerance)
    tree = cKDTree(points)
    valid = True
    for curve in curves:
        c = np.asarray(curve)
        chord = c[-1]-c[0]
        if np.any(np.diff(c, axis=0) @ chord < -1e-8):
            valid = False; break
        length = np.linalg.norm(np.diff(c, axis=0), axis=1).sum()
        t = np.linspace(0, 1, max(3, int(length*12)+2))[:, None]; u = 1-t
        samples = u**3*c[0]+3*u*u*t*c[1]+3*u*t*t*c[2]+t**3*c[3]
        _, nearest = tree.query(samples)
        distance = np.full(len(samples), np.inf)
        for offset in (-1, 0):
            i = np.clip(nearest+offset, 0, len(points)-2)
            a, b = points[i], points[i+1]
            edge = b-a
            denominator = np.maximum(np.sum(edge*edge, axis=1), 1e-20)
            f = np.clip(np.sum((samples-a)*edge, axis=1)/denominator, 0, 1)
            distance = np.minimum(distance, np.linalg.norm(samples-a-f[:, None]*edge, axis=1))
        if distance.max() > tolerance + 1e-8:
            valid = False; break
    if valid:
        return curves
    return [(a, a+(b-a)/3, a+2*(b-a)/3, b) for a, b in zip(points[:-1], points[1:])]


def pixel_loops(mask):
    """Directed unit edges, with diagonal contacts kept on separate loops."""
    edges = defaultdict(list)
    p = np.pad(mask, 1)
    for offset, step, neighbor in (((0, 0), (1, 0), p[:-2, 1:-1]),
                                    ((1, 0), (0, 1), p[1:-1, 2:]),
                                    ((1, 1), (-1, 0), p[2:, 1:-1]),
                                    ((0, 1), (0, -1), p[1:-1, :-2])):
        for y, x in zip(*np.nonzero(mask & ~neighbor)):
            a = (int(x)+offset[0], int(y)+offset[1])
            edges[a].append((a[0]+step[0], a[1]+step[1]))
    loops = []
    while edges:
        start = next(iter(edges))
        current, previous, points = start, None, []
        while True:
            choices = edges[current]
            def turn(end):
                if previous is None:
                    return end
                dx, dy = current[0]-previous[0], current[1]-previous[1]
                ex, ey = end[0]-current[0], end[1]-current[1]
                return {(1, 0): 0, (0, 1): 1, (-1, 0): 2, (0, -1): 3}[(dx*ey-dy*ex, dx*ex+dy*ey)]
            end = min(choices, key=turn)
            choices.remove(end)
            if not choices:
                del edges[current]
            points.append(current)
            previous, current = current, end
            if current == start:
                break
        loops.append(points)
    return loops


def trace_network(masks, layer_id, tolerance=.35, max_span=64, progress=lambda *args: None, cut_tolerance=None):
    """One canonical cubic per graph interval, including the alpha reference.

The final mask is the alpha reference. Junctions and incidence changes split
chains before fitting. Each outgoing vertex stores the canonical edge identity.
"""
    loops = [pixel_loops(mask) for mask in masks]
    incidence, degree = defaultdict(set), defaultdict(set)
    def edge(a, b):
        return tuple(sorted((a, b)))
    for index, contours in enumerate(loops):
        for points in contours:
            for a, b in zip(points, points[1:]+points[:1]):
                key = edge(a, b)
                incidence[key].add(index)
                degree[a].add(b); degree[b].add(a)
    fitted, output = {}, []
    for index, contours in enumerate(loops):
        progress('Fitting shared boundaries', index, len(loops))
        result = []
        for points in contours:
            n = len(points)
            kinds = [tuple(sorted(incidence[edge(a, b)])) for a, b in zip(points, points[1:]+points[:1])]
            breaks = {i for i in range(n) if kinds[i] != kinds[i-1] or len(degree[points[i]]) != 2}
            # A closed graph loop needs a deterministic split that every user shares.
            if not breaks:
                breaks = {points.index(min(points))}
            start = min(breaks)
            ordered = sorted((b-start) % n for b in breaks) + [n]
            rotated = points[start:] + points[:start] + [points[start]]
            segments = []
            for first, last in zip(ordered, ordered[1:]):
                run = rotated[first:last+1]
                reverse = tuple(run) > tuple(reversed(run))
                canonical = list(reversed(run)) if reverse else run
                key = tuple(canonical)
                users = incidence[edge(run[0], run[1])]
                if key not in fitted:
                    curves = []
                    fit_tolerance = (cut_tolerance if cut_tolerance is not None and len(users) > 1 and len(masks)-1 not in users else tolerance)
                    # Keep closed paths in at least four spans, also at tiny sizes.
                    span = min(max_span, max(1, (len(canonical)-1)//4)) if canonical[0] == canonical[-1] else max_span
                    for a in range(0, len(canonical)-1, span):
                        curves.extend(bounded_fit(canonical[a:min(a+span+1, len(canonical))], fit_tolerance))
                    fitted[key] = [(np.asarray(c), digest([layer_id, key, k])[:24]) for k, c in enumerate(curves)]
                curves = fitted[key]
                if reverse:
                    curves = [(c[::-1], seam) for c, seam in reversed(curves)]
                for c, seam in curves:
                    segments.append((c, seam if len(users) > 1 else None, reverse,
                                     'alpha' if len(masks)-1 in users else 'cut'))
            vertices = []
            for i, (c, seam, reverse, kind) in enumerate(segments):
                incoming = segments[i-1][0][2]
                v = dict(id=digest([layer_id, index, c[0].tolist(), i])[:24],
                         x=float(c[0, 0]), y=float(c[0, 1]), inX=float(incoming[0]), inY=float(incoming[1]),
                         outX=float(c[1, 0]), outY=float(c[1, 1]), edgeKind=kind)
                if seam:
                    v.update(seamId=seam, seamReverse=reverse)
                if seam or segments[i-1][1]:
                    v['junctionId'] = digest([layer_id, c[0].tolist()])[:24]
                vertices.append(v)
            result.append(dict(vertices=vertices))
        output.append(result)
    return output


def finalize(regions, alpha, doc, layer_id, movable=None, progress=lambda *args: None, _retry=True,
             emit_frame=None, control=None, evidence=None, session_id=None, geometry_revision=0):
    """Return fitted regions. Live vertex motion replaces raster retracing."""
    options = settings(doc)
    support = alpha > 0
    alpha_hash = hashlib.sha256(alpha.tobytes()).hexdigest()
    from region_fit_live import signature as live_signature
    stamp = live_signature(doc) if options['collapseSharedSpaces'] else signature(doc)
    output = copy.deepcopy(regions)
    reference_id = next((r['id'] for r in output if r.get('isAlpha') and not r.get('isRejected')), 'alpha:'+layer_id)
    selected = sorted([r for r in output if not r.get('isAlpha') and not r.get('deleted')],
                      key=lambda r: (r.get('cacheKey', ''), r.get('prompt', '').casefold(), r.get('islandKey') or '', r['id']))
    report = dict(contacts=0, unresolved=0, iterations=0, weldedEdges=0, rollback=False,
                  overlapBefore=0, overlapAfter=0, alphaPixelsRemoved=0, reasons={}, changedRegions=0,
                  wasRun=options['collapseSharedSpaces'])
    if not options['collapseSharedSpaces']:
        for region in selected:
            if (movable is None and not region.get('edited') and not region.get('cacheKey', '').startswith('manual:')) or (movable is not None and region['id'] in movable):
                if region.get('uncollapsedContours'):
                    region['contours'] = region.pop('uncollapsedContours')
                region.update(collapseSignature=stamp, collapseSettings=options, cleanAlphaHash=alpha_hash, collapseVersion=VERSION)
        reference = next((r for r in output if r.get('isAlpha') and not r.get('isRejected')), None)
        if reference is None:
            from regions import trace_region
            reference = trace_region(support, alpha, layer_id, cache_key='clean-alpha:'+alpha_hash, is_alpha=True)
            reference.update(id=reference_id)
            output = [r for r in output if not (r.get('isAlpha') and not r.get('isRejected'))]
            output.append(reference)
        reference.update(cleanAlphaHash=alpha_hash, collapseSignature=stamp,
                         collapseVersion=VERSION, collapseReport=report,
                         artifactThreshold=doc.get('artifactThreshold', 0), minIslandAlpha=doc.get('minIslandAlpha', 4))
        return output
    from region_fit_live import fit_live
    fitted = fit_live(regions, alpha, doc, layer_id, movable, progress, emit_frame, control, evidence,
                      session_id, geometry_revision)
    for region in fitted:
        if region.get('isAlpha') and not region.get('isRejected'):
            region.setdefault('artifactThreshold', doc.get('artifactThreshold', 0))
            region.setdefault('minIslandAlpha', doc.get('minIslandAlpha', 4))
    return fitted
    enabled = options['collapseSharedSpaces'] and options['collapseMaxMovement'] > 0
    support = alpha > 0
    alpha_hash = hashlib.sha256(alpha.tobytes()).hexdigest()
    stamp = signature(doc)
    output = copy.deepcopy(regions)
    reference_id = next((r['id'] for r in output if r.get('isAlpha') and not r.get('isRejected')), 'alpha:'+layer_id)
    selected = sorted([r for r in output if not r.get('isAlpha') and not r.get('deleted')],
                      key=lambda r: (r.get('cacheKey', ''), r.get('prompt', '').casefold(), r.get('islandKey') or '', r['id']))
    size = (alpha.shape[1], alpha.shape[0])
    report = dict(contacts=0, unresolved=0, iterations=0, weldedEdges=0, rollback=False,
                  overlapBefore=0, overlapAfter=0, alphaPixelsRemoved=0, reasons={}, changedRegions=0,
                  wasRun=options['collapseSharedSpaces'])
    def reason(key):
        report['reasons'][key] = report['reasons'].get(key,0)+1
    if not enabled:
        for region in selected:
            if (movable is None and not region.get('edited') and not region.get('cacheKey', '').startswith('manual:')) or (movable is not None and region['id'] in movable):
                if region.get('uncollapsedContours'):
                    region['contours'] = region.pop('uncollapsedContours')
                region.update(collapseSignature=stamp, collapseSettings=options, cleanAlphaHash=alpha_hash, collapseVersion=VERSION)
        reference = trace_region(support, alpha, layer_id, cache_key='clean-alpha:'+alpha_hash, is_alpha=True)
        reference.update(id=reference_id, cleanAlphaHash=alpha_hash, collapseSignature=stamp,
                         collapseVersion=VERSION, collapseReport=report,
                         artifactThreshold=doc.get('artifactThreshold', 0), minIslandAlpha=doc.get('minIslandAlpha', 4))
        return [r for r in output if not (r.get('isAlpha') and not r.get('isRejected'))] + [reference]
    masks, original = [], []
    fixed = set()
    for i, region in enumerate(selected):
        is_fixed = (movable is not None and region['id'] not in movable) or (
            movable is None and (region.get('edited') or region.get('cacheKey', '').startswith('manual:')))
        if is_fixed:
            fixed.add(i)
        baseline = region['contours'] if is_fixed else region.get('uncollapsedContours') or region['contours']
        if not is_fixed:
            region['uncollapsedContours'] = copy.deepcopy(baseline)
            region['contours'] = copy.deepcopy(baseline)
        original.append(copy.deepcopy(region['contours']))
        masks.append(np.asarray(rasterize(dict(contours=baseline), size)) >= 128)
    baseline_masks = [m.copy() for m in masks]
    if enabled and masks:
        original_count = sum(m.astype(np.uint16) for m in masks)
        gap_radius = min(options['collapseSnapDistance'], options['collapseMaxMovement'])
        if gap_radius > 0:
            # Only pixels reached by two different neighboring masks form a gap
            # corridor. Alpha holes and topology-changing bridges remain excluded.
            nearby = [(distance_transform_edt(~m) <= gap_radius) & support & (original_count == 0)
                      if m.any() and i not in fixed else np.zeros_like(support) for i, m in enumerate(masks)]
            gap = sum(n.astype(np.uint16) for n in nearby) >= 2
            for i, candidate in enumerate(nearby):
                grown = masks[i] | (candidate & gap)
                if topology(grown) == topology(masks[i]):
                    masks[i] = grown
        count = sum(m.astype(np.uint16) for m in masks)
        report['overlapBefore'] = int(np.count_nonzero(original_count > 1))
        bands, components = label(count > 1)
        movement = options['collapseMaxMovement']
        remaining = .7 ** options['collapseIterations']
        # Continuous residual determines whether the final raster target may weld.
        residual = movement * remaining
        can_weld = residual <= max(options['collapseSnapDistance'], 1e-6)
        targets = [m.copy() for m in masks]
        containment = {}
        def contained(i, j):
            key = (i, j)
            if key not in containment:
                containment[key] = np.count_nonzero(masks[i] & masks[j]) >= .95 * min(np.count_nonzero(masks[i]), np.count_nonzero(masks[j]))
            return containment[key]
        for component, raw_window in enumerate(find_objects(bands), 1):
            progress('Classifying region fitting contacts', component, components)
            window = padded_window(raw_window, alpha.shape, int(math.ceil(movement*2))+2)
            band = bands[window] == component
            local = [m[window] for m in masks]
            users = [i for i, m in enumerate(local) if np.any(m & band)]
            # Fixed authored neighbors and containment are deliberately never retraced.
            # A later selected refit can include the complete linked component.
            skip = ('fixed' if any(i in fixed for i in users) else
                    'containment' if any(contained(i,j) for position,i in enumerate(users) for j in users[position+1:]) else
                    'noInterior' if any(not np.any(local[i] & (count[window] == 1)) for i in users) else None)
            if skip:
                reason(skip)
                report['unresolved'] += 1
                continue
            distance = distance_transform_edt(np.pad(band, 1))[1:-1, 1:-1]
            if distance.max() > movement:
                reason('bandTooWide')
                report['unresolved'] += 1
                continue
            best = np.full(band.shape, np.inf, dtype=np.float32)
            owner = np.full(band.shape, -1, dtype=np.int32)
            for i in users:
                core = local[i] & (count[window] == 1)
                score = distance_transform_edt(~core)
                eligible = band & local[i] & (score < best)
                best[eligible], owner[eligible] = score[eligible], i
            proposed = {}
            for i in users:
                target = local[i] & (~band | (owner == i))
                removed = local[i] & ~target
                inward = distance_transform_edt(np.pad(local[i], 1))[1:-1, 1:-1]
                if (removed.any() and inward[removed].max() > movement) or topology(target) != topology(local[i]):
                    break
                proposed[i] = target
            if len(proposed) != len(users):
                reason('contactTopologyOrMovement')
                report['unresolved'] += 1
                continue
            report['contacts'] += 1
            for i, target in proposed.items():
                targets[i][window] &= target
        if options['collapseFollowAlpha'] and support.any():
            outside_distance = distance_transform_edt(~support)
            for i, target in enumerate(targets):
                if i in fixed:
                    continue
                outside = target & ~support
                if outside.any() and outside_distance[outside].max() <= movement:
                    clipped = target & support
                    if topology(clipped) == topology(target):
                        targets[i] = clipped
            # Pull near-silhouette borders outward as well as clipping halos
            # inward. Only unlabeled space may yield; another named region is
            # never displaced by attraction to alpha.
            alpha_depth = distance_transform_edt(np.pad(support, 1))[1:-1, 1:-1] - 1
            free = support & ~np.logical_or.reduce(targets)
            nearest_distance = np.full(alpha.shape, np.inf, dtype=np.float32)
            nearest_region = np.full(alpha.shape, -1, dtype=np.int32)
            for i, target in enumerate(targets):
                if i in fixed or not target.any():
                    continue
                distance = distance_transform_edt(~target)
                eligible = free & (distance + alpha_depth <= movement) & (distance < nearest_distance)
                nearest_distance[eligible], nearest_region[eligible] = distance[eligible], i
            for i, target in enumerate(targets):
                attracted = target | (nearest_region == i)
                if topology(attracted) == topology(target):
                    targets[i] = attracted
        # Offset contraction: remove successively deeper strips towards each frozen
        # target. Unique pixels and the eventual winner can never be removed.
        jobs = []
        for i, target in enumerate(targets):
            remove = baseline_masks[i] & ~target
            if not remove.any():
                continue
            ys, xs = np.flatnonzero(remove.any(axis=1)), np.flatnonzero(remove.any(axis=0))
            window = padded_window((slice(ys[0], ys[-1]+1), slice(xs[0], xs[-1]+1)), alpha.shape, int(math.ceil(movement))+2)
            base = baseline_masks[i][window]
            depth = distance_transform_edt(np.pad(masks[i][window], 1))[1:-1, 1:-1].astype(np.float32)
            jobs.append((i, window, base, remove[window].copy(), depth, topology(base)))
        for iteration in range(options['collapseIterations']):
            progress('Fitting regions', iteration+1, options['collapseIterations'])
            fraction = 1 - .7 ** (iteration+1)
            for i, window, base, remove, depth, original_topology in jobs:
                limit = float(depth[remove].max()) * fraction
                proposal = base & ~(remove & (depth <= limit))
                if topology(proposal) == original_topology:
                    masks[i][window] = proposal
            report['iterations'] = iteration+1
        if can_weld:
            masks = targets
        elif report['contacts']:
            reason('iterationLimit')
            report['unresolved'] += report['contacts']
        report['alphaPixelsRemoved'] = sum(int(np.count_nonzero(a & ~b & ~support)) for a, b in zip(baseline_masks, masks))
        report['alphaPixelsAdded'] = sum(int(np.count_nonzero(b & ~a & support)) for a, b in zip(baseline_masks, masks))
    # Trace alpha with every eligible final contour, sharing its exact subspans.
    network = trace_network(masks + [support], layer_id,
                            tolerance=min(.35, options['collapseMaxMovement']/4),
                            cut_tolerance=min(1., options['collapseMaxMovement']/4), progress=progress)
    # Subpixel fitting may redistribute boundary coverage. Preserve topology and
    # every interior pixel; the joint rasterizer conserves alpha at shared edges.
    def valid_raster(contours, mask):
        coverage = np.asarray(rasterize(dict(contours=contours), size))
        interior = binary_erosion(mask, iterations=2, border_value=0)
        return topology(coverage >= 128) == topology(mask) and not np.any(interior & (coverage < 128))
    if any(not valid_raster(c, m) for c, m in zip(network, masks+[support])):
        network = trace_network(masks+[support], layer_id, tolerance=0., max_span=1, progress=progress)
    for i, region in enumerate(selected):
        if enabled and i not in fixed and not np.array_equal(masks[i], baseline_masks[i]):
            region['contours'] = network[i]
        elif enabled and i not in fixed and any(v.get('seamId') and
                (v['edgeKind'] == 'cut' or (options['collapseFollowAlpha'] and not report['unresolved'])) for c in network[i] for v in c['vertices']):
            region['contours'] = network[i]
        if i not in fixed:
            region.update(collapseSignature=stamp, collapseSettings=options, cleanAlphaHash=alpha_hash, collapseVersion=VERSION)
    # A zero movement budget really is a no-op on selection curves.
    final_coverages = [np.asarray(rasterize(r, size)) for r in selected]
    final_masks = [m >= 128 for m in final_coverages]
    baseline_union = np.logical_or.reduce(baseline_masks) if masks else np.zeros_like(support)
    final_union = np.logical_or.reduce([c > 0 for c in final_coverages]) if masks else np.zeros_like(support)
    invalid = np.any(baseline_union & support & ~final_union)
    if invalid:reason('coverage')
    topology_invalid = any(topology(a) != topology(b) for a, b in zip(baseline_masks, final_masks))
    if topology_invalid:reason('topology')
    invalid |= topology_invalid
    maximum_displacement = 0.
    for region, old in zip(selected, original):
        if region['contours'] == old or not old or not region['contours']:
            continue
        a = np.concatenate([sample_contour(c) for c in old])
        b = np.concatenate([sample_contour(c) for c in region['contours']])
        displacement = max(float(cKDTree(a).query(b)[0].max()), float(cKDTree(b).query(a)[0].max()))
        maximum_displacement = max(maximum_displacement, displacement)
        invalid |= displacement > options['collapseMaxMovement']
        if displacement > options['collapseMaxMovement']:reason('movement')
    report['maximumDisplacement'] = maximum_displacement
    report['attemptedDisplacement'] = maximum_displacement
    # Fixed authored curves can share raster edges while having different
    # subpixel handles. Never publish a newly fitted, conflicting copy of their
    # seam. Include alpha in validation because its graph may also have changed.
    try:
        validate_regions(selected + [dict(id=reference_id, layerId=layer_id,
            prompt='', cacheKey='clean-alpha:'+alpha_hash, isAlpha=True, contours=network[-1])], {layer_id})
    except ValueError:
        reason('sharedGraph')
        invalid = True
    if invalid:
        report['rollback'] = True
        report['unresolved'] += max(1, report['contacts'])
        for region, contours in zip(selected, original):
            region['contours'] = contours
        final_masks = baseline_masks
        # A rejected graph must not leave phantom alpha links behind. Preserve
        # the exact raster reference without linking it to rejected proposals.
        network[-1] = trace_region(support, alpha, layer_id, is_alpha=True)['contours']
        report['alphaPixelsRemoved'] = report['alphaPixelsAdded'] = 0
        report['maximumDisplacement'] = 0.
    report['overlapAfter'] = int(np.count_nonzero(sum(m.astype(np.uint16) for m in final_masks) > 1)) if masks else 0
    report['changedRegions'] = sum(r['contours']!=old for r,old in zip(selected,original))
    seam_users = Counter(v['seamId'] for contours in [r['contours'] for r in selected]+[network[-1]]
                         for c in contours for v in c['vertices'] if v.get('seamId'))
    report['weldedEdges'] = sum(count>1 for count in seam_users.values())
    reference = dict(id=reference_id, layerId=layer_id, prompt='', cacheKey='clean-alpha:'+alpha_hash,
                     isAlpha=True, edited=False, contours=network[-1], cleanAlphaHash=alpha_hash,
                     collapseSignature=stamp, collapseVersion=VERSION, collapseReport=report,
                     artifactThreshold=doc.get('artifactThreshold', 0), minIslandAlpha=doc.get('minIslandAlpha', 4))
    output = [r for r in output if not (r.get('isAlpha') and not r.get('isRejected'))]
    output.append(reference)
    # The limit is a maximum, not a required displacement. A long thin feature
    # can pass raster band-width checks yet exceed it after the curve is fitted.
    # Retry once from the same immutable input with a tighter target corridor.
    if invalid and _retry and report['reasons'].get('movement') and not report['reasons'].get('sharedGraph') and options['collapseMaxMovement']>1:
        reduced=options['collapseMaxMovement']/2
        progress('Retrying region fitting with a smaller movement budget',0,0)
        retry=finalize(regions,alpha,dict(doc,collapseMaxMovement=reduced),layer_id,movable,progress,_retry=False)
        retry_report=next(r['collapseReport'] for r in retry if r.get('isAlpha') and not r.get('isRejected'))
        if not retry_report['rollback'] and retry_report['changedRegions']>0:
            reduced_stamp=signature(dict(doc,collapseMaxMovement=reduced))
            for r in retry:
                if r.get('collapseSignature')==reduced_stamp:
                    r['collapseSignature']=stamp
                    if r.get('collapseSettings') is not None:r['collapseSettings']=copy.deepcopy(options)
            retry_report['reasons']['limitedMovement']=1
            retry_report['effectiveMovement']=reduced
            retry_report['attemptedDisplacement']=report['attemptedDisplacement']
            return retry
    return output
