"""Live Bézier vertex fitting. Territory fields query; they are never retraced."""
from __future__ import annotations

import copy
import hashlib
import json
import math
import time
import uuid

import numpy as np
from scipy.ndimage import distance_transform_edt, label

from regions import rasterize, validate_regions

VERSION = 4
DT = 1 / 60
DEFAULTS = dict(
    liveFitVersion=VERSION,
    liveFitSpeed=1.,
    liveFitJoinDistance=2.,
    liveFitSmoothness=.5,
    liveFitRuntimeLimit=3.,
    liveFitAttractAlpha=True,
    liveFitMaxDisplacement=0.,
)
W_ESCAPE, W_FILL, W_JOIN, W_SMOOTH = 90., 36., 48., 18.
STABLE_TICKS = 8
STEP_EPS = 1e-4


class FitControl:
    def __init__(self):
        self.command = None
        self.paused = False
        self.session_id = None

    def apply(self, command):
        if command not in ('pause', 'resume', 'keep', 'cancel'):
            return False
        self.command = command
        if command == 'pause':
            self.paused = True
        elif command == 'resume':
            self.paused = False
        return True


def live_settings(doc):
    result = {key: (doc[key] if key in doc else default) for key, default in DEFAULTS.items()}
    version = result['liveFitVersion']
    if type(version) is not int or not 1 <= version <= 2147483647:
        raise ValueError('Live region fitting version must be a positive integer.')
    if type(result['liveFitAttractAlpha']) is not bool:
        raise ValueError('Invalid live region fitting alpha attraction switch.')
    bounds = (('liveFitSpeed', .05, 8), ('liveFitJoinDistance', 0, 16),
              ('liveFitSmoothness', 0, 1), ('liveFitRuntimeLimit', 0, 120),
              ('liveFitMaxDisplacement', 0, 512))
    for key, low, high in bounds:
        value = result[key]
        if type(value) not in (int, float) or not math.isfinite(value) or not low <= value <= high:
            raise ValueError(f'{key} must be a finite value from {low} to {high}.')
    return result


def digest(value):
    return hashlib.sha256(json.dumps(value, sort_keys=True, separators=(',', ':')).encode()).hexdigest()


def signature(doc):
    return digest([VERSION, live_settings(doc)])


def _cubic(a, b, t):
    u = 1 - t
    return (u**3 * np.array([a['x'], a['y']]) + 3 * u * u * t * np.array([a['outX'], a['outY']])
            + 3 * u * t * t * np.array([b['inX'], b['inY']]) + t**3 * np.array([b['x'], b['y']]))


def _split_cubic(a, b, t=.5):
    p0 = np.array([a['x'], a['y']], float)
    p1 = np.array([a['outX'], a['outY']], float)
    p2 = np.array([b['inX'], b['inY']], float)
    p3 = np.array([b['x'], b['y']], float)
    q0 = p0 + (p1 - p0) * t
    q1 = p1 + (p2 - p1) * t
    q2 = p2 + (p3 - p2) * t
    r0 = q0 + (q1 - q0) * t
    r1 = q1 + (q2 - q1) * t
    s = r0 + (r1 - r0) * t
    mid = dict(id=uuid.uuid4().hex, x=float(s[0]), y=float(s[1]), inX=float(r0[0]), inY=float(r0[1]),
               outX=float(r1[0]), outY=float(r1[1]), edgeKind=a.get('edgeKind', 'cut'),
               seamId=None, seamReverse=False, junctionId=None)
    a['outX'], a['outY'] = float(q0[0]), float(q0[1])
    b['inX'], b['inY'] = float(q2[0]), float(q2[1])
    return mid


def _inside(support, x, y):
    h, w = support.shape
    if x < 0 or y < 0 or x > w - 1 or y > h - 1:
        return False
    x0, y0 = int(math.floor(x)), int(math.floor(y))
    x1, y1 = min(w - 1, x0 + 1), min(h - 1, y0 + 1)
    tx, ty = x - x0, y - y0
    v00, v10 = float(support[y0, x0]), float(support[y0, x1])
    v01, v11 = float(support[y1, x0]), float(support[y1, x1])
    return (v00 * (1 - tx) + v10 * tx) * (1 - ty) + (v01 * (1 - tx) + v11 * tx) * ty >= .5


