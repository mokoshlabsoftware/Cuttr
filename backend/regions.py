"""Portable cubic contours in source-layer pixel coordinates (including holes)."""
import math
import uuid

import numpy as np
from PIL import Image, ImageChops, ImageDraw
from scipy.ndimage import binary_erosion
from outline_simplify import simplify_outline
from smooth_outline import checked_synthesis


def validate_regions(regions, layers):
    if not isinstance(regions, list) or len(regions) > 10000:
        raise ValueError('Invalid region collection.')
    identities = set()
    shared_curves = {}
    shared_nodes = {}
    count = 0
    for region in regions:
        region_seams = set()
        if not isinstance(region, dict) or region.get('layerId') not in layers:
            raise ValueError('Region references a missing layer.')
        if not isinstance(region.get('id'), str) or not region['id'] or region['id'] in identities:
            raise ValueError('Invalid region identity.')
        identities.add(region['id'])
        if not isinstance(region.get('prompt'), str) or not isinstance(region.get('cacheKey'), str):
            raise ValueError('Invalid region prompt identity.')
        if region.get('islandKey') is not None and (not isinstance(region['islandKey'], str) or
                len(region['islandKey']) != 64 or any(c not in '0123456789abcdef' for c in region['islandKey']) or
                type(region.get('islandIndex')) is not int or type(region.get('islandCount')) is not int or
                not 1 <= region['islandIndex'] <= region['islandCount'] <= 8):
            raise ValueError('Invalid source island identity.')
        if type(region.get('edited', False)) is not bool or type(region.get('isAlpha', False)) is not bool:
            raise ValueError('Invalid region flags.')
        if type(region.get('isRejected', False)) is not bool or (region.get('isRejected') and not region.get('isAlpha')):
            raise ValueError('Invalid rejected region diagnostic.')
        if type(region.get('capHoles', False)) is not bool:
            raise ValueError('Invalid region cap holes setting.')
        if (seed := region.get('islandSeed')) is not None and (not isinstance(seed, list) or len(seed) != 2 or
                any(type(v) is not int or abs(v) > 600000 for v in seed)):
            raise ValueError('Invalid carved island coordinates.')
        if (percent := region.get('islandAreaPercent')) is not None and (
                type(percent) not in (int, float) or not 0 <= percent <= 100):
            raise ValueError('Invalid carved island area cutoff.')
        outline_radius = region.get('outlineRadius', 0)
        offset = region.get('pushPull', 0)
        if type(offset) is not int or not -64 <= offset <= 64:
            raise ValueError('Shape Push/Pull must be a whole number from -64 to 64 pixels.')
        if type(outline_radius) not in (int, float) or not math.isfinite(outline_radius) or not 0 <= outline_radius <= 64:
            raise ValueError('Invalid region outline radius.')
        if type(region.get('deleted', False)) is not bool or type(region.get('isUnlabeled', False)) is not bool:
            raise ValueError('Invalid region edit flags.')
        if not isinstance(region.get('contours'), list):
            raise ValueError('Invalid region contours.')
        blur_by_group={}
        scale_by_group={}
        for contour in region['contours']:
            if isinstance(contour,dict):
                scale=contour.get('blurScalePercent',90)
                if type(scale) is not int or not 1<=scale<=100 or scale_by_group.setdefault(contour.get('fillGroup',0),scale)!=scale:
                    raise ValueError('Each Fill shape group needs a single scale from 1 to 100 percent.')
            if isinstance(contour,dict) and type(contour.get('sampleStrandColor',False)) is not bool:
                raise ValueError('Strand Fill shape color sampling must be a boolean.')
            if isinstance(contour,dict) and 'alphaBoxBlur' in contour:
                blur=contour['alphaBoxBlur']
                if type(blur) is not int or not 0<=blur<=128:
                    raise ValueError('Fill shape alpha blur must be a whole number from 0 to 128 pixels.')
                group=contour.get('fillGroup',0)
                if type(group) is not int or blur_by_group.setdefault(group,blur)!=blur:
                    raise ValueError('Each Fill shape group needs a single alpha blur radius.')
        for key in ('collapseSignature', 'cleanAlphaHash'):
            if region.get(key) is not None and (not isinstance(region[key], str) or len(region[key]) != 64 or any(c not in '0123456789abcdef' for c in region[key])):
                raise ValueError('Invalid collapsed region signature.')
        if region.get('collapseSettings') is not None:
            from region_relax import settings
            if not isinstance(region['collapseSettings'], dict):
                raise ValueError('Invalid collapsed region settings.')
            settings(region['collapseSettings'])
        version = region.get('collapseVersion')
        if version is not None and (type(version) is not int or not 0 <= version <= 2147483647):
            raise ValueError('Invalid shared-space algorithm version.')
        if type(region.get('collapseEvidenceOwnership', False)) is not bool:
            raise ValueError('Invalid shared-space evidence flag.')
        report = region.get('collapseReport')
        if report is not None:
            if not isinstance(report, dict) or type(report.get('rollback',False)) is not bool or type(report.get('wasRun',False)) is not bool:
                raise ValueError('Invalid shared-space report.')
            for field in ('contacts','unresolved','iterations','weldedEdges','changedRegions','overlapBefore','overlapAfter','alphaPixelsRemoved','alphaPixelsAdded'):
                maximum = 2147483647 if field in ('contacts','unresolved','iterations','weldedEdges','changedRegions') else 9223372036854775807
                if type(report.get(field,0)) is not int or not 0 <= report.get(field,0) <= maximum:
                    raise ValueError('Invalid shared-space report count.')
            distance = report.get('maximumDisplacement',0)
            if type(distance) not in (int,float) or not math.isfinite(distance) or distance < 0:
                raise ValueError('Invalid shared-space displacement.')
            attempted = report.get('attemptedDisplacement',0)
            if type(attempted) not in (int,float) or not math.isfinite(attempted) or attempted<0:
                raise ValueError('Invalid attempted fitting displacement.')
            effective=report.get('effectiveMovement')
            if effective is not None and (type(effective) not in (int,float) or not math.isfinite(effective) or not 0<=effective<=64):
                raise ValueError('Invalid effective fitting movement.')
            reasons=report.get('reasons',{})
            if not isinstance(reasons,dict) or len(reasons)>100 or any(not isinstance(k,str) or len(k)>100 or type(v) is not int or not 0<=v<=2147483647 for k,v in reasons.items()):
                raise ValueError('Invalid region fitting diagnostics.')
        baseline = region.get('uncollapsedContours', [])
        if not isinstance(baseline, list):
            raise ValueError('Invalid pre-collapse geometry.')
        if baseline:
            validate_regions([dict(id=region['id'], layerId=region['layerId'], prompt=region['prompt'], cacheKey=region['cacheKey'], contours=baseline)], layers)
        spans = region.get('transferredSpans', [])
        if not isinstance(spans, list) or len(spans) > 500000:
            raise ValueError('Invalid transferred curves.')
        for span in spans:
            if not isinstance(span, dict) or span.get('edgeKind') != 'cut':
                raise ValueError('Invalid transferred curve.')
            for key in ('startX', 'startY', 'control1X', 'control1Y', 'control2X', 'control2Y', 'endX', 'endY', 'startT', 'endT'):
                value = span.get(key)
                if type(value) not in (int, float) or not math.isfinite(value) or abs(value) > 300000:
                    raise ValueError('Invalid transferred curve coordinate.')
            if not 0 <= span['startT'] < span['endT'] <= 1:
                raise ValueError('Invalid transferred curve interval.')
        for contour in region['contours']:
            group = contour.get('fillGroup', 0) if isinstance(contour, dict) else 0
            if type(group) is not int or not 0 <= group < 10000:
                raise ValueError('Invalid contour fill group.')
            vertices = contour.get('vertices') if isinstance(contour, dict) else None
            if not isinstance(vertices, list) or len(vertices) < 2:
                raise ValueError('A closed contour needs at least two vertices.')
            count += len(vertices)
            if count > 500000:
                raise ValueError('Region geometry is too large.')
            vertex_ids = set()
            for vertex in vertices:
                if not isinstance(vertex, dict) or vertex.get('edgeKind') not in ('alpha', 'cut'):
                    raise ValueError('Invalid boundary kind.')
                if not isinstance(vertex.get('id'), str) or vertex['id'] in vertex_ids:
                    raise ValueError('Invalid vertex identity.')
                vertex_ids.add(vertex['id'])
                for key in ('seamId', 'junctionId'):
                    if vertex.get(key) is not None and (not isinstance(vertex[key], str) or not 1 <= len(vertex[key]) <= 64):
                        raise ValueError('Invalid shared boundary identity.')
                if type(vertex.get('seamReverse', False)) is not bool:
                    raise ValueError('Invalid shared boundary direction.')
                for key in ('x', 'y', 'inX', 'inY', 'outX', 'outY'):
                    value = vertex.get(key)
                    if type(value) not in (int, float) or not math.isfinite(value) or abs(value) > 300000:
                        raise ValueError('Invalid Bezier coordinate.')
                if vertex.get('junctionId') and not region.get('deleted'):
                    node = (region['layerId'],vertex['junctionId'])
                    point = (vertex['x'],vertex['y'])
                    if node in shared_nodes and not np.allclose(point,shared_nodes[node],rtol=0,atol=1e-8):
                        raise ValueError('Shared Bezier junctions disagree.')
                    shared_nodes[node] = point
            for index, a in enumerate(vertices):
                if not a.get('seamId') or region.get('deleted'):
                    continue
                b = vertices[(index+1) % len(vertices)]
                curve = ((a['x'], a['y']), (a['outX'], a['outY']), (b['inX'], b['inY']), (b['x'], b['y']))
                if a.get('seamReverse'):
                    curve = curve[::-1]
                key = (region['layerId'], a['seamId'])
                if a['seamId'] in region_seams:
                    raise ValueError('A region contains a duplicate shared edge.')
                region_seams.add(a['seamId'])
                if key in shared_curves and not np.allclose(curve, shared_curves[key], rtol=0, atol=1e-8):
                    raise ValueError('Shared Bezier boundaries disagree. Recalculate or detach the shared edges.')
                shared_curves[key] = curve


