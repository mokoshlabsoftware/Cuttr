"""Reconcile independently fitted contours along a common Divide boundary."""
import copy
from collections import defaultdict
from math import dist
from uuid import uuid4

from scipy.spatial import cKDTree
from workspace_edges import canvas_point, move_anchor, set_point


def _key(p):
    return tuple(round(n, 8) for n in p)


def _controls(layer, a, b):
    return (canvas_point(layer,a), canvas_point(layer,a,'outX','outY'),
            canvas_point(layer,b,'inX','inY'), canvas_point(layer,b))


def _pixel_edges(layer):
    # Ownership is traced on pixel-cell edges. Use unit segments so a long
    # straight run matches a peer that subdivided that run differently.
    result=set()
    for contour in layer['vectorOwnership']['contours']:
        points=[canvas_point(layer,v) for v in contour['vertices']]
        for (x,y),(u,v) in zip(points,points[1:]+points[:1]):
            if y==v and x!=u:
                direction=1 if u>x else -1
                result.update((i+.5,y,direction) for i in range(int(min(x,u)),int(max(x,u))))
            elif x==u and y!=v:
                direction=2 if v>y else -2
                result.update((x,i+.5,direction) for i in range(int(min(y,v)),int(max(y,v))))
    return result


def _along(controls,t):
    weights=((1-t)**3,3*t*(1-t)**2,3*t*t*(1-t),t**3)
    return tuple(sum(w*p[k] for w,p in zip(weights,controls)) for k in (0,1))


def _compatible(first, second, limit):
    if max(dist(p,q) for p,q in zip(first,second))<=limit:
        return True
    # A hand-drawn straight span may put its handles at the endpoints while
    # the fitter puts them at thirds. Both describe the same line segment.
    def straight(points):
        a,*handles,b=points
        dx,dy=b[0]-a[0],b[1]-a[1]
        length=dx*dx+dy*dy
        if not length:
            return False
        for x,y in handles:
            t=((x-a[0])*dx+(y-a[1])*dy)/length
            if not 0<=t<=1 or dist((x,y),(a[0]+t*dx,a[1]+t*dy))>.1:
                return False
        return True
    return (dist(first[0],second[0])<=limit and dist(first[-1],second[-1])<=limit
            and straight(first) and straight(second))


def reconcile_divide_seams(pieces, tolerance):
    """Use exact matching bookends, reverse traversal and original pixel evidence.

    Only called for new cuts or explicitly repairing an unedited cut. A nearby
    tip across transparent space is insufficient to identify a shared edge.
    """
    limit = max(2., min(8., 2*tolerance+3))
    changed = set()
    raw = {}
    def evidence(layer):
        if layer['id'] not in raw:
            raw[layer['id']] = _pixel_edges(layer)
        return raw[layer['id']]

    for k, first in enumerate(pieces):
        for second in pieces[k+1:]:
            shared_tree = None
            locations=defaultdict(list)
            for index,contour in enumerate(second['layerOutline']['contours']):
                for j,v in enumerate(contour['vertices']):
                    locations[_key(canvas_point(second,v))].append((index,j))
            for ac in first['layerOutline']['contours']:
                av = ac['vertices']
                by_loop=defaultdict(list)
                for i,v in enumerate(av):
                    hits=locations.get(_key(canvas_point(first,v)),())
                    if len(hits)==1:
                        index,j=hits[0]
                        by_loop[index].append((i,j))
                for index,matches in by_loop.items():
                    bv=second['layerOutline']['contours'][index]['vertices']
                    if len(matches)<2:
                        continue
                    for (i,j),(stop,end) in zip(matches,matches[1:]+matches[:1]):
                        count=(stop-i)%len(av)
                        if not count or count!=(j-end)%len(bv):
                            continue
                        pairs=[(av[(i+n)%len(av)],bv[(j-n)%len(bv)]) for n in range(count+1)]
                        if any(a.get('junctionId') and b.get('junctionId') and a['junctionId']!=b['junctionId']
                               for a,b in pairs):
                            continue
                        spans=[(a,b,c,d) for (a,d),(b,c) in zip(pairs,pairs[1:])]
                        if any(a.get('seamId') or c.get('seamId') or
                               not _compatible(_controls(first,a,b),_controls(second,c,d)[::-1],limit)
                               for a,b,c,d in spans):
                            continue
                        if shared_tree is None:
                            other=evidence(second)
                            common=[(x,y) for x,y,d in evidence(first) if (x,y,-d) in other]
                            if not common:
                                shared_tree=False
                            else:
                                shared_tree=cKDTree(common)
                        witnesses=[_along(_controls(first,a,b),t) for a,b,_,_ in spans for t in (0,.25,.5,.75,1)]
                        if shared_tree is False or max(shared_tree.query(witnesses)[0])>limit+1:
                            continue
                        for a,b in pairs:
                            a['junctionId']=b['junctionId']=a.get('junctionId') or b.get('junctionId') or 'contact-'+uuid4().hex
                            move_anchor(second,b,canvas_point(first,a))
                        for a,b,c,d in spans:
                            a['seamId']=c['seamId']='divide-'+uuid4().hex
                            a['seamReverse'],c['seamReverse']=False,True
                            set_point(second,c,canvas_point(first,b,'inX','inY'),'outX','outY')
                            set_point(second,d,canvas_point(first,a,'outX','outY'),'inX','inY')
                        changed.update((first['id'],second['id']))
    for layer in pieces:
        if layer['id'] in changed:
            layer['vectorOwnershipReference']=copy.deepcopy(layer['layerOutline'])
    return changed