def _nearest_inside(dist, x, y):
    h, w = dist.shape
    xi, yi = int(round(np.clip(x, 0, w - 1))), int(round(np.clip(y, 0, h - 1)))
    if dist[yi, xi] <= 0:
        return float(xi) + .5, float(yi) + .5
    gy, gx = np.gradient(dist)
    step = min(4., float(dist[yi, xi]))
    n = math.hypot(gx[yi, xi], gy[yi, xi]) or 1
    return x - gx[yi, xi] / n * step, y - gy[yi, xi] / n * step


def _hull_inside(support, pts):
    xs, ys = zip(*pts)
    left, right = int(math.floor(min(xs))) - 1, int(math.ceil(max(xs))) + 1
    top, bottom = int(math.floor(min(ys))) - 1, int(math.ceil(max(ys))) + 1
    h, w = support.shape
    if left < 0 or top < 0 or right >= w or bottom >= h:
        return False
    return bool(np.all(support[top:bottom + 1, left:right + 1]))


def _span_certified(support, a, b, depth=0):
    pts = ((a['x'], a['y']), (a['outX'], a['outY']), (b['inX'], b['inY']), (b['x'], b['y']))
    if _hull_inside(support, pts):
        return True
    width = max(p[0] for p in pts) - min(p[0] for p in pts)
    height = max(p[1] for p in pts) - min(p[1] for p in pts)
    if width <= .35 and height <= .35:
        return all(_inside(support, *_cubic(a, b, t)) for t in (0, .25, .5, .75, 1))
    if depth >= 10:
        return all(_inside(support, *_cubic(a, b, t)) for t in (0, .125, .25, .375, .5, .625, .75, .875, 1))
    a0, b0 = copy.deepcopy(a), copy.deepcopy(b)
    mid = _split_cubic(a0, b0, .5)
    return _span_certified(support, a0, mid, depth + 1) and _span_certified(support, mid, b0, depth + 1)


def _translate(v, dx, dy):
    v['x'] += dx; v['y'] += dy
    v['inX'] += dx; v['inY'] += dy
    v['outX'] += dx; v['outY'] += dy


def _contour_area(vertices):
    s = 0.
    for i, a in enumerate(vertices):
        b = vertices[(i + 1) % len(vertices)]
        s += a['x'] * b['y'] - b['x'] * a['y']
    return s / 2


def _outward(vertices, i):
    n = len(vertices)
    prev, cur, nxt = vertices[(i - 1) % n], vertices[i], vertices[(i + 1) % n]
    tx, ty = nxt['x'] - prev['x'], nxt['y'] - prev['y']
    length = math.hypot(tx, ty) or 1
    nx, ny = ty / length, -tx / length
    if _contour_area(vertices) < 0:
        nx, ny = -nx, -ny
    return nx, ny


def _evidence_masks(regions, size, support, evidence=None):
    masks = []
    for region in regions:
        if evidence is not None and region['id'] in evidence:
            mask = evidence[region['id']].astype(bool) & support
        elif region.get('rawMask') is None:
            mask = np.asarray(rasterize(dict(contours=region['contours']), size)) >= 128
            mask &= support
        else:
            mask = np.asarray(rasterize(dict(contours=region['contours']), size)) >= 128
            mask &= support
        if not mask.any() and support.any():
            # Keep a supported seed rather than eroding a thin region away.
            filled = np.asarray(rasterize(dict(contours=region['contours']), size)) >= 128
            mask = filled & support
        masks.append(mask)
    return masks


def _territory(masks, support):
    h, w = support.shape
    owner = np.full((h, w), -1, np.int32)
    dist_own = np.full((h, w), np.inf)
    components, ncomp = label(support)
    protected = np.zeros((h, w), bool)
    ambiguous = []
    for i, mask in enumerate(masks):
        seed = mask & support
        if seed.any():
            protected |= seed & (distance_transform_edt(~seed) >= 1)
        for j, other in enumerate(masks):
            if i >= j:
                continue
            both = mask & other & support
            if both.any():
                a = np.count_nonzero(mask)
                b = np.count_nonzero(other)
                if a and b and np.count_nonzero(both) >= .92 * min(a, b):
                    ambiguous.append((i, j))
    for comp in range(1, ncomp + 1):
        area = components == comp
        distances = []
        for mask in masks:
            seed = mask & area
            if not seed.any():
                distances.append(None)
                continue
            distances.append(distance_transform_edt(~seed))
        ys, xs = np.nonzero(area)
        for y, x in zip(ys, xs):
            best, second, who = np.inf, np.inf, -1
            for i, dist in enumerate(distances):
                if dist is None:
                    continue
                d = float(dist[y, x])
                if d < best - 1e-6:
                    second, best, who = best, d, i
                elif abs(d - best) <= 1e-6:
                    if i < who:
                        second, who = best, i
                    else:
                        second = min(second, d)
                elif d < second:
                    second = d
            if who >= 0 and second - best >= .45:
                owner[y, x] = who
                dist_own[y, x] = best
            else:
                owner[y, x] = -1
    return owner, protected, ambiguous


