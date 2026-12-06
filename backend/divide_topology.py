"""Build the two incidences of a Divide seam from one directed pixel walk."""
import base64
from uuid import uuid4

import numpy as np

from regions import _fit, pixel_loops
from smooth_outline import checked_synthesis, smooth_loop


_STEPS = ((1, 0), (0, 1), (-1, 0), (0, -1))
_DIRECTION = {step: i for i, step in enumerate(_STEPS)}
_OUTSIDE = ((0, -1), (0, 0), (-1, 0), (-1, -1))


def repair_seam_pinholes(labels, first, min_area, boxes=None):
    """Trace the cut through tiny enclosed alpha gaps that interrupt a shared seam."""
    if min_area <= 1:
        return
    from scipy.ndimage import binary_dilation, find_objects, label
    neighborhood = np.ones((3, 3), dtype=bool)
    voids, _ = label(labels == 0, structure=neighborhood)
    sizes = np.bincount(voids.ravel())
    height, width = labels.shape
    for index, box in enumerate(find_objects(voids), 1):
        if sizes[index] >= min_area:
            continue
        y, x = box
        if y.start == 0 or x.start == 0 or y.stop == height or x.stop == width:
            continue
        window = np.s_[y.start-1:y.stop+1, x.start-1:x.stop+1]
        gap = voids[window] == index
        owners = labels[window]
        border = np.unique(owners[binary_dilation(gap, structure=neighborhood) & ~gap])
        # A two-party seam has an unambiguous owner on each side of the mask.
        # Preserve exterior gaps, intentional larger holes, and multi-party contacts.
        if len(border) == 2 and border[0] == 1:
            fill = np.where(first[window][gap], 1, border[1])
            if boxes is not None:
                # Each owner is traced in its own tight crop. A repair must be
                # visible to both tracers or their incidences could disagree.
                ys, xs = np.nonzero(gap)
                ys += y.start-1
                xs += x.start-1
                covered = np.zeros(fill.shape, dtype=bool)
                for owner in border:
                    left, top, right, bottom = boxes[owner-1]
                    covered |= (fill == owner) & (xs >= left) & (xs < right) & (ys >= top) & (ys < bottom)
                if not covered.all():
                    continue
            owners[gap] = fill


def remove_corner_specks(labels, min_area):
    """Suppress sub-threshold squares that meet a larger cut only at a diagonal corner."""
    if min_area <= 1:
        return
    from scipy.ndimage import binary_dilation, find_objects
    from skimage.measure import label
    components = label(labels, connectivity=1, background=0)
    sizes = np.bincount(components.ravel())
    height, width = labels.shape
    for index, box in enumerate(find_objects(components), 1):
        if sizes[index] >= min_area:
            continue
        y,x = box
        if y.start == 0 or x.start == 0 or y.stop == height or x.stop == width:
            continue
        window = np.s_[y.start-1:y.stop+1, x.start-1:x.stop+1]
        local = components[window]
        island = local == index
        owners = labels[window]
        adjacent = np.unique(owners[binary_dilation(island) & ~island])
        if len(adjacent) != 1 or adjacent[0] == 0:
            continue
        owner = owners[island][0]
        corners = binary_dilation(island, structure=np.ones((3,3), dtype=bool)) & ~island
        if np.any((owners[corners] == owner) & (sizes[local[corners]] >= min_area)):
            owners[island] = adjacent[0]


