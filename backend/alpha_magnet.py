"""Match a registered mask to the editable alpha cubics of its source layer."""
from uuid import uuid4

import numpy as np
from PIL import Image
from scipy import ndimage
from scipy.spatial import cKDTree

from regions import rasterize_coverage, trace_region


def cubic(a, b):
    return np.array([[a['x'],a['y']], [a['outX'],a['outY']],
                     [b['inX'],b['inY']], [b['x'],b['y']]],dtype=float)


def evaluate(c, t):
    t = np.asarray(t)[..., None]
    u = 1-t
    return u**3*c[0] + 3*u*u*t*c[1] + 3*u*t*t*c[2] + t**3*c[3]


def derivative(c,t):
    t = np.asarray(t)[..., None]
    return 3*((1-t)**2*(c[1]-c[0]) + 2*t*(1-t)*(c[2]-c[1]) + t*t*(c[3]-c[2]))


def portion(c, a, b):
    start,end = evaluate(c,a),evaluate(c,b)
    return np.array([start,start+(b-a)*derivative(c,a)/3,end-(b-a)*derivative(c,b)/3,end])


class AlphaMagnet:
    def __init__(self, alpha_outline, radius):
        self.radius = radius
        self.rings = []
        locations, addresses = [], []
        for ring in alpha_outline['contours']:
            vertices = ring['vertices']
            curves = []
            for i,a in enumerate(vertices):
                c = cubic(a,vertices[(i+1)%len(vertices)])
                if a.get('edgeKind','alpha') != 'alpha' or a.get('seamId'):
                    curves.append(None)
                    continue
                curves.append(c)
                length = np.linalg.norm(np.diff(c,axis=0),axis=1).sum()
                ts = np.linspace(0,1,max(2,int(np.ceil(length))+1))
                locations.extend(evaluate(c,ts))
                addresses.extend((len(self.rings),i,t) for t in ts)
            self.rings.append(curves)
        self.tree = cKDTree(locations) if locations else None
        self.addresses = np.asarray(addresses)

    def match(self, c, support):
        if self.tree is None:
            return None
        length = np.linalg.norm(np.diff(c,axis=0),axis=1).sum()
        if length < 2:
            return None
        ts = np.linspace(0,1,max(5,int(np.ceil(length/4))+1))
        points = evaluate(c,ts)
        distances, indices = self.tree.query(points)
        if distances.max() > self.radius+1:
            return None
        address = self.addresses[indices]
        if np.any(address[:,0] != address[0,0]):
            return None
        ring = self.rings[int(address[0,0])]
        ref=np.empty_like(points)
        for i in np.unique(address[:,1]).astype(int):
            use=address[:,1]==i
            u=address[use,2]
            for _ in range(3):
                p=evaluate(ring[i],u)
                tangent=derivative(ring[i],u)
                u=np.clip(u+((points[use]-p)*tangent).sum(axis=1)/np.maximum((tangent*tangent).sum(axis=1),1e-12),0,1)
            address[use,2]=u
            ref[use]=evaluate(ring[i],u)
        distances=np.linalg.norm(ref-points,axis=1)
        if distances.max()>self.radius+1e-6:
            return None
        positions = address[:,1]+address[:,2]
        travel = (np.diff(positions)+len(ring)/2)%len(ring)-len(ring)/2
        if travel.min() < -.025 or travel.sum() < .001:
            return None
        # Verify the same direction along the full curve. Nearby perpendicular
        # cuts, the opposite side of a ribbon and unrelated tips stay independent.
        a,b = np.diff(points,axis=0),np.diff(ref,axis=0)
        norm = np.linalg.norm(a,axis=1)*np.linalg.norm(b,axis=1)
        if np.any((a*b).sum(axis=1)[norm>.1] < .80*norm[norm>.1]):
            return None
        # Never connect two painted islands across transparent space.
        for f in (.2,.4,.6,.8):
            xy = np.floor(points+(ref-points)*f).astype(int)
            x,y = xy.T
            valid=(x>=0)&(x<support.shape[1])&(y>=0)&(y<support.shape[0])
            if np.any(~valid | ((distances>3)&~support[y.clip(0,support.shape[0]-1),x.clip(0,support.shape[1]-1)])):
                return None
        start = positions[0]
        end = start+travel.sum()
        # Prefer actual source anchors where both endpoints still delimit a span.
        def anchor(pos, point):
            i = int(np.floor(pos))
            choices = [(np.linalg.norm(ring[j%len(ring)][0]-point),j)
                       for j in (i,i+1) if ring[j%len(ring)] is not None]
            dist,j = min(choices,default=(np.inf,i))
            return float(j) if dist <= self.radius else pos
        s,e = anchor(start,points[0]),anchor(end,points[-1])
        if e-s > .001:
            start,end = s,e
        result=[]
        for i in range(int(np.floor(start)),int(np.ceil(end))):
            ref_curve=ring[i%len(ring)]
            if ref_curve is None:
                return None
            a,b=max(0,start-i),min(1,end-i)
            if b-a>1e-8:
                result.append(portion(ref_curve,a,b))
        return result or None

    def align(self, shape, offset, support, bounds=None):
        """Return aligned contours in their original coordinate frame."""
        offset=np.asarray(offset)
        changed=0
        contours=[]
        for ring in shape['contours']:
            vs=ring['vertices'];n=len(vs)
            spans=[];matched=[]
            for i,v in enumerate(vs):
                following=vs[(i+1)%n]
                c=cubic(v,following)+offset
                protected=any(p.get('junctionId') or p.get('seamId') for p in (v,following))
                if bounds is not None:
                    protected |= (c[:,0].max()<bounds[0] or c[:,1].max()<bounds[1] or
                                  c[:,0].min()>bounds[2] or c[:,1].min()>bounds[3])
                replacement=None if protected or v.get('edgeKind')=='cut' else self.match(c,support)
                spans.append(replacement or [c]);matched.append(bool(replacement))
            if not any(matched):
                contours.append(ring)
                continue
            changed+=sum(matched)
            nodes=[];curves=[]
            joins=[spans[i][0][0] if matched[i] or not matched[i-1] else spans[i-1][-1][3]
                   for i in range(n)]
            for i,segments in enumerate(spans):
                start,end=joins[i],joins[(i+1)%n]
                segments[0]=segments[0].copy()
                segments[-1]=segments[-1].copy()
                segments[0][:2]+=start-segments[0][0]
                segments[-1][2:]+=end-segments[-1][3]
                nodes.extend([dict(vs[i])]+[dict(id=uuid4().hex,edgeKind='alpha') for _ in segments[1:]])
                curves.extend(segments)
            for i,node in enumerate(nodes):
                p,out=curves[i][:2]-offset
                inc=curves[i-1][2]-offset
                node.update(x=float(p[0]),y=float(p[1]),outX=float(out[0]),outY=float(out[1]),inX=float(inc[0]),inY=float(inc[1]))
            contours.append(dict(ring,vertices=nodes))
        return dict(shape,contours=contours),changed

    def expand(self, selection, alpha, tolerance):
        box=selection.getbbox()
        if not box:
            return selection
        pad=self.radius+3
        w,h=selection.size
        l,t=max(0,box[0]-pad),max(0,box[1]-pad)
        r,b=min(w,box[2]+pad),min(h,box[3]+pad)
        tile=(l,t,r,b)
        original=np.asarray(selection.crop(tile))>=128
        if not original.any():
            return selection
        curves=trace_region(original,original,'selection',is_alpha=True,compact=True,synthesize=True,tolerance=tolerance)
        snapped,count=self.align(curves,(l,t),alpha)
        if not count:
            return selection
        size=(r-l,b-t)
        before=np.asarray(rasterize_coverage(curves,size))>=128
        after=np.asarray(rasterize_coverage(snapped,size))>=128
        native=alpha[t:b,l:r]
        # Only transfer newly enclosed paint; the original matte is immutable.
        # Include the subpixel source fringe beside matched spans. Never flood
        # a neighboring island or turn an interior hole into an opaque fill.
        growth=after & ~before
        fringe=ndimage.binary_dilation(growth,iterations=2)&~ndimage.binary_erosion(native,iterations=2,border_value=1)
        allowed=native & ~original & (growth|fringe)
        allowed &= ndimage.distance_transform_edt(~original)<=self.radius
        grown=ndimage.binary_propagation(original & native,mask=allowed | (original & native))
        out=selection.copy()
        out.paste(Image.fromarray(original|grown).convert('L'),(l,t))
        return out

    def fit_piece(self, piece, source, support, box):
        bounds=np.asarray(box)+[-self.radius,-self.radius,self.radius,self.radius]
        origin=np.asarray([source['left'],source['top']])
        delta=np.asarray([piece['left'],piece['top']])-origin
        outline=piece['layerOutline']
        outline['contours']=self.align(outline,delta,support,bounds)[0]['contours']
        piece['divideTrace'].update(alphaMagnetPx=self.radius,alphaMagnetBounds=(bounds+np.tile(origin,2)).tolist())