def _fit(points, tolerance=1.0, compact=False):
    """Least-squares cubics, recursively subdivided at the worst sample error."""
    points = np.asarray(points, dtype=float)
    stack = [points]
    result = []
    while stack:
        p = stack.pop()
        if len(p) == 2:
            result.append((p[0], p[0]+(p[-1]-p[0])/3, p[0]+2*(p[-1]-p[0])/3, p[-1]))
            continue
        distances = np.linalg.norm(np.diff(p, axis=0), axis=1)
        length = distances.sum()
        if len(p) == 2 or length == 0:
            result.append((p[0], p[0]+(p[-1]-p[0])/3, p[0]+2*(p[-1]-p[0])/3, p[-1]))
            continue
        t = np.r_[0, np.cumsum(distances)] / length
        # A staircase changes sampling speed along a smooth edge. Before adding
        # an anchor, project each sample along the cubic tangent and fit again.
        for attempt in range(4 if compact else 1):
            u = 1-t
            basis = np.column_stack((3*u*u*t, 3*u*t*t))
            controls = np.linalg.lstsq(basis, p-u[:, None]**3*p[0]-t[:, None]**3*p[-1], rcond=None)[0]
            fit = u[:, None]**3*p[0] + basis @ controls + t[:, None]**3*p[-1]
            error = np.linalg.norm(fit-p, axis=1)
            split = int(np.argmax(error))
            safe = all(np.linalg.norm(c-p[0]) <= length*1.5 for c in controls)
            if error[split] <= tolerance or not safe or not compact or attempt == 3:
                break
            tangent = 3 * (u[:,None]**2 * (controls[0]-p[0]) +
                           (2*u*t)[:,None] * (controls[1]-controls[0]) + t[:,None]**2 * (p[-1]-controls[1]))
            step = ((p-fit)*tangent).sum(axis=1) / np.maximum((tangent*tangent).sum(axis=1), 1e-12)
            middle = (t[:-1]+t[1:]) / 2
            t[1:-1] = np.clip(t[1:-1]+step[1:-1], middle[:-1], middle[1:])
        if error[split] <= tolerance and safe:
            result.append((p[0], controls[0], controls[1], p[-1]))
        else:
            split = min(len(p)-2, max(1, split))
            stack.extend((p[split:], p[:split+1]))
    return result


