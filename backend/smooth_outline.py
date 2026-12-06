"""Fit editable closed outlines to sustained turns at the scale of source pixels."""
import numpy as np
from scipy.ndimage import gaussian_filter1d, maximum_filter1d


def _unit(v):
    return v / np.maximum(np.linalg.norm(v, axis=-1, keepdims=True), 1e-12)


def smooth_loop(points, tolerance, contacts=(), *, closed=True):
    # The input walks unit pixel edges. Circular filters therefore have a
    # source-pixel support independent of contour orientation and starting index.
    raw = np.asarray(points, dtype=float)
    n = len(raw)
    span = np.ptp(raw, axis=0)
    # Long illustrated outlines support broader synthesis than a small eye.
    # Scale sublinearly, with a ceiling in source pixels.
    scale = np.clip(np.sqrt(span.max() / 100), 1., 2.4)
    # Twice area / perimeter estimates the width of a long ribbon even when
    # it runs diagonally and has a large bounding box. Keep subpixel precision
    # on thin strokes, including at the finest end of the tolerance control.
    following = np.roll(raw, -1, axis=0)
    width_estimate = abs(np.sum(raw[:,0]*following[:,1]-raw[:,1]*following[:,0])) / n
    if closed:
        tolerance = min(tolerance, max(.1, width_estimate / (6 * scale)))
    width = min(max(1., tolerance * 2.5 * scale), 8., n / 32)
    soft = gaussian_filter1d(raw, width, axis=0, mode='wrap' if closed else 'nearest')
    radius = max(3, round(width * 2))
    def turn(step):
        before = _unit(soft - np.roll(soft, step, axis=0))
        after = _unit(np.roll(soft, -step, axis=0) - soft)
        return 1 - (before * after).sum(axis=1)
    strength = np.minimum(turn(radius), turn(2 * radius))
    peaks = np.flatnonzero((strength > .32) &
                           (strength == maximum_filter1d(strength, 2*radius+1, mode='wrap')))
    corners = set()
    for i in sorted(peaks, key=lambda k: -strength[k]):
        if not closed and (i < radius or i >= n-radius):
            continue
        if all(min(abs(i-j), n-abs(i-j)) > radius for j in corners):
            corners.add(int(i))
    # Diagonally adjacent pixels can belong to distinct contour loops while
    # forming a single visible stroke. Preserve its staircase at the contact.
    for i in contacts:
        for j in range(i-3,i+4):
            here = j % n
            soft[here] = raw[here]
            if j in (i-3,i+3) or np.any(raw[here]-raw[(j-1)%n] != raw[(j+1)%n]-raw[here]):
                corners.add(here)
    if not closed:
        corners.update((0, n-1))
    soft[list(corners)] = raw[list(corners)]
    tangents = _unit(np.roll(soft, -radius, axis=0) - np.roll(soft, radius, axis=0))
    # A closed loop needs well-separated starting anchors even when it has no corners.
    breaks = set(corners)
    if not breaks:
        breaks.add(int(np.lexsort((soft[:,0], soft[:,1]))[0]))
    while closed and len(breaks) < 3:
        order = sorted(breaks)
        gap, start = max((b-a, a) for a,b in zip(order, order[1:]+[order[0]+n]))
        breaks.add((start + gap//2) % n)
    order = sorted(breaks)
    path = np.vstack([soft, soft]) if closed else soft
    limit = min(tolerance * 1.65 * scale, max(.35, span.min() * .045))
    def fit(a, b):
        p = path[a:b+1]
        lengths = np.linalg.norm(np.diff(p,axis=0),axis=1)
        s = np.r_[0., np.cumsum(lengths)]
        t = s / max(s[-1], 1e-12)
        k = min(radius, max(1,(b-a)//4))
        left = _unit(p[k]-p[0]) if a%n in corners else tangents[a%n]
        right = _unit(p[-1]-p[-1-k]) if b%n in corners else tangents[b%n]
        for attempt in range(3):
            u = 1-t
            h, j = 3*u*u*t, 3*u*t*t
            A = np.stack((h[:,None]*left, -j[:,None]*right), axis=2).reshape(-1,2)
            residual = p - (u**3+h)[:,None]*p[0] - (j+t**3)[:,None]*p[-1]
            arms = np.linalg.lstsq(A,residual.ravel(),rcond=None)[0].clip(0, s[-1]*.8)
            c, d = p[0]+arms[0]*left, p[-1]-arms[1]*right
            fitted = u[:,None]**3*p[0]+h[:,None]*c+j[:,None]*d+t[:,None]**3*p[-1]
            error = np.linalg.norm(p-fitted,axis=1)
            split = int(np.argmax(error))
            if error[split] <= limit:
                # A cubic's deviation from its chord is bounded by
                # max|B''| * dt^2 / 8. This catches between-sample bulges.
                curvature = 6*max(np.linalg.norm(d-2*c+p[0]),np.linalg.norm(p[-1]-2*d+c))
                if np.max(np.maximum(error[:-1],error[1:]) + curvature*np.diff(t)**2/8) <= limit:
                    return (p[0],c,d,p[-1]), 0
            if attempt < 2:
                derivative = 3*(u[:,None]**2*(c-p[0])+(2*u*t)[:,None]*(d-c)+t[:,None]**2*(p[-1]-d))
                step = ((p-fitted)*derivative).sum(axis=1)/np.maximum((derivative**2).sum(axis=1),1e-12)
                mid = (t[:-1]+t[1:])/2
                t[1:-1] = np.clip(t[1:-1]+step[1:-1],mid[:-1],mid[1:])
        if b-a == 1:
            chord = (p[-1]-p[0])/3
            return (p[0],p[0]+chord,p[-1]-chord,p[-1]), 0
        return None, a+max(1,min(b-a-1,split))

    result = []
    stops = order[1:] + ([order[0]+n] if closed else [])
    for start, stop in zip(order, stops):
        pending = [(start,stop)]
        spans = []
        while pending:
            a,b = pending.pop()
            curve,split = fit(a,b)
            if curve is None:
                pending.extend(((split,b),(a,split)))
            else:
                spans.append((a,b,curve))
        # Select the fewest cubics over the fitted knots in a local window.
        costs, previous = [0], []
        for end, (_,b,original) in enumerate(spans, 1):
            best = (costs[-1]+1,end-1,original)
            for i in range(max(0,end-12), end-1):
                if costs[i]+1 >= best[0]:
                    continue
                merged,_ = fit(spans[i][0],b)
                if merged is not None:
                    best = (costs[i]+1,i,merged)
            costs.append(best[0])
            previous.append(best[1:])
        selected = []
        i = len(spans)
        while i:
            i,curve = previous[i-1]
            selected.append((spans[i][0],curve))
        runs = list(reversed(selected))
        # A fixed bad join can prevent a merge on either side. Refit three
        # neighboring spans as two, allowing the middle knot to slide along
        # the sampled boundary. Every accepted replacement reduces the count.
        index = 0
        while index+2 < len(runs):
            a = runs[index][0]
            b = runs[index+3][0] if index+3 < len(runs) else stop
            for fraction in (.5,.375,.625,.25,.75):
                middle = a + round((b-a)*fraction)
                if not a < middle < b:
                    continue
                first,_ = fit(a,middle)
                if first is None:
                    continue
                second,_ = fit(middle,b)
                if second is not None:
                    runs[index:index+3] = [(a,first),(middle,second)]
                    index = max(0,index-2)
                    break
            else:
                index += 1
        result.extend(curve for _,curve in runs)
    return result


def checked_synthesis(points, tolerance, contacts):
    """Retry a tighter fit if rasterization breaks a narrow neck or closes a hole."""
    from regions import rasterize_coverage
    from scipy.ndimage import binary_dilation, find_objects, label
    raw = np.asarray(points)
    origin = raw.min(axis=0)-2
    local = raw-origin
    width,height = local.max(axis=0)+3
    crossings = np.zeros((height,width), dtype=np.uint8)
    end = np.roll(local,-1,axis=0)
    vertical = end[:,1] != local[:,1]
    np.logical_xor.at(crossings,(np.minimum(local[vertical,1],end[vertical,1]),local[vertical,0]),True)
    np.bitwise_xor.accumulate(crossings,axis=1,out=crossings)
    exact = crossings.view(bool)
    # A heavily peppered edge can have hundreds of diagonal pixel contacts.
    # For substantial shapes compare persistent components at the fitting
    # scale. A few isolated contacts (lettering and thin strokes) stay exact.
    noisy = len(contacts) >= 12 and exact.sum()/len(raw) > 4
    minimum_area = max(1, round(36*tolerance**2)) if noisy else 1
    if noisy:
        contacts = []
    def topology(mask):
        def count(binary, neighbors):
            ids,total = label(binary,structure=neighbors)
            if minimum_area == 1:
                return total
            return np.count_nonzero(np.bincount(ids.ravel())[1:] >= minimum_area)
        return count(mask,np.ones((3,3))), count(~mask,None)
    expected = topology(exact)
    def compact_world_curves(curves):
        if len(curves) >= 128:
            from outline_simplify import reduce_dense_contour
            vertices = [dict(x=p[0], y=p[1], outX=c[0], outY=c[1],
                             inX=curves[i-1][2][0], inY=curves[i-1][2][1], edgeKind='alpha')
                        for i,(p,c,_,_) in enumerate(curves)]
            reduced = reduce_dense_contour(dict(vertices=vertices), (int(width), int(height)), tolerance)
            footprint = np.asarray(rasterize_coverage(dict(contours=[reduced]), (int(width),int(height)))) >= 128
            if topology(footprint) != expected or (footprint & exact).sum() < .94*(footprint | exact).sum():
                return [tuple(control+origin for control in curve) for curve in curves]
            vs = reduced['vertices']
            curves = [(np.array([a['x'],a['y']]), np.array([a['outX'],a['outY']]),
                       np.array([b['inX'],b['inY']]), np.array([b['x'],b['y']]))
                      for a,b in zip(vs,vs[1:]+vs[:1])]
        return [tuple(control+origin for control in curve) for curve in curves]
    if not contacts:
        # A uniformly thin diagonal often has hundreds of pixel stair steps.
        # Try a four-sided strip in its own coordinate system before fitting
        # turns. Its width comes from area, avoiding inflated raster corners.
        centered = local-local.mean(axis=0)
        _,axes = np.linalg.eigh(centered.T @ centered)
        across,along = (centered @ axes).T
        length = np.ptp(along)
        thickness = exact.sum()/max(1.,length)
        if .75 <= thickness <= 12 and length >= 8*thickness:
            low,high = along.min(),along.max()
            sides = np.array([[-thickness/2,low],[thickness/2,low],
                              [thickness/2,high],[-thickness/2,high]])
            ends = sides @ axes.T + local.mean(axis=0)
            gap = np.minimum(np.abs(np.abs(across)-thickness/2),np.minimum(along-low,high-along))
            if gap.max() < 1.25:
                # Preserve loop winding as well as coordinates.
                def signed_area(p):
                    return np.sum(p[:,0]*np.roll(p[:,1],-1)-p[:,1]*np.roll(p[:,0],-1))
                if signed_area(ends)*signed_area(raw)<0:
                    ends = ends[::-1]
                vs = [dict(x=x,y=y,inX=x,inY=y,outX=x,outY=y) for x,y in ends]
                strip = np.asarray(rasterize_coverage(dict(contours=[dict(vertices=vs)]),(int(width),int(height))))>=128
                if topology(strip)==expected and (strip & exact).sum() >= .88*(strip | exact).sum():
                    ends += origin
                    return [(a,a+(b-a)/3,b-(b-a)/3,b) for a,b in zip(ends,np.roll(ends,-1,axis=0))]
    protected = set(contacts)
    for factor in (1., 1., 1., .4, .15):
        curves = smooth_loop(local,tolerance*factor,protected)
        vertices = []
        for i,(p,c,_,_) in enumerate(curves):
            incoming = curves[i-1][2]
            vertices.append(dict(x=p[0],y=p[1],outX=c[0],outY=c[1],inX=incoming[0],inY=incoming[1]))
        fit = np.asarray(rasterize_coverage(dict(contours=[dict(vertices=vertices)]),(int(width),int(height)))) >= 128
        if topology(fit)==expected and (fit & exact).sum() >= .94*(fit | exact).sum():
            return compact_world_curves(curves)
        # Pin source samples only around detached islands or sealed pockets.
        # Ordinary subpixel discrepancies along a long edge do not need repair.
        repair = np.zeros_like(exact)
        # A fit can join two existing surfaces or cut a narrow passage in
        # half. Both sides still overlap the source, so testing for vanished
        # islands alone misses this case. Locate the change on the boundary
        # and retain the original walk there at the next fitting pass.
        if topology(fit) != expected:
            changes, _ = label(exact != fit, structure=np.ones((3,3)))
            for index, box in enumerate(find_objects(changes), 1):
                y, x = box
                area = np.s_[max(0,y.start-2):y.stop+2, max(0,x.start-2):x.stop+2]
                changed = changes[area] == index
                before = exact[area]
                if topology(before) != topology(before ^ changed):
                    repair[area] |= changed
        for foreground, neighbors in ((True,np.ones((3,3))),(False,None)):
            before = exact if foreground else ~exact
            after = fit if foreground else ~fit
            for reference, candidate in ((before,after),(after,before)):
                ids,total = label(candidate,structure=neighbors)
                if total < 2:
                    continue
                size = np.bincount(ids.ravel())
                seen = np.bincount(ids[reference],minlength=len(size))
                suspect = (size>=minimum_area) & (seen < size*.5)
                suspect[0] = False
                repair |= suspect[ids]
        if repair.any():
            repair = binary_dilation(repair,iterations=3)
            protected.update(np.flatnonzero(repair[local[:,1],local[:,0]]))
    # Exact polygon fallback needs anchors only at actual changes of direction.
    direction = end-local
    bends = local[np.any(direction != np.roll(direction,1,axis=0),axis=1)]
    return compact_world_curves([(a,a+(b-a)/3,b-(b-a)/3,b) for a,b in zip(bends,np.roll(bends,-1,axis=0))])