def bridge_seam_fringes(labels):
    """Connect corner-touching antialias strips in the fitting grid only.

    Two matching saddles must bound a one-cell-wide strip, with the same
    named neighbor on its inner side and transparency on its outer side.
    A lone contact, a gap between named regions or a solid corner stays put.
    """
    bridges = {}
    for rotation in range(4):
        grid = np.rot90(labels, rotation)
        height, width = grid.shape
        # Work in rows of bounded size even on large native-resolution masks.
        corners = set()
        for start in range(0, height-1, 256):
            stop = min(height-1, start+256)
            nw, ne = grid[start:stop, :-1], grid[start:stop, 1:]
            sw, se = grid[start+1:stop+1, :-1], grid[start+1:stop+1, 1:]
            ys, xs = np.nonzero((nw == 0) & (ne != 0) & (ne == sw) & (se != 0) & (se != sw))
            corners.update((int(y)+start, int(x)) for y,x in zip(ys,xs))
        accepted = {}
        for y,x in corners:
            owner, peer = grid[y,x+1], grid[y+1,x+1]
            for length in range(1, 5):
                for dy,dx in ((1,length),(length,1)) if length > 1 else ((1,1),):
                    end = y-dy,x+dx
                    if end not in corners:
                        continue
                    ey,ex = end
                    strip = grid[ey+1:y+1,x+1:ex+1]
                    if grid[ey,ex+1] != owner or grid[ey+1,ex+1] != peer:
                        continue
                    outer = grid[y-1,x+1:ex+1] if dx >= dy else grid[ey+1:y+1,x]
                    inner = grid[y+1,x+1:ex+1] if dx >= dy else grid[ey+1:y+1,ex+1]
                    if not (np.all(strip == owner) and np.all(outer == 0) and np.all(inner == peer)):
                        continue
                    neighborhoods = [grid[max(0,cy-1):cy+2,max(0,cx-1):cx+2] for cy,cx in ((y,x),end)]
                    if all(np.all((n == 0) | (n == owner) | (n == peer)) for n in neighborhoods):
                        accepted[y,x] = accepted[end] = owner
        # Defer all writes so rotating the image cannot influence detection.
        if accepted:
            ys,xs = np.array(list(accepted)).T
            if rotation == 0: rows,cols = ys,xs
            elif rotation == 1: rows,cols = xs,labels.shape[1]-1-ys
            elif rotation == 2: rows,cols = labels.shape[0]-1-ys,labels.shape[1]-1-xs
            else: rows,cols = labels.shape[0]-1-xs,ys
            for point, owner in zip(zip(rows,cols),accepted.values()):
                if bridges.setdefault(point,owner) != owner:
                    bridges[point] = 0
    for point,owner in bridges.items():
        labels[point] = owner


def extend_named_mask(labels, boxes, registered, origin):
    """Keep authored mask geometry beyond a crop while retaining exact pixel ownership."""
    mask,(mx,my)=registered
    bounds=mask.getbbox()
    if bounds is None:
        return labels,boxes,origin
    h,w=labels.shape
    l,t,r,b=bounds
    l,r=l+mx,r+mx
    t,b=t+my,b+my
    if l>=0 and t>=0 and r<=w and b<=h:
        return labels,boxes,origin
    x0,y0=min(0,l),min(0,t)
    x1,y1=max(w,r),max(h,b)
    expanded=np.zeros((y1-y0,x1-x0),dtype=labels.dtype)
    expanded[t-y0:b-y0,l-x0:r-x0]=np.asarray(mask.crop(bounds))>=128
    expanded[-y0:h-y0,-x0:w-x0]=labels
    boxes=list(boxes)
    left,top,right,bottom=boxes[0]
    boxes[0]=(min(left,l),min(top,t),max(right,r),max(bottom,b))
    boxes=[(a-x0,c-y0,d-x0,e-y0) for a,c,d,e in boxes]
    return expanded,boxes,(origin[0]+x0,origin[1]+y0)