def retain_divide_seams(outline, reference, fitted):
    """Keep shared runs intact while refitting the free part of an outline."""
    if any(c.get('divideRing') is not None for c in reference['contours']):
        original={c['divideRing']:c for c in reference['contours'] if c.get('divideRing') is not None}
        live={c['divideRing']:c for c in outline['contours'] if c.get('divideRing') is not None}
        result,baseline=[],[]
        changed=False
        for candidate in fitted['contours']:
            ring=candidate['divideRing']
            if ring not in original or ring not in live:
                # A deleted loop remains an edit against its original pixel ownership.
                if ring in original:
                    baseline.append(copy.deepcopy(original[ring]))
                    changed=True
                else:
                    result.append(candidate)
                    baseline.append(copy.deepcopy(candidate))
                continue
            fit=dict(contours=[candidate])
            try:
                old=_graft_runs(dict(contours=[live[ring]]),dict(contours=[original[ring]]),fit)
            except ValueError:
                # Dissolving a terminal junction can extend the seam to an anchor
                # outside the original pixel run. Keep that hand-edited ring and
                # its ownership baseline; the other rings can still be refitted.
                fit=dict(contours=[copy.deepcopy(live[ring])])
                old=dict(contours=[copy.deepcopy(original[ring])])
            result.extend(fit['contours'])
            baseline.extend(copy.deepcopy((old or fit)['contours']))
            changed |= old is not None
        fitted['contours']=result
        return dict(contours=baseline) if changed else None
    return _graft_runs(outline,reference,fitted)


def _graft_runs(outline, reference, fitted):
    original_runs={}
    for c in reference['contours']:
        for i,v in enumerate(c['vertices']):
            original_runs[v['id']]=(c['vertices'],i)
    reference_fit=None
    runs=[]
    for contour in outline['contours']:
        vs=contour['vertices']
        shared=[(v.get('seamId') or '').startswith('divide-') for v in vs]
        if not any(shared):
            continue
        if all(shared):
            runs.append((vs,True))
            continue
        for i,on in enumerate(shared):
            if on and not shared[i-1]:
                run=[vs[i]]
                while shared[i]:
                    i=(i+1)%len(vs)
                    run.append(vs[i])
                runs.append((run,False))
    def graft(target,run,first,last,closed):
        found=[]
        for c in target['contours']:
            vs=c['vertices']
            starts=[i for i,v in enumerate(vs) if _key((v['x'],v['y']))==first]
            ends=[i for i,v in enumerate(vs) if _key((v['x'],v['y']))==last]
            if len(starts)==1 and (closed or len(ends)==1 and starts!=ends):
                found.append((c,starts[0],ends[0] if ends else 0))
        if len(found)!=1:
            raise ValueError('This fit would detach a shared boundary. Choose a different curve sensitivity.')
        c,start,end=found[0]
        if closed:
            c['vertices']=copy.deepcopy(run)
            return
        vs=c['vertices']
        rotated=vs[start:]+vs[:start]
        last_index=(end-start)%len(vs)
        keep=copy.deepcopy(run)
        for vertex,fitted_vertex,hx,hy in ((keep[0],rotated[0],'inX','inY'),
                                            (keep[-1],rotated[last_index],'outX','outY')):
            vertex[hx]=vertex['x']+fitted_vertex[hx]-fitted_vertex['x']
            vertex[hy]=vertex['y']+fitted_vertex[hy]-fitted_vertex['y']
        c['vertices']=keep+rotated[last_index+1:]

    # Pixels are reconstructed as the difference between live curves and
    # their ownership reference. Graft both versions so refitting a free
    # boundary cannot undo a shared edit on just one side.
    for run,closed in runs:
        first=original_runs.get(run[0]['id'])
        last=original_runs.get(run[-1]['id'])
        if first is None or last is None or first[0] is not last[0]:
            raise ValueError('This fit cannot identify the original endpoints of the shared boundary.')
        vs,start=first
        rotated=vs[start:]+vs[:start]
        old=rotated if closed else rotated[:(last[1]-start)%len(vs)+1]
        p=_key((old[0]['x'],old[0]['y']))
        q=_key((old[-1]['x'],old[-1]['y']))
        if reference_fit is None and (len(run)!=len(old) or
                any(abs(v[k]-w[k])>1e-8 for v,w in zip(run,old) for k in ('x','y','inX','inY','outX','outY'))):
            reference_fit=copy.deepcopy(fitted)
        if reference_fit is not None:
            graft(reference_fit,old,p,q,closed)
        graft(fitted,run,p,q,closed)
    return reference_fit