def pixel_loops(filled, support):
    """Walk directed unit edges with the filled pixel on the right."""
    h, w = filled.shape
    edges = {}
    def add(x, y, dx, dy, outside_x, outside_y):
        kind = 'alpha' if not (0 <= outside_x < w and 0 <= outside_y < h and support[outside_y, outside_x]) else 'cut'
        edges.setdefault((x, y), []).append(((x+dx, y+dy), kind))
    padded = np.pad(filled, 1)
    for y, x in zip(*np.nonzero(filled & ~padded[:-2, 1:-1])): add(int(x), int(y), 1, 0, x, y-1)
    for y, x in zip(*np.nonzero(filled & ~padded[1:-1, 2:])): add(int(x)+1, int(y), 0, 1, x+1, y)
    for y, x in zip(*np.nonzero(filled & ~padded[2:, 1:-1])): add(int(x)+1, int(y)+1, -1, 0, x, y+1)
    for y, x in zip(*np.nonzero(filled & ~padded[1:-1, :-2])): add(int(x), int(y)+1, 0, -1, x-1, y)
    while edges:
        start = next(iter(edges))
        point, previous = start, None
        points, kinds = [], []
        while True:
            choices = edges[point]
            def turn(choice):
                if previous is None: return 0
                dx, dy = point[0]-previous[0], point[1]-previous[1]
                ex, ey = choice[0][0]-point[0], choice[0][1]-point[1]
                # Keep diagonally touching islands on separate loops.
                return {(1, 0): 0, (0, 1): 1, (-1, 0): 2, (0, -1): 3}[(dx*ey-dy*ex, dx*ex+dy*ey)]
            choice = min(choices, key=turn)
            choices.remove(choice)
            if not choices: del edges[point]
            points.append(point); kinds.append(choice[1])
            previous, point = point, choice[0]
            if point == start: break
        yield points, kinds


