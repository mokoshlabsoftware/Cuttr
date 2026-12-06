"""Artifact cleanup for generated editable Divide outlines, in source pixels."""
import numpy as np


def _controls(vertices):
    return np.array([[(v['x'],v['y']), (v['outX'],v['outY']),
                      (w['inX'],w['inY']), (w['x'],w['y'])]
                     for v,w in zip(vertices,vertices[1:]+vertices[:1])])


def _cross(a,b):
    return a[...,0]*b[...,1] - a[...,1]*b[...,0]


def curve_area(curves):
    # Green's theorem. Three Gauss nodes integrate this polynomial exactly.
    p = curves-curves[0,0]
    area = 0.
    for t,weight in zip((.5-np.sqrt(.15),.5,.5+np.sqrt(.15)),(5/18,4/9,5/18)):
        u = 1-t
        pos = u**3*p[:,0]+3*u*u*t*p[:,1]+3*u*t*t*p[:,2]+t**3*p[:,3]
        vel = 3*(u*u*(p[:,1]-p[:,0])+2*u*t*(p[:,2]-p[:,1])+t*t*(p[:,3]-p[:,2]))
        area += weight*_cross(pos,vel).sum()
    return abs(area)/2


def _merged(run):
    first,last = run[0],run[-1]
    x = sum(v['x'] for v in run)/len(run)
    y = sum(v['y'] for v in run)/len(run)
    return dict(first,x=x,y=y,inX=x+first['inX']-first['x'],inY=y+first['inY']-first['y'],
                outX=x+last['outX']-last['x'],outY=y+last['outY']-last['y'])