def _sample_span(a, b, count=8):
    return [_cubic(a, b, t) for t in np.linspace(0, 1, count)]


def _curve_of(a, b):
    curve = ((a['x'], a['y']), (a['outX'], a['outY']), (b['inX'], b['inY']), (b['x'], b['y']))
    return curve[::-1] if a.get('seamReverse') else curve


def _apply_curve(a, b, curve):
    if a.get('seamReverse'):
        curve = curve[::-1]
    (a['x'], a['y']), (a['outX'], a['outY']), (b['inX'], b['inY']), (b['x'], b['y']) = curve


def _iter_edges(region):
    for ci, contour in enumerate(region['contours']):
        verts = contour['vertices']
        for i, a in enumerate(verts):
            yield ci, i, a, verts[(i + 1) % len(verts)]


def _publish(emit, session, sequence, tick, phase, layer_id, revision, changed, summary, keyframe=False):
    if emit is None:
        return sequence
    payload = dict(
        sessionId=session, sequence=sequence, tick=tick, phase=phase, layerId=layer_id,
        geometryRevision=revision, keyframe=keyframe, summary=summary,
        regions=[dict(id=r['id'], contours=copy.deepcopy(r['contours'])) for r in changed],
        issues=summary.get('issues', []),
    )
    emit(payload)
    return sequence + 1