def trace_region(mask, alpha, layer_id, prompt='', cache_key='', is_alpha=False, tolerance=1.0, max_span=64, clip_alpha=True, compact=False, synthesize=False):
    """Trace directed pixel edges; split cubics wherever edge provenance changes.

    clip_alpha=False lets a grown outline extend past the source silhouette;
    edge kinds still follow the real alpha, so those outer edges keep the
    exact-footprint treatment of any transparency boundary. The dedicated
    alpha reference is itself curve-fitted: it is a Bezier description of the
    cutout, not a serialization of every pixel stair step.
    """
    support = np.asarray(alpha) > 0
    filled = np.asarray(mask, dtype=bool) & support if clip_alpha else np.asarray(mask, dtype=bool)
    h, w = filled.shape
    contours = []
    for points, kinds in pixel_loops(filled, support):
        n = len(points)
        directions = [(points[(i+1)%n][0]-points[i][0], points[(i+1)%n][1]-points[i][1]) for i in range(n)]
        simple_polygon = sum(directions[i] != directions[i-1] for i in range(n)) <= 8
        if synthesize and compact and is_alpha and not simple_polygon and n >= 48 and len(set(kinds)) == 1:
            contacts = []
            for i,(x,y) in enumerate(points):
                if 0 < x < w and 0 < y < h:
                    nw,ne = filled[y-1,x-1],filled[y-1,x]
                    if nw != ne and nw == filled[y,x] and ne == filled[y,x-1]:
                        contacts.append(i)
            curves = checked_synthesis(points, tolerance, contacts)
            vertices = []
            for i, (start, outgoing, _, _) in enumerate(curves):
                incoming = curves[i-1][2]
                vertices.append(dict(id=uuid.uuid4().hex, x=float(start[0]), y=float(start[1]),
                    inX=float(incoming[0]), inY=float(incoming[1]),
                    outX=float(outgoing[0]), outY=float(outgoing[1]), edgeKind=kinds[0]))
            contours.append(dict(vertices=vertices))
            continue
        # Keep long straight-run corners, all provenance transitions, and bounded
        # fit windows. Alpha edges on ordinary selection regions retain their
        # exact pixel footprint. The dedicated alpha reference is intentionally
        # fitted just like a cut edge so the visible alpha outline is a genuine
        # Bezier curve rather than a pixel contour encoded as straight cubics.
        breaks = set() if compact else {0, n//2}
        for i in range(n):
            before, after = directions[i-1], directions[i]
            exact_alpha_edge = kinds[i] == 'alpha' and not is_alpha
            if kinds[i] != kinds[i-1] or ((exact_alpha_edge or n <= 12 or simple_polygon) and before != after):
                breaks.add(i)
            elif before != after:
                prev = (points[i-1][0]-points[(i-4)%n][0], points[i-1][1]-points[(i-4)%n][1])
                nxt = (points[(i+4)%n][0]-points[(i+1)%n][0], points[(i+4)%n][1]-points[(i+1)%n][1])
                if prev == (before[0]*3, before[1]*3) and nxt == (after[0]*3, after[1]*3): breaks.add(i)
        if not breaks:
            breaks.add(0)
        if len(breaks) == 1:
            breaks.add((next(iter(breaks)) + n//2) % n)
        indices = sorted(breaks)
        indices.append(indices[0] + n)
        segments = []
        closed = points + points[:indices[0]+1]
        for a, b in zip(indices, indices[1:]):
            for first in range(a, b, max_span):
                last = min(b, first+max_span)
                run = closed[first:last+1]
                kind = kinds[first % n]
                exact_alpha_edge = kind == 'alpha' and not is_alpha
                fitted = _fit([run[0], run[-1]] if exact_alpha_edge else run, tolerance, compact)
                segments.extend((s, kind) for s in fitted)
        vertices = []
        for i, (s, kind) in enumerate(segments):
            incoming = segments[i-1][0][2]
            vertices.append(dict(id=uuid.uuid4().hex, x=float(s[0][0]), y=float(s[0][1]),
                inX=float(incoming[0]), inY=float(incoming[1]), outX=float(s[1][0]), outY=float(s[1][1]), edgeKind=kind))
        contour = dict(vertices=vertices)
        if compact:
            simplify_outline(dict(contours=[contour]), min(tolerance, 1.5))
        contours.append(contour)
    region = dict(id=uuid.uuid4().hex, layerId=layer_id, prompt=prompt, cacheKey=cache_key,
                isAlpha=is_alpha, edited=False, contours=contours)
    return region


def region_bounds(region):
    """Bounding box over every anchor and handle, as (left, top, right, bottom)."""
    coordinates = [(v[x], v[y]) for contour in region['contours'] for v in contour['vertices']
                   for x, y in (('x', 'y'), ('inX', 'inY'), ('outX', 'outY'))]
    if not coordinates:
        return None
    xs, ys = zip(*coordinates)
    return min(xs), min(ys), max(xs), max(ys)


def sample_contour(contour, clip=None):
    vertices = contour['vertices']
    points = []
    for i, v in enumerate(vertices):
        end = vertices[(i+1) % len(vertices)]
        p = np.array([[v['x'], v['y']], [v['outX'], v['outY']], [end['inX'], end['inY']], [end['x'], end['y']]])
        # A Bezier stays inside the convex hull of its controls. An edge
        # wholly outside one half-plane can be replaced by its chord without
        # changing even-odd coverage inside the requested rectangle.
        if clip is not None and (p[:,0].max()<0 or p[:,1].max()<0 or p[:,0].min()>clip[0] or p[:,1].min()>clip[1]):
            points.append(p[0])
            continue
        count = max(2, min(4096, int(np.linalg.norm(np.diff(p, axis=0), axis=1).sum()*4)+1))
        t = np.linspace(0, 1, count, endpoint=False)[:, None]; u = 1-t
        points.extend(u**3*p[0]+3*u*u*t*p[1]+3*u*t*t*p[2]+t**3*p[3])
    return np.asarray(points)


def rasterize_coverage(region, size, *, tile=False):
    """Integrate horizontal coverage on 16 subpixel scanlines per output row."""
    groups = {}
    for contour in region['contours']:
        if len(contour['vertices']) >= 2:
            groups.setdefault(contour.get('fillGroup', 0), []).append(contour)
    result = Image.new('L', size)
    width, height = size
    samples = 16
    for contours in groups.values():
        crossings = []
        rows = []
        for contour in contours:
            points = sample_contour(contour, size if tile else None)
            ends = np.roll(points, -1, axis=0)
            # A half-open y interval counts a shared endpoint exactly once.
            limits = np.ceil(points[:, 1] * samples - .5).clip(0, height * samples).astype(np.intp)
            next_limits = np.roll(limits, -1)
            counts = np.abs(next_limits - limits)
            edge = np.repeat(np.arange(len(points)), counts)
            start = np.minimum(limits, next_limits) - (np.cumsum(counts) - counts)
            row = np.arange(len(edge)) + start[edge]
            a, b = points[edge], ends[edge]
            fraction = ((row + .5) / samples - a[:, 1]) / (b[:, 1] - a[:, 1])
            crossings.append((a[:, 0] + fraction * (b[:, 0] - a[:, 0])).clip(0, width))
            rows.append(row)
        row, x = np.concatenate(rows), np.concatenate(crossings)
        if not len(row):
            continue
        order = np.lexsort((x, row))
        y = row[order] // samples
        x = x[order]
        # Sorted pairs bound the interior, including holes under even-odd fill.
        # Each crossing changes the running coverage across its two adjacent
        # columns. Accumulate in strips to bound memory on large artwork.
        left, right = int(np.floor(x.min())), int(np.ceil(x.max()))
        if left == right:
            continue
        for top in range(int(y[0]), int(y[-1]) + 1, 128):
            bottom = min(top + 128, int(y[-1]) + 1)
            lo, hi = np.searchsorted(y, [top, bottom])
            if lo == hi:
                continue
            positions = x[lo:hi] - left
            columns = positions.astype(np.intp)
            fraction = positions - columns
            direction = np.ones(hi - lo)
            direction[1::2] = -1
            delta = np.zeros((bottom - top, right - left + 2))
            local_rows = y[lo:hi] - top
            np.add.at(delta, (local_rows, columns), direction * (1 - fraction))
            np.add.at(delta, (local_rows, columns + 1), direction * fraction)
            area = np.cumsum(delta[:, :-2], axis=1)
            strip = Image.fromarray(np.rint(area.clip(0, samples) * (255 / samples)).astype(np.uint8))
            if len(groups) > 1:
                strip = ImageChops.lighter(strip, result.crop((left, top, right, bottom)))
            result.paste(strip, (left, top))
    return result


def rasterize(region, size):
    """4x subpixel coverage and bicubic reduction; bounded horizontal tiles."""
    groups = {}
    for contour in region['contours']:
        groups.setdefault(contour.get('fillGroup', 0), []).append(contour)
    if len(groups) > 1:
        # Islands combined into one output retain their exact source curves.
        # Holes use even-odd fill within each region; overlapping regions union.
        result = Image.new('L', size)
        for contours in groups.values():
            plain = dict(contours=[dict(vertices=c['vertices']) for c in contours])
            result = ImageChops.lighter(result, rasterize(plain, size))
        return result
    w, h = size
    polygons = [sample_contour(c) for c in region['contours']]
    result = Image.new('L', size)
    if not polygons: return result
    bounds = np.concatenate(polygons)
    left = max(0, int(np.floor(bounds[:, 0].min()))-2)
    right = min(w, int(np.ceil(bounds[:, 0].max()))+3)
    top = max(0, int(np.floor(bounds[:, 1].min()))-2)
    bottom = min(h, int(np.ceil(bounds[:, 1].max()))+3)
    if right <= left or bottom <= top: return result
    for tile_y in range(top, bottom, 256):
        end = min(bottom, tile_y+256)
        a, b = max(0, tile_y-3), min(h, end+3)
        canvas = Image.new('1', ((right-left)*4, (b-a)*4))
        for polygon in polygons:
            if polygon[:, 1].max() < a or polygon[:, 1].min() > b: continue
            part = Image.new('1', canvas.size)
            # Convert the complete coordinate array in native code instead of
            # allocating Python tuples for every subpixel sample in every tile.
            coordinates = ((polygon - (left, a))*4-.5).ravel().tolist()
            ImageDraw.Draw(part).polygon(coordinates, fill=1)
            canvas = ImageChops.logical_xor(canvas, part)
        reduced = canvas.convert('L').resize((right-left, b-a), Image.Resampling.BICUBIC)
        result.paste(reduced.crop((0, tile_y-a, right-left, end-a)), (left, tile_y))
    return result


def antialias_owned(mask, alpha, region, *, preserve_ownership=True):
    """Smooth internal edges, retaining the exact source silhouette and alpha."""
    coverage = np.asarray(rasterize(region, mask.size)).copy()
    # Source curves have independent visible coverage. Their edge preservation
    # must not vary with exclusive ownership or the region's edited flag.
    owned = (np.asarray(mask) > 0) if preserve_ownership else coverage >= 128
    support = np.asarray(alpha) > 0
    inherited = support & ~binary_erosion(support, structure=np.ones((3, 3)), border_value=0)
    coverage[inherited & owned] = 255
    coverage[~support] = 0
    # Every owned faint pixel survives; antialiasing may extend into a neighbor.
    minimum = np.ceil(255 / np.maximum(np.asarray(alpha, dtype=float), 1)).astype(np.uint8)
    coverage[owned] = np.maximum(coverage[owned], minimum[owned])
    return Image.fromarray(coverage)


def shared_coverage(region, siblings, alpha):
    """Joint source-over coverage for welded geometry, independent of draw order.

    In a fractional shared pixel, distribute optical density rather than alpha:
    product(1 - a_i) == 1 - source_alpha. Each part remains <= source alpha.
    Opaque boundary pixels get one fully covering member to avoid a dark fringe.
    No padding is added to vector geometry or exclusive ownership.
    """
    source = np.asarray(alpha, dtype=np.float64) / 255
    size = alpha.size
    blocked = None
    if region.get('isUnlabeled') or any(r.get('isUnlabeled') for r in siblings):
        blocked = np.zeros(source.shape, dtype=bool)
        for candidate in siblings:
            if not candidate.get('isUnlabeled') and not candidate.get('isAlpha') and not candidate.get('deleted'):
                blocked |= np.asarray(rasterize(candidate, size)) >= 128
    current = np.asarray(rasterize(region, size), dtype=np.float64) / 255
    if region.get('isUnlabeled') and blocked is not None:
        current[blocked] = 0
    total = current.copy()
    strongest = current.copy()
    wins = current > 0
    others = []
    key = (region.get('prompt', ''), region.get('islandKey') or '', region['id'])
    for sibling in siblings:
        if sibling['id'] == region['id'] or sibling.get('isAlpha') or sibling.get('deleted'):
            continue
        other = np.asarray(rasterize(sibling, size), dtype=np.float64) / 255
        if sibling.get('isUnlabeled') and blocked is not None:
            other[blocked] = 0
        others.append(np.rint(other*255).astype(np.uint8))
        total += other
        other_key = (sibling.get('prompt', ''), sibling.get('islandKey') or '', sibling['id'])
        better = (other > strongest) | ((other == strongest) & (other_key < key))
        wins[better] = False
        strongest = np.maximum(strongest, other)
    density = np.log1p(-np.minimum(source, 1 - 1e-12))
    def quantized_opacity(coverage):
        weights = np.divide(coverage, total, out=np.zeros_like(total), where=total > 0)
        # Quantize visible alpha, not its mask multiplier. Rounding independent
        # multipliers loses all faint alpha when several parts share a pixel.
        return np.floor(-np.expm1(weights*density)*255)
    visible = quantized_opacity(current)
    remaining = np.ones_like(source)
    for other in others:
        remaining *= 1-quantized_opacity(other.astype(float)/255)/255
    # Non-winners round down. One stable winner carries the residual, conserving
    # source-over alpha to one byte without accumulating rounding across parts.
    residual = 1-np.divide(1-source,remaining,out=np.zeros_like(source),where=remaining>0)
    visible[wins] = np.ceil(np.clip(residual[wins],0,source[wins])*255-1e-10)
    source_bytes = np.asarray(alpha,dtype=np.int32)
    visible = np.minimum(visible,source_bytes).astype(np.int32)
    visible[current == 0] = 0
    coverage = np.floor_divide(visible*255+source_bytes-1,np.maximum(source_bytes,1))
    return Image.fromarray(np.clip(coverage,0,255).astype(np.uint8))


def transfer_spans(original, mask, alpha):
    """Transfer exact de Casteljau subcurves that still border this output part.

    The ownership raster determines interval membership at quarter-pixel spacing.
    Alpha contacts are omitted: the output's exact alpha contour wins there.
    Parameters preserve provenance even when an overlap splits an authored edge.
    """
    owned = np.asarray(mask) > 0
    support = np.asarray(alpha) > 0
    h, w = owned.shape
    bounds = mask.getbbox()
    if bounds is None: return []
    def lookup(values, points):
        x = np.floor(points[:, 0]).astype(int); y = np.floor(points[:, 1]).astype(int)
        inside = (x >= 0) & (x < w) & (y >= 0) & (y < h)
        result = np.zeros(len(points), dtype=bool)
        result[inside] = values[y[inside], x[inside]]
        return result
    def split(p, t):
        a = p[:-1]*(1-t)+p[1:]*t
        b = a[:-1]*(1-t)+a[1:]*t
        c = b[0]*(1-t)+b[1]*t
        return np.array([p[0], a[0], b[0], c]), np.array([c, b[1], a[2], p[3]])
    spans = []
    for contour in original['contours']:
        vertices = contour['vertices']
        for i, v in enumerate(vertices):
            if v['edgeKind'] == 'alpha' and not original.get('edited'): continue
            end = vertices[(i+1) % len(vertices)]
            p = np.array([[v['x'], v['y']], [v['outX'], v['outY']], [end['inX'], end['inY']], [end['x'], end['y']]])
            if p[:, 0].max() < bounds[0]-1 or p[:, 0].min() > bounds[2]+1 or p[:, 1].max() < bounds[1]-1 or p[:, 1].min() > bounds[3]+1: continue
            count = max(4, min(16384, int(np.linalg.norm(np.diff(p, axis=0), axis=1).sum()*4)+1))
            t = (np.arange(count)+.5)[:, None]/count; u = 1-t
            points = u**3*p[0]+3*u*u*t*p[1]+3*u*t*t*p[2]+t**3*p[3]
            tangent = 3*u*u*(p[1]-p[0])+6*u*t*(p[2]-p[1])+3*t*t*(p[3]-p[2])
            norm = np.maximum(np.linalg.norm(tangent, axis=1), 1e-9)
            normal = np.column_stack((-tangent[:, 1], tangent[:, 0]))/norm[:, None]*.8
            left, right = points+normal, points-normal
            keep = (lookup(owned, left) != lookup(owned, right)) & lookup(support, left) & lookup(support, right)
            changes = np.diff(np.r_[False, keep, False].astype(int))
            for first, last in zip(np.flatnonzero(changes == 1), np.flatnonzero(changes == -1)):
                a = 0.0 if first == 0 else float((first+.5)/count)
                b = 1.0 if last == count else float((last-.5)/count)
                if (b-a)*np.linalg.norm(np.diff(p, axis=0), axis=1).sum() < .25: continue
                head = split(p, b)[0]
                sub = split(head, a/b)[1] if a else head
                spans.append(dict(sourceRegionId=original['id'], sourceVertexId=v['id'], sourceEndVertexId=end['id'], startT=a, endT=b,
                    startX=float(sub[0, 0]), startY=float(sub[0, 1]), control1X=float(sub[1, 0]), control1Y=float(sub[1, 1]),
                    control2X=float(sub[2, 0]), control2Y=float(sub[2, 1]), endX=float(sub[3, 0]), endY=float(sub[3, 1]), edgeKind='cut'))
    return spans