def _collapse_grid(vertices):
    curves = _controls(vertices)
    a,b = curves[:,0],curves[:,3]
    # Fit only local runs. Short anchor chords may still describe a long
    # curved excursion, so both tangent handles must fit its envelope too.
    local = np.all(np.ptp(curves,axis=1)<=1.00001,axis=1)
    integer = np.all(np.abs(a-np.rint(a))<1e-5,axis=1)
    same_cell = np.all(np.floor(a)==np.floor(b),axis=1)
    links = local & (same_cell | (integer & np.roll(integer,-1)))
    for i,v in enumerate(vertices):
        if v['edgeKind'] != vertices[i-1]['edgeKind']:
            links[i] = links[i-1] = False
    if not links.any():
        return vertices
    if links.all():
        # A completely pixel-stepped loop still needs three distinct arcs.
        n = len(links)
        links[[0,n//3,2*n//3]] = False
    start = (int(np.flatnonzero(~links)[0])+1)%len(vertices)
    runs, run = [], []
    for offset in range(len(vertices)):
        idx = (start+offset)%len(vertices)
        run.append(vertices[idx])
        if not links[idx]:
            runs.append(run)
            run = []
    result = []
    for run in runs:
        if len(run)==1:
            result.extend(run)
            continue
        coords = np.array([(v['x'],v['y']) for v in run])
        if np.ptp(coords,axis=0).max() <= 2.01:
            result.append(_merged(run))
            continue
        # A long staircase has meaningful endpoints. Reduce its interior in
        # a one-pixel corridor, retaining the bends where the run changes course.
        from skimage.measure import approximate_polygon
        keep = approximate_polygon(coords,tolerance=1.)
        index = 0
        kept = []
        for point in keep:
            while not np.array_equal(coords[index],point):
                index += 1
            kept.append(dict(run[index]))
            index += 1
        for first,last in zip(kept,kept[1:]):
            first.update(outX=first['x'],outY=first['y'])
            last.update(inX=last['x'],inY=last['y'])
        result.extend(kept)
    return result if len(result)>=3 else vertices


def _polyline(curves):
    points = []
    pending = list(reversed(curves))
    while pending:
        p = pending.pop()
        chord = p[3]-p[0]
        fraction = np.clip((p[1:3]-p[0])@chord/max(chord@chord,1e-20),0,1)
        if np.max(np.linalg.norm(p[1:3]-p[0]-fraction[:,None]*chord,axis=1)) <= .025:
            points.append(p[0])
            continue
        a,b,c = (p[:-1]+p[1:])/2
        d,e = (a+b)/2,(b+c)/2
        mid = (d+e)/2
        pending.extend((np.array([mid,e,c,p[3]]),np.array([p[0],a,d,mid])))
    return np.array(points)


def _overlap(first,second):
    # Open segment crossings and shared intervals count. Test the incident
    # edges at vertex contacts separately to distinguish a crossing from a kiss.
    if len(first)>len(second):
        first,second = second,first
    ends = np.roll(second,-1,axis=0)
    lo,hi = np.minimum(second,ends),np.maximum(second,ends)
    contact = False
    for a,b in zip(first,np.roll(first,-1,axis=0)):
        eligible = np.all(hi>=np.minimum(a,b),axis=1)&np.all(lo<=np.maximum(a,b),axis=1)
        if not eligible.any():
            continue
        c,d = second[eligible],ends[eligible]
        side1,side2 = _cross(b-a,c-a),_cross(b-a,d-a)
        side3,side4 = _cross(d-c,a-c),_cross(d-c,b-c)
        if np.any((side1*side2 < -1e-12)&(side3*side4 < -1e-12)):
            return True
        axis = int(np.argmax(abs(b-a)))
        length = np.minimum(np.maximum(c[:,axis],d[:,axis]),max(a[axis],b[axis])) - np.maximum(np.minimum(c[:,axis],d[:,axis]),min(a[axis],b[axis]))
        if np.any((abs(side1)<1e-9)&(abs(side2)<1e-9)&(length>1e-7)):
            return True
        contact |= np.any((side1*side2<=0)&(side3*side4<=0))
    if contact:
        from skimage.measure import points_in_poly
        midpoints = (first+np.roll(first,-1,axis=0))/2
        inside = points_in_poly(midpoints,second)
        return inside.any() and not inside.all()
    return False


def _crosses_retained(group, low, high, poly, retained):
    return any(group == g and np.all(high >= l) and np.all(low <= h) and _overlap(poly, other)
               for g, l, h, other in retained)


def remove_edited_overlaps(outline):
    """Keep authored cubics intact except for smaller ambiguous closed paths."""
    contours = outline['contours']
    if len(contours) < 2:
        return []
    entries = [(i, _controls(c['vertices'])) for i, c in enumerate(contours) if len(c['vertices']) >= 2]
    removed, retained = set(), []
    for i, curves in sorted(entries, key=lambda pair: -curve_area(pair[1])):
        contour = contours[i]
        group = contour.get('fillGroup', 0)
        low, high = curves.min(axis=(0,1)), curves.max(axis=(0,1))
        poly = _polyline(curves)
        if _crosses_retained(group, low, high, poly, retained):
            removed.add(i)
        else:
            retained.append((group, low, high, poly))
    if removed:
        outline['contours'] = [c for i,c in enumerate(contours) if i not in removed]
    return [contours[i] for i in sorted(removed)]


def clean_divide_outline(outline, min_area=16, island_area_percent=5, *, protect_seams=False):
    contours = outline['contours']
    if outline.get('edited') or not contours:
        return
    protected = set()
    entries = []
    for i,c in enumerate(contours):
        vertices = c['vertices']
        if any(v.get(k) for v in vertices for k in ('seamId','junctionId','weldId')):
            if not protect_seams:
                return
            protected.add(i)
        curves = _controls(vertices)
        entries.append((curve_area(curves),i))
    candidates = []
    for rank,(area,i) in enumerate(sorted(entries,key=lambda item:-item[0])):
        # An independently named tiny piece still needs an editable outline.
        if i not in protected and rank and area < min_area and not np.isclose(area,min_area,atol=1e-10,rtol=1e-12):
            continue
        contour = contours[i]
        vertices = contour['vertices'] if i in protected or rank == 0 and area < min_area else _collapse_grid(contour['vertices'])
        curves = _controls(vertices)
        cleaned_area = curve_area(curves)
        if i not in protected and rank and cleaned_area < min_area and not np.isclose(cleaned_area,min_area,atol=1e-10,rtol=1e-12):
            continue
        low,high = curves.min(axis=(0,1)),curves.max(axis=(0,1))
        group = contour.get('fillGroup',0)
        poly = _polyline(curves)
        candidates.append((cleaned_area,i,group,low,high,poly,vertices))
    retained = []
    accepted = set()
    roots = {}
    for area,i,group,low,high,poly,vertices in sorted(candidates,key=lambda item:(item[1] not in protected,-item[0],item[1])):
        if i not in protected and _crosses_retained(group, low, high, poly, retained):
            continue
        # Alpha fitting can disconnect flecks from an otherwise connected
        # raster island. Only exterior components compete on relative area.
        # Nested loops encode holes and foreground details inside those holes.
        if island_area_percent > 0:
            from skimage.measure import points_in_poly
            group_roots = roots.setdefault(group, [])
            pmin, pmax = poly.min(axis=0), poly.max(axis=0)
            nested = any(np.all(pmin >= rmin) and np.all(pmax <= rmax)
                         and points_in_poly(poly[::max(1,len(poly)//4)],boundary).all()
                         for _,rmin,rmax,boundary in group_roots)
            if not nested:
                if i not in protected and group_roots and area < group_roots[0][0]*island_area_percent/100 and not np.isclose(
                        area,group_roots[0][0]*island_area_percent/100,atol=1e-10,rtol=1e-12):
                    continue
                group_roots.append((area,pmin,pmax,poly))
        contours[i]['vertices'] = vertices
        accepted.add(i)
        retained.append((group,low,high,poly))
    outline['contours'] = [c for i,c in enumerate(contours) if i in accepted]