def fit_live(regions, alpha, doc, layer_id, movable=None, progress=lambda *a: None,
             emit_frame=None, control=None, evidence=None, session_id=None, geometry_revision=0):
    """Evolve displayed cubics in place. Alpha contours stay read-only."""
    options = live_settings(doc)
    from region_relax import settings as collapse_settings
    collapse = collapse_settings(doc)
    support = alpha > 0
    alpha_hash = hashlib.sha256(np.ascontiguousarray(alpha).tobytes()).hexdigest()
    stamp = signature(doc)
    output = copy.deepcopy(regions)
    control = control or FitControl()
    session_id = session_id or uuid.uuid4().hex
    reference = next((r for r in output if r.get('isAlpha') and not r.get('isRejected')), None)
    selected = [r for r in output if not r.get('isAlpha') and not r.get('deleted')]
    selected.sort(key=lambda r: (r.get('cacheKey', ''), r.get('prompt', '').casefold(), r.get('islandKey') or '', r['id']))
    size = (alpha.shape[1], alpha.shape[0])
    issues = []
    report = dict(contacts=0, unresolved=0, iterations=0, weldedEdges=0, rollback=False,
                  overlapBefore=0, overlapAfter=0, alphaPixelsRemoved=0, alphaPixelsAdded=0,
                  reasons={}, changedRegions=0, wasRun=True, maximumDisplacement=0.,
                  attemptedDisplacement=0., phase='preparing', verticesMoving=0, sharedBoundaries=0)
    if not collapse['collapseSharedSpaces'] and movable is None:
        for region in selected:
            if not region.get('edited') and not region.get('cacheKey', '').startswith('manual:'):
                if region.get('uncollapsedContours'):
                    region['contours'] = copy.deepcopy(region['uncollapsedContours'])
            region.update(collapseSignature=stamp, collapseSettings=dict(collapse, **options),
                          cleanAlphaHash=alpha_hash, collapseVersion=VERSION)
        if reference is not None:
            reference.update(cleanAlphaHash=alpha_hash, collapseSignature=stamp, collapseVersion=VERSION,
                             collapseReport=dict(report, wasRun=False), collapseSettings=dict(collapse, **options))
        return output

    if options['liveFitSpeed'] <= 0:
        for region in selected:
            region.update(collapseSignature=stamp, collapseSettings=dict(collapse, **options),
                          cleanAlphaHash=alpha_hash, collapseVersion=VERSION)
        if reference is not None:
            reference.update(collapseReport=dict(report, reasons={'pinned': 1}), collapseSignature=stamp,
                             collapseVersion=VERSION, collapseSettings=dict(collapse, **options))
        return output

    for region in selected:
        if not region.get('uncollapsedContours'):
            region['uncollapsedContours'] = copy.deepcopy(region['contours'])
    original = {r['id']: copy.deepcopy(r['contours']) for r in selected}
    ids = [r['id'] for r in selected]
    free = set()
    for region in selected:
        is_fixed = (movable is not None and region['id'] not in movable) or (
            movable is None and (region.get('edited') or region.get('cacheKey', '').startswith('manual:')))
        if not is_fixed:
            free.add(region['id'])
    progress('Preparing live region fit', 0, 0)
    masks = _evidence_masks(selected, size, support, evidence)
    owner, protected, duplicates = _territory(masks, support)
    for i, j in duplicates:
        issues.append(dict(kind='ambiguous', regionIds=[ids[i], ids[j]],
                           message='Duplicate selections have no distinguishing support.'))
        report['reasons']['containment'] = report['reasons'].get('containment', 0) + 1
    dist_out = distance_transform_edt(support)
    dist_in = distance_transform_edt(~support)
    sequence, tick = 0, 0
    last_emit = 0.
    preview_dt = 1 / 20
    phase = 'confining'
    velocities = {vid: np.zeros(2) for r in selected for c in r['contours'] for v in c['vertices'] for vid in [v['id']]}
    stable = 0
    blocked = set()
    started = time.monotonic()
    max_disp = 0.
    limit = options['liveFitMaxDisplacement']
    join = options['liveFitJoinDistance']
    speed = options['liveFitSpeed']
    smooth = options['liveFitSmoothness']
    attract_alpha = options['liveFitAttractAlpha']
    runtime = options['liveFitRuntimeLimit']

    def summary():
        moving = 0
        seams = {v.get('seamId') for r in selected for c in r['contours'] for v in c['vertices'] if v.get('seamId')}
        for r in selected:
            if r['id'] not in free:
                continue
            for c in r['contours']:
                for v in c['vertices']:
                    vel = velocities.get(v['id'])
                    if vel is not None and np.linalg.norm(vel) > STEP_EPS:
                        moving += 1
        report.update(verticesMoving=moving, sharedBoundaries=len(seams), issues=issues,
                      phase=phase, iterations=tick, maximumDisplacement=max_disp)
        return dict(verticesMoving=moving, sharedBoundaries=len(seams), phase=phase,
                    issues=issues, stalled=list(blocked), tick=tick)

    def changed_regions(force=False):
        result = []
        for r in selected:
            if force or r['contours'] != original[r['id']]:
                result.append(r)
        if force and reference is not None:
            result.append(reference)
        return result or selected[:1]

    sequence = _publish(emit_frame, session_id, sequence, tick, 'preparing', layer_id,
                        geometry_revision, selected + ([reference] if reference else []), summary(), True)

    def poll():
        if control.command == 'cancel':
            raise InterruptedError('cancel')
        if control.command == 'keep':
            return 'keep'
        while control.paused:
            if control.command == 'cancel':
                raise InterruptedError('cancel')
            if control.command == 'keep':
                return 'keep'
            if control.command == 'resume':
                control.paused = False
                break
            time.sleep(.02)
            progress('Fitting paused', 0, 0)
        return None

    def spans_valid(region):
        for _, _, a, b in _iter_edges(region):
            if a.get('edgeKind') == 'alpha':
                continue
            if not _span_certified(support, a, b):
                return False
        return True

    def confine_region(region):
        if region['id'] not in free:
            return True
        for contour in region['contours']:
            verts = contour['vertices']
            for i, v in enumerate(verts):
                if v.get('edgeKind') == 'alpha':
                    continue
                nxt = verts[(i + 1) % len(verts)]
                if _span_certified(support, v, nxt):
                    continue
                for _ in range(12):
                    if _span_certified(support, v, nxt):
                        break
                    for pt, kx, ky in ((v, 'x', 'y'), (v, 'outX', 'outY'), (nxt, 'inX', 'inY'), (nxt, 'x', 'y')):
                        if not _inside(support, pt[kx], pt[ky]):
                            nx, ny = _nearest_inside(dist_in, pt[kx], pt[ky])
                            if kx == 'x':
                                _translate(pt, nx - pt['x'], ny - pt['y'])
                            else:
                                pt[kx], pt[ky] = nx, ny
                    mx, my = (v['x'] + nxt['x']) / 2, (v['y'] + nxt['y']) / 2
                    v['outX'] = .65 * v['outX'] + .35 * (v['x'] * 2 / 3 + nxt['x'] / 3)
                    v['outY'] = .65 * v['outY'] + .35 * (v['y'] * 2 / 3 + nxt['y'] / 3)
                    nxt['inX'] = .65 * nxt['inX'] + .35 * (nxt['x'] * 2 / 3 + v['x'] / 3)
                    nxt['inY'] = .65 * nxt['inY'] + .35 * (nxt['y'] * 2 / 3 + v['y'] / 3)
        if not spans_valid(region):
            area = sum(abs(_contour_area(c['vertices'])) for c in region['contours'])
            if area < 4:
                region['contours'] = copy.deepcopy(region.get('uncollapsedContours') or original[region['id']])
                blocked.add(region['id'])
                issues.append(dict(kind='blocked', regionIds=[region['id']],
                                   message='Confining this island to alpha would destroy its topology.'))
                return False
        return True

    progress('Confining curves to alpha', 0, 0)
    for region in selected:
        confine_region(region)
    sequence = _publish(emit_frame, session_id, sequence, tick, 'confining', layer_id,
                        geometry_revision, selected, summary(), True)

    def weld_pair(ra, ia, rb, ib, a, an, b, bn):
        sid = digest([layer_id, 'seam', ra['id'], rb['id'], a['id'], b['id']])[:24]
        j0 = a.get('junctionId') or digest([layer_id, 'j', a['id']])[:24]
        j1 = an.get('junctionId') or digest([layer_id, 'j', an['id']])[:24]
        mx = (a['x'] + bn['x']) / 2
        my = (a['y'] + bn['y']) / 2
        nx = (an['x'] + b['x']) / 2
        ny = (an['y'] + b['y']) / 2
        ox = (a['outX'] + bn['inX']) / 2
        oy = (a['outY'] + bn['inY']) / 2
        ix = (an['inX'] + b['outX']) / 2
        iy = (an['inY'] + b['outY']) / 2
        dx, dy = mx - a['x'], my - a['y']
        _translate(a, dx, dy)
        dx, dy = nx - an['x'], ny - an['y']
        _translate(an, dx, dy)
        a['outX'], a['outY'] = ox, oy
        an['inX'], an['inY'] = ix, iy
        a['seamId'], a['seamReverse'], a['junctionId'] = sid, False, j0
        an['junctionId'] = j1
        dx, dy = nx - b['x'], ny - b['y']
        _translate(b, dx, dy)
        dx, dy = mx - bn['x'], my - bn['y']
        _translate(bn, dx, dy)
        b['outX'], b['outY'] = an['inX'], an['inY']
        bn['inX'], bn['inY'] = a['outX'], a['outY']
        b['seamId'], b['seamReverse'], b['junctionId'] = sid, True, j1
        bn['junctionId'] = j0
        report['contacts'] += 1

    def try_weld():
        if join <= 0:
            return
        used = set()
        edges = []
        for r in selected:
            if r['id'] in blocked:
                continue
            for ci, i, a, b in _iter_edges(r):
                if a.get('edgeKind') == 'alpha' or a.get('seamId'):
                    continue
                mid = _cubic(a, b, .5)
                edges.append((r, ci, i, a, b, mid))
        for i, (r1, c1, i1, a1, b1, m1) in enumerate(edges):
            if r1['id'] not in free and r1['id'] not in {e[0]['id'] for e in edges}:
                pass
            for r2, c2, i2, a2, b2, m2 in edges[i + 1:]:
                if r1['id'] == r2['id'] or (r1['id'], i1, c1) in used or (r2['id'], i2, c2) in used:
                    continue
                if math.hypot(m1[0] - m2[0], m1[1] - m2[1]) > join:
                    continue
                n1 = _outward(r1['contours'][c1]['vertices'], i1)
                n2 = _outward(r2['contours'][c2]['vertices'], i2)
                if n1[0] * n2[0] + n1[1] * n2[1] > -.15:
                    continue
                corridor = ((m1[0] + m2[0]) / 2, (m1[1] + m2[1]) / 2)
                if not _inside(support, *corridor):
                    continue
                o1, o2 = owner[int(np.clip(m1[1], 0, owner.shape[0] - 1)), int(np.clip(m1[0], 0, owner.shape[1] - 1))], \
                    owner[int(np.clip(m2[1], 0, owner.shape[0] - 1)), int(np.clip(m2[0], 0, owner.shape[1] - 1))]
                if o1 >= 0 and o2 >= 0 and o1 == o2:
                    continue
                if r1['id'] not in free and r2['id'] not in free:
                    continue
                weld_pair(r1, i1, r2, i2, a1, b1, a2, b2)
                used.add((r1['id'], i1, c1)); used.add((r2['id'], i2, c2))

    def sync_seams():
        curves, nodes = {}, {}
        for r in selected + ([reference] if reference else []):
            for _, _, a, b in _iter_edges(r):
                if a.get('seamId'):
                    curves.setdefault(a['seamId'], _curve_of(a, b))
                if a.get('junctionId'):
                    nodes.setdefault(a['junctionId'], (a['x'], a['y']))
        if reference:
            for _, _, a, b in _iter_edges(reference):
                if a.get('seamId'):
                    curves[a['seamId']] = _curve_of(a, b)
                if a.get('junctionId'):
                    nodes[a['junctionId']] = (a['x'], a['y'])
        for r in selected:
            for _, _, a, b in _iter_edges(r):
                if a.get('junctionId') in nodes:
                    x, y = nodes[a['junctionId']]
                    _translate(a, x - a['x'], y - a['y'])
                if a.get('seamId') in curves:
                    _apply_curve(a, b, curves[a['seamId']])

    own_dist = [distance_transform_edt(~mask) if mask.any() else np.full(support.shape, np.inf) for mask in masks]
    own_grad = [np.gradient(d) for d in own_dist]
    alpha_grad = np.gradient(-dist_out)
    step_limit = .85 * speed
    damping = .72
    phase = 'running'
    stop = None
    last_positions = {v['id']: (v['x'], v['y']) for r in selected for c in r['contours'] for v in c['vertices']}

    while True:
        cmd = poll()
        if cmd == 'keep':
            stop = 'keep'
            break
        if runtime and time.monotonic() - started >= runtime:
            stop = 'limit'
            break
        proposals = {}
        forces = {}
        index = {r['id']: i for i, r in enumerate(selected)}
        for region in selected:
            if region['id'] not in free or region['id'] in blocked:
                continue
            ri = index[region['id']]
            for ci, contour in enumerate(region['contours']):
                verts = contour['vertices']
                n = len(verts)
                for i, v in enumerate(verts):
                    if v.get('edgeKind') == 'alpha':
                        continue
                    nxt = verts[(i + 1) % n]
                    prev = verts[(i - 1) % n]
                    fx = fy = 0.
                    xi, yi = int(np.clip(round(v['x']), 0, owner.shape[1] - 1)), int(np.clip(round(v['y']), 0, owner.shape[0] - 1))
                    who = int(owner[yi, xi])
                    if who >= 0 and who != ri:
                        own = own_dist[ri]
                        gy, gx = own_grad[ri]
                        g = math.hypot(gx[yi, xi], gy[yi, xi]) or 1
                        depth = max(0., float(own[yi, xi]))
                        fx += W_ESCAPE * speed * (-gx[yi, xi] / g) * (1 + depth * .08)
                        fy += W_ESCAPE * speed * (-gy[yi, xi] / g) * (1 + depth * .08)
                    nx, ny = _outward(verts, i)
                    ahead_x, ahead_y = v['x'] + nx * 1.25, v['y'] + ny * 1.25
                    ax, ay = int(np.clip(round(ahead_x), 0, owner.shape[1] - 1)), int(np.clip(round(ahead_y), 0, owner.shape[0] - 1))
                    ahead = int(owner[ay, ax])
                    if support[ay, ax] and not protected[ay, ax] and (ahead < 0 or ahead == ri) and not v.get('seamId'):
                        fx += W_FILL * speed * nx
                        fy += W_FILL * speed * ny
                    if attract_alpha and not v.get('seamId'):
                        if dist_out[yi, xi] > .6 and who in (-1, ri):
                            gy, gx = alpha_grad
                            g = math.hypot(gx[yi, xi], gy[yi, xi]) or 1
                            fx += .9 * speed * gx[yi, xi] / g
                            fy += .9 * speed * gy[yi, xi] / g
                    # Join attraction along the span, not only the anchor.
                    mid = _cubic(v, nxt, .5)
                    best = None
                    for other in selected:
                        if other['id'] == region['id']:
                            continue
                        for _, _, oa, ob in _iter_edges(other):
                            if oa.get('edgeKind') == 'alpha':
                                continue
                            om = _cubic(oa, ob, .5)
                            d = math.hypot(mid[0] - om[0], mid[1] - om[1])
                            if best is None or d < best[0]:
                                best = (d, om)
                    if best and 0 < best[0] < 48:
                        pull = W_JOIN * speed / max(best[0], .35)
                        fx += pull * (best[1][0] - mid[0])
                        fy += pull * (best[1][1] - mid[1])
                    lx = (prev['x'] + nxt['x']) / 2 - v['x']
                    ly = (prev['y'] + nxt['y']) / 2 - v['y']
                    tx, ty = nxt['x'] - prev['x'], nxt['y'] - prev['y']
                    tlen = math.hypot(tx, ty) or 1
                    tx, ty = tx / tlen, ty / tlen
                    along = lx * tx + ly * ty
                    fx += W_SMOOTH * smooth * speed * along * tx
                    fy += W_SMOOTH * smooth * speed * along * ty
                    forces[v['id']] = np.array([fx, fy])
                    # Span samples contribute to handles via cubic basis.
                    for t in (.35, .65):
                        p = _cubic(v, nxt, t)
                        px, py = int(np.clip(round(p[0]), 0, owner.shape[1] - 1)), int(np.clip(round(p[1]), 0, owner.shape[0] - 1))
                        if int(owner[py, px]) >= 0 and int(owner[py, px]) != ri:
                            extra = forces[v['id']]
                            u = 1 - t
                            extra = extra + np.array([nx, ny]) * (3 * u * u * t) * .35 * W_ESCAPE
                            forces[v['id']] = extra
        for region in selected:
            if region['id'] not in free or region['id'] in blocked:
                continue
            snapshot = copy.deepcopy(region['contours'])
            for contour in region['contours']:
                for v in contour['vertices']:
                    if v['id'] not in forces or v.get('edgeKind') == 'alpha':
                        continue
                    vel = damping * velocities.get(v['id'], np.zeros(2)) + forces[v['id']]
                    step = vel * DT
                    length = np.linalg.norm(step)
                    if length > step_limit:
                        step = step * (step_limit / length)
                        vel = step / DT
                    velocities[v['id']] = vel
                    proposals[v['id']] = step
                    _translate(v, float(step[0]), float(step[1]))
                    for key in ('x', 'y', 'inX', 'inY', 'outX', 'outY'):
                        if not math.isfinite(v[key]):
                            v[key] = 0.
            if not spans_valid(region):
                region['contours'] = snapshot
                for contour in snapshot:
                    for v in contour['vertices']:
                        velocities[v['id']] = velocities.get(v['id'], np.zeros(2)) * .2
            else:
                # Split long spans that cannot bend enough.
                for contour in region['contours']:
                    verts = contour['vertices']
                    i = 0
                    while i < len(verts):
                        a, b = verts[i], verts[(i + 1) % len(verts)]
                        chord = math.hypot(b['x'] - a['x'], b['y'] - a['y'])
                        if chord > 28 and a.get('seamId') is None:
                            mid = _split_cubic(a, b, .5)
                            verts.insert(i + 1, mid)
                            velocities[mid['id']] = np.zeros(2)
                            i += 2
                        else:
                            i += 1
        try_weld()
        sync_seams()
        tick += 1
        moved = 0.
        now_pos = {}
        for r in selected:
            for c in r['contours']:
                for v in c['vertices']:
                    prev = last_positions.get(v['id'], (v['x'], v['y']))
                    d = math.hypot(v['x'] - prev[0], v['y'] - prev[1])
                    moved = max(moved, d)
                    now_pos[v['id']] = (v['x'], v['y'])
                    max_disp = max(max_disp, math.hypot(v['x'] - prev[0], v['y'] - prev[1]) + 0)
        # Track from original
        for r in selected:
            old = original[r['id']]
            if not old:
                continue
            for c, oc in zip(r['contours'], old):
                for v, ov in zip(c['vertices'], oc['vertices']):
                    if v['id'] == ov['id']:
                        max_disp = max(max_disp, math.hypot(v['x'] - ov['x'], v['y'] - ov['y']))
        last_positions = now_pos
        if limit and max_disp >= limit:
            issues.append(dict(kind='displacement', regionIds=[], message='Advanced displacement guard stopped further movement.'))
            report['reasons']['movement'] = 1
            stop = 'guard'
            break
        residual = max((float(np.linalg.norm(f)) for f in forces.values()), default=0.)
        if moved < .04:
            if residual > 1.5:
                stable = 0
            else:
                stable += 1
        else:
            stable = 0
        now = time.monotonic()
        if emit_frame and (now - last_emit >= preview_dt or tick == 1):
            sequence = _publish(emit_frame, session_id, sequence, tick, 'running', layer_id,
                                geometry_revision, selected, summary())
            last_emit = now
            progress('Fitting live Bézier vertices', tick, max(tick + 1, 1))
        if stable >= STABLE_TICKS:
            stop = 'settled'
            break
        if tick >= 2400:
            stop = 'limit'
            break

    phase = 'validating'
    progress('Validating fitted curves', 0, 0)
    sync_seams()
    def _sanitize(region):
        h, w = support.shape
        for contour in region['contours']:
            for v in contour['vertices']:
                for key in ('x', 'y', 'inX', 'inY', 'outX', 'outY'):
                    value = v[key]
                    if type(value) not in (int, float) or not math.isfinite(value) or abs(value) > 300000:
                        v[key] = float(np.clip(v.get('x', 0) if key != 'x' else 0, 0, w - 1 if 'X' in key or key=='x' else h - 1))
    for region in selected:
        _sanitize(region)
    try:
        validate_regions(output, {layer_id})
    except ValueError as error:
        report['reasons']['sharedGraph'] = 1
        for r in selected:
            if r['id'] in free:
                r['contours'] = copy.deepcopy(original[r['id']])
        issues.append(dict(kind='sharedGraph', regionIds=[], message=str(error)))
    changed = sum(r['contours'] != original[r['id']] for r in selected)
    report['changedRegions'] = changed
    report['attemptedDisplacement'] = max_disp
    report['maximumDisplacement'] = max_disp
    report['iterations'] = tick
    seam_users = {}
    for r in selected + ([reference] if reference else []):
        for c in r['contours']:
            for v in c['vertices']:
                if v.get('seamId'):
                    seam_users[v['seamId']] = seam_users.get(v['seamId'], 0) + 1
    report['weldedEdges'] = sum(n > 1 for n in seam_users.values())
    report['unresolved'] = len({i['kind'] + ''.join(i.get('regionIds', [])) for i in issues})
    if stop == 'limit':
        report['reasons']['iterationLimit'] = 1
        report['unresolved'] = max(report['unresolved'], 1)
    if blocked:
        report['reasons']['topology'] = report['reasons'].get('topology', 0) + len(blocked)
        report['unresolved'] = max(report['unresolved'], len(blocked))
    if changed == 0 and not issues:
        if all(r['id'] not in free for r in selected):
            report['reasons']['pinned'] = 1
        elif duplicates:
            report['reasons']['containment'] = report['reasons'].get('containment', 0) + 1
    for region in selected:
        region.update(collapseSignature=stamp, collapseSettings=dict(collapse, **live_settings(doc)),
                      cleanAlphaHash=alpha_hash, collapseVersion=VERSION, collapseEvidenceOwnership=True)
        region['transferredSpans'] = []
    if reference is None:
        from regions import trace_region
        reference = trace_region(support, alpha, layer_id, cache_key='clean-alpha:'+alpha_hash, is_alpha=True)
        reference.update(id='alpha:'+layer_id, artifactThreshold=doc.get('artifactThreshold', 0),
                         minIslandAlpha=doc.get('minIslandAlpha', 4))
        output.append(reference)
    report['phase'] = 'committed' if stop in (None, 'settled', 'keep') else stop
    reference.update(cleanAlphaHash=alpha_hash, collapseSignature=stamp, collapseVersion=VERSION,
                     collapseReport=report, collapseSettings=dict(collapse, **live_settings(doc)))
    sequence = _publish(emit_frame, session_id, sequence, tick, 'committed', layer_id,
                        geometry_revision, selected + [reference], summary(), True)
    return output