def _encode(points, origin, counts, closed, contacts):
    """Two bits per perimeter pixel keep the original fitting evidence on refit."""
    codes = bytearray((len(points)+3)//4)
    for i, ((x,y),(u,v)) in enumerate(zip(points, points[1:]+points[:1])):
        codes[i//4] |= _DIRECTION[u-x,v-y] << (2*(i%4))
    return dict(x=points[0][0]+origin[0], y=points[0][1]+origin[1],
                steps=base64.b64encode(codes).decode('ascii'), runs=counts,
                closed=closed, contacts=contacts)


def _decode(ring):
    data = base64.b64decode(ring['steps'], validate=True)
    total = sum(abs(n) for n in ring['runs'])
    if len(data) != (total+3)//4 or not total:
        raise ValueError('Invalid Divide contour evidence.')
    points = []
    x,y = ring['x'],ring['y']
    for i in range(total):
        points.append((x,y))
        dx,dy = _STEPS[(data[i//4] >> (2*(i%4))) & 3]
        x,y = x+dx,y+dy
    if (x,y) != points[0]:
        raise ValueError('The saved Divide contour is open.')
    return points


def validate_trace(trace):
    """Check compact project evidence without expanding its pixel perimeter."""
    if not isinstance(trace,dict) or type(trace.get('tolerance')) not in (int,float) or not .1<=trace['tolerance']<=8:
        raise ValueError('Invalid Divide fitting tolerance.')
    radius = trace.get('alphaMagnetPx',0)
    if type(radius) is not int or not 0 <= radius <= 64:
        raise ValueError('Invalid alpha magnet radius.')
    if radius:
        bounds=trace.get('alphaMagnetBounds')
        if (not isinstance(bounds,list) or len(bounds)!=4 or any(type(v) is not int for v in bounds)
                or bounds[2]<=bounds[0] or bounds[3]<=bounds[1]):
            raise ValueError('Invalid alpha magnet bounds.')
    rings=trace.get('rings')
    if not isinstance(rings,list) or not rings:
        raise ValueError('Missing Divide pixel walks.')
    for ring in rings:
        if not isinstance(ring,dict) or any(type(ring.get(k)) is not int or abs(ring[k])>300000 for k in ('x','y')):
            raise ValueError('Invalid Divide pixel origin.')
        runs=ring.get('runs')
        if not isinstance(runs,list) or not runs or any(type(n) is not int or not n for n in runs):
            raise ValueError('Invalid Divide pixel runs.')
        size=sum(abs(n) for n in runs)
        if (type(ring.get('closed')) is not bool or ring['closed'] and len(runs)!=1 or
                not isinstance(ring.get('steps'),str) or len(ring['steps'])!=4*(((size+3)//4+2)//3) or
                not isinstance(ring.get('contacts'),list) or any(type(i) is not int or not 0<=i<size for i in ring['contacts'])):
            raise ValueError('Invalid Divide contour evidence.')


def trace_owner(labels, box, owner, origin):
    x0,y0,x1,y1 = box
    inside = labels[y0:y1,x0:x1] == owner
    height,width = labels.shape
    def at(x,y):
        return labels[y,x] if 0 <= x < width and 0 <= y < height else 0
    rings = []
    for local,_ in pixel_loops(inside, inside):
        points = [(x+x0,y+y0) for x,y in local]
        neighbors, saddles, junctions = [],set(),set()
        for i, ((x,y),(u,v)) in enumerate(zip(points,points[1:]+points[:1])):
            dx,dy = _OUTSIDE[_DIRECTION[u-x,v-y]]
            neighbors.append(at(x+dx,y+dy))
            nw,ne,se,sw = (at(x-1,y-1),at(x,y-1),at(x,y),at(x-1,y))
            if len({nw,ne,se,sw})>2 or nw==se and ne==sw and nw!=ne:
                junctions.add(i)
            if (nw==owner)==(se==owner) and (ne==owner)==(sw==owner) and (nw==owner)!=(ne==owner):
                saddles.add(i)
        cuts = [i for i,n in enumerate(neighbors) if n!=neighbors[i-1] or
                i in junctions and (n or neighbors[i-1])]
        start = cuts[0] if cuts else 0
        order = cuts or [start]
        counts = [(b-a)*(-1 if neighbors[a] else 1)
                  for a,b in zip(order,order[1:]+[order[0]+len(points)])]
        rings.append(_encode(points[start:]+points[:start],origin,counts,not cuts,
                             sorted((i-start)%len(points) for i in saddles)))
    return rings


def _fit_walk(points, closed, tolerance, contacts):
    p = np.asarray(points, dtype=float)
    steps = np.diff(np.vstack((p,p[0])) if closed else p,axis=0)
    if closed:
        bends = np.flatnonzero(np.any(steps != np.roll(steps,1,axis=0),axis=1))
    else:
        bends = np.r_[0, 1+np.flatnonzero(np.any(steps[1:] != steps[:-1],axis=1)), len(p)-1]
    if not closed and 5 <= len(bends) and len(p) < 48:
        # Repeated monotone steps inside one pixel of their chord are a
        # sampled diagonal. Fit them together, even on a short shared run.
        delta = p[-1]-p[0]
        if np.all(steps * delta >= 0) and np.all(delta != 0):
            normal = np.array([-delta[1],delta[0]]) / np.linalg.norm(delta)
            if np.max(np.abs((p-p[0]) @ normal)) <= 1:
                return _fit(points,tolerance,compact=True)
    if len(bends)<=8:
        knots = p[bends]
        ends = np.roll(knots,-1,axis=0) if closed else knots[1:]
        return [(a,a+(b-a)/3,b-(b-a)/3,b) for a,b in zip(knots,ends)]
    if closed:
        return checked_synthesis(points,tolerance,contacts)
    if len(points)<48:
        return _fit(points,tolerance,compact=True)
    return smooth_loop(points,tolerance,closed=False)


def _canonical(points, closed):
    if not closed:
        reverse = points[-1]<points[0] or points[-1]==points[0] and points[-2]<points[1]
        return tuple(reversed(points)) if reverse else tuple(points),reverse
    def rotate(path):
        lowest = min(path)
        return min(tuple(path[i:]+path[:i]) for i,p in enumerate(path) if p==lowest)
    forward, backward = rotate(points),rotate(points[::-1])
    return min(forward,backward),backward<forward


class DivideFitter:
    def __init__(self, seam_tolerance):
        self.seam_tolerance = seam_tolerance
        self.shared = {}
        self.junctions = {}
        self.uses = {}

    def validate_pairs(self):
        if any(uses != [1,1] for uses in self.uses.values()):
            raise ValueError('The two owners of a Divide boundary do not traverse the same pixel path.')

    def _segments(self, points, closed, shared, tolerance, contacts):
        if not shared:
            return [(c,None,False) for c in _fit_walk(points,closed,tolerance,contacts)]
        key,reverse = _canonical(points,closed)
        if key not in self.shared:
            # Saddles are endpoints of shared runs, never interior contacts.
            curves = _fit_walk(key,closed,self.seam_tolerance,[])
            self.shared[key] = [(c,'divide-'+uuid4().hex) for c in curves]
            self.uses[key] = [0,0]
        self.uses[key][int(reverse)] += 1
        curves = self.shared[key]
        return ([(c[::-1],sid,True) for c,sid in reversed(curves)] if reverse else
                [(c,sid,False) for c,sid in curves])

    def contours(self, rings, origin, tolerance):
        result = []
        for index,ring in enumerate(rings):
            points = _decode(ring)
            path = points+[points[0]]
            cursor, spans = 0,[]
            for length in ring['runs']:
                end = cursor+abs(length)
                run = points if ring['closed'] else path[cursor:end+1]
                spans.extend(self._segments(run,ring['closed'],length<0,tolerance,ring['contacts']))
                cursor = end
            vertices = []
            for i,(curve,seam,reverse) in enumerate(spans):
                previous, incoming_seam, _ = spans[i-1]
                p, outgoing, incoming = curve[0]-origin, curve[1]-origin, previous[2]-origin
                v = dict(id=uuid4().hex,x=float(p[0]),y=float(p[1]),outX=float(outgoing[0]),
                         outY=float(outgoing[1]),inX=float(incoming[0]),inY=float(incoming[1]),
                         edgeKind='cut' if seam else 'alpha')
                if seam:
                    v.update(seamId=seam,seamReverse=reverse)
                if seam or incoming_seam:
                    point = tuple(curve[0])
                    if point not in self.junctions:
                        self.junctions[point]='contact-'+uuid4().hex
                    v['junctionId']=self.junctions[point]
                vertices.append(v)
            result.append(dict(vertices=vertices,divideRing=index))
        return result
