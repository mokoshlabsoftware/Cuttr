"""Reduce editable layer anchors using a continuous source-pixel error bound."""
import numpy as np


def _joined_cubic(curves, lengths, tolerance):
    """Fit one cubic, then certify it against every original cubic interval."""
    a, b = curves[0, 0], curves[-1, -1]
    chord = b - a
    squared = chord @ chord
    if squared:
        # A monotone run inside a narrow strip is better represented by a
        # straight edge. Pixel stair steps can traverse that edge at irregular
        # speeds, which defeats a point-to-point parametric error test.
        along = (curves - a) @ chord / squared
        closest = a + np.clip(along, 0, 1)[..., None] * chord
        if (np.all(np.diff(along[:, 0]) >= 0) and
                np.max(np.sum((curves - closest)**2, axis=2)) <= tolerance**2):
            return a + chord / 3, b - chord / 3
    bounds = np.r_[0., np.cumsum(lengths)]
    if bounds[-1] == 0:
        return None
    bounds /= bounds[-1]
    widths = np.diff(bounds)
    samples = np.array([0., .25, .5, .75, 1.])
    u = 1 - samples
    weights = np.column_stack((u**3, 3*u*u*samples, 3*u*samples*samples, samples**3))
    points = (weights @ curves).reshape(-1, 2)
    t = (bounds[:-1, None] + widths[:, None]*samples).ravel()
    u = 1 - t
    basis = np.column_stack((3*u*u*t, 3*u*t*t))
    p, q = np.linalg.lstsq(basis, points-u[:, None]**3*a-t[:, None]**3*b, rcond=None)[0]
    t = bounds[:, None]
    u = 1 - t
    ends = u**3*a + 3*u*u*t*p + 3*u*t*t*q + t**3*b
    tangent = u*u*(p-a) + 2*u*t*(q-p) + t*t*(b-q)
    w = widths[:, None]
    restricted = np.stack((ends[:-1], ends[:-1]+w*tangent[:-1],
                           ends[1:]-w*tangent[1:], ends[1:]), axis=1)
    # The difference of two cubics is a cubic. Its control hull bounds
    # displacement everywhere, including between the least-squares samples.
    error = restricted - curves
    for depth in range(4):
        norms = np.sum(error**2, axis=2)
        uncertain = norms.max(axis=1) > tolerance**2
        if not uncertain.any():
            return p, q
        if depth == 3 or np.any(norms[:, (0, 3)] > tolerance**2):
            return None
        # Tighten the convex-hull bound only for ambiguous intervals.
        e = error[uncertain]
        half = (e[:, :-1] + e[:, 1:]) / 2
        quarter = (half[:, :-1] + half[:, 1:]) / 2
        middle = quarter.mean(axis=1)
        error = np.concatenate((np.stack((e[:, 0], half[:, 0], quarter[:, 0], middle), axis=1),
                                np.stack((middle, quarter[:, 1], half[:, 2], e[:, 3]), axis=1)))


def simplify_outline(region, tolerance=1.5, *, include_edited=False, pinned=()):
    """Simplify generated, unlinked contours in place. Keep their order and IDs."""
    if region.get('edited') and not include_edited:
        return 0
    removed = 0
    for contour in region['contours']:
        vertices = contour['vertices']
        n = len(vertices)
        if n <= 4:
            continue
        anchors = np.array([(v['x'], v['y']) for v in vertices])
        incoming = np.array([(v['inX'], v['inY']) for v in vertices])
        outgoing = np.array([(v['outX'], v['outY']) for v in vertices])
        curves = np.stack((anchors, outgoing, np.roll(incoming, -1, axis=0),
                           np.roll(anchors, -1, axis=0)), axis=1)
        lengths = np.linalg.norm(np.diff(curves, axis=1), axis=2).sum(axis=1)
        # Preserve small loops at proportionally higher precision.
        limit = min(tolerance, np.ptp(curves.reshape(-1, 2), axis=0).min() * .04)
        if limit <= 0:
            continue
        cuts = {0, n}
        cuts.update(pinned)
        for i, vertex in enumerate(vertices):
            before, after = anchors[i]-incoming[i], outgoing[i]-anchors[i]
            scale = np.linalg.norm(before) * np.linalg.norm(after)
            if (vertex.get('junctionId') or vertex.get('seamId') or vertices[i-1].get('seamId') or
                vertex['edgeKind'] != vertices[i-1]['edgeKind'] or
                (min(lengths[i-1], lengths[i]) >= 4 and scale > 0 and before @ after < .65*scale)):
                cuts.add(i)
        # Keep at least three well-separated editing points on a closed loop.
        distance = np.r_[0., np.cumsum(lengths)]
        if len(cuts) < 4:
            for fraction in (1/3, 2/3):
                cuts.add(int(np.clip(np.searchsorted(distance, distance[-1]*fraction), 1, n-1)))
            if len(cuts) < 4:
                cuts.update((n//3, 2*n//3))
        ordered = sorted(cuts)
        handles = {}
        for start, stop in zip(ordered, ordered[1:]):
            while start < stop:
                end = start + 1
                best = curves[start, 1:3]
                probe = min(end + 1, stop)
                while probe > end:
                    candidate = _joined_cubic(curves[start:probe], lengths[start:probe], limit)
                    if candidate is None:
                        if probe == end + 1:
                            break
                        probe = (end + probe) // 2
                    else:
                        end, best = probe, candidate
                        probe = min(stop, start + 2*(end-start))
                # Two noisy samples can be a poor cubic on their own while a
                # longer run follows the surrounding edge closely.
                for probe in range(min(stop, end + 4), end + 1, -1):
                    candidate = _joined_cubic(curves[start:probe], lengths[start:probe], limit)
                    if candidate is not None:
                        end, best = probe, candidate
                        break
                handles[start] = best
                start = end
        if len(handles) == n:
            continue
        reduced = []
        previous = next(reversed(handles))
        for index, (control, _) in handles.items():
            incoming_control = handles[previous][1]
            reduced.append(dict(vertices[index], outX=float(control[0]), outY=float(control[1]),
                                inX=float(incoming_control[0]), inY=float(incoming_control[1])))
            previous = index
        contour['vertices'] = reduced
        removed += n - len(reduced)
    return removed


def reduce_dense_contour(contour, size, tolerance):
    """Keep local pixel contacts while reducing a dense, unlinked generated loop."""
    from scipy.ndimage import binary_dilation, find_objects, label
    from regions import rasterize_coverage

    def raster(c):
        return np.asarray(rasterize_coverage(dict(contours=[c]), size)) >= 128

    def topology(mask):
        return label(mask, structure=np.ones((3, 3)))[1], label(~mask)[1]

    original = raster(contour)
    def components(mask):
        return (label(mask, structure=np.ones((3,3))),label(~mask))

    def displaced_components(before, after):
        repair = np.zeros_like(original)
        matches = True
        for (a,n),(b,m) in zip(before, after):
            if n == m == 1:
                continue
            overlap = (a != 0) & (b != 0)
            pairs = np.unique(a[overlap].astype(np.int64)*(m+1) + b[overlap])
            for ids,count,links in ((a,n,pairs//(m+1)), (b,m,pairs%(m+1))):
                unmatched = np.bincount(links,minlength=count+1) != 1
                unmatched[0] = False
                if unmatched.any():
                    matches = False
                    # Preserve the small pocket or island where it was drawn.
                    # A split in a large component is located below at its neck.
                    unmatched &= np.bincount(ids.ravel(),minlength=count+1) <= 1024
                    repair |= unmatched[ids]
        return matches, repair

    expected = components(original)
    vertices = contour['vertices']
    x = np.clip(np.floor([v['x'] for v in vertices]).astype(int), 0, size[0]-1)
    y = np.clip(np.floor([v['y'] for v in vertices]).astype(int), 0, size[1]-1)
    pinned = set()
    for _ in range(4):
        candidate = dict(contour)
        if not simplify_outline(dict(contours=[candidate]), tolerance, pinned=pinned):
            break
        fitted = raster(candidate)
        matches, protect = displaced_components(expected,components(fitted))
        close_area = (fitted & original).sum() >= .99*(fitted | original).sum()
        if matches and close_area:
            return candidate
        if not close_area:
            tolerance *= .65
            if matches:
                continue
        changes, _ = label(fitted != original, structure=np.ones((3, 3)))
        for index, box in enumerate(find_objects(changes), 1):
            rows, cols = box
            area = np.s_[max(0,rows.start-2):rows.stop+2, max(0,cols.start-2):cols.stop+2]
            changed = changes[area] == index
            before = original[area]
            if topology(before) != topology(before ^ changed):
                protect[area] |= changed
        close = np.flatnonzero(binary_dilation(protect, iterations=3)[y, x])
        additions = {int((i+j) % len(vertices)) for i in close for j in (-1, 0, 1)}
        if not additions - pinned:
            if close_area:
                break
            continue
        pinned.update(additions)
    return contour
