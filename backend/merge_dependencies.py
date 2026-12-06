"""Persist merge inputs by layer ID and reconcile edits by anchor ID in document space."""
from copy import deepcopy
from math import isfinite


COORDS = ('x', 'y', 'inX', 'inY', 'outX', 'outY')


def validate(layers):
    seen, active = set(), set()
    def visit(key):
        if key in seen:
            return
        if key in active:
            raise ValueError('Circular layer pixel dependency.')
        active.add(key)
        layer = layers[key]
        if layer.get('reconstructionSource') is not None:
            from reconstruction import resolve_effect
            owner, _, _ = resolve_effect(layers, layer['reconstructionSource'])
            if layer.get('vectorParentId') or not layer.get('vectorSource') or layer.get('mergeInputs'):
                raise ValueError('An extracted layer must use its reconstruction as its sole pixel source.')
            visit(owner['id'])
        inputs = layer.get('mergeInputs')
        if inputs is not None:
            if not isinstance(inputs,dict) or len(inputs)<2 or not layer.get('vectorSource'):
                raise ValueError('Invalid merge inputs.')
            for source, state in inputs.items():
                if (source not in layers or not layers[source].get('isLatent') or
                        layers[source].get('vectorParentId') != layer.get('vectorParentId') or
                        not isinstance(state,dict) or not isinstance(state.get('groups'),dict) or
                        any(type(g) is not int or g<0 for g in state['groups'].values()) or
                        not isinstance(state.get('contours'),list)):
                    raise ValueError('Invalid merge source or contour groups.')
                for c in state['contours']:
                    if (not isinstance(c,dict) or str(c.get('group')) not in state['groups'] or
                            not isinstance(c.get('points'),list) or any(not isinstance(p,list) or len(p)!=7 or
                            not isinstance(p[0],str) or any(type(n) not in (int,float) or not isfinite(n)
                            for n in p[1:]) for p in c['points'])):
                        raise ValueError('Invalid merge anchor baseline.')
                visit(source)
        if layer.get('vectorParentId') in layers:
            visit(layer['vectorParentId'])
        active.remove(key)
        seen.add(key)
    if any(l.get('mergeInputs') is not None or l.get('reconstructionSource') is not None for l in layers.values()):
        for key in layers:
            visit(key)


def snapshot(layer, field='layerOutline'):
    result = []
    for contour in layer[field]['contours']:
        points = []
        for v in contour['vertices']:
            points.append([v['id']] + [round(v[key] + layer['left' if i % 2 == 0 else 'top'], 8)
                                       for i, key in enumerate(COORDS)])
        result.append(dict(group=contour.get('fillGroup', 0), points=points))
    return result


def ids(contour):
    return {p[0] for p in contour['points']}


def attach(target, sources, legacy=False):
    # Each source fill group was assigned its own group in the merged reference.
    field = 'vectorOwnershipReference' if legacy else 'layerOutline'
    reference = {p[0]: c['group'] for c in snapshot(target, field) for p in c['points']}
    inputs = {}
    for source in sources:
        original = snapshot(source, field)
        groups = {str(c['group']): reference[c['points'][0][0]] for c in original if c['points']}
        inputs[source['id']] = dict(groups=groups, contours=original)
    target['mergeInputs'] = inputs


def recover(layers):
    candidates = [s for s in layers if s.get('divideTrace') and s.get('vectorOwnershipReference')]
    keys = {s['id']: {v['id'] for c in s['vectorOwnershipReference']['contours'] for v in c['vertices']}
            for s in candidates}
    for target in candidates:
        if target.get('mergeInputs'):
            continue
        wanted = keys[target['id']]
        parts = [s for s in candidates if s.get('isLatent') and
                 s.get('vectorParentId') == target.get('vectorParentId') and
                 keys[s['id']] and keys[s['id']] < wanted]
        if len(parts) >= 2 and sum(len(keys[s['id']]) for s in parts) == len(wanted) and (
                set.union(*(keys[s['id']] for s in parts)) == wanted):
            attach(target, parts, legacy=True)


def reconcile(target, source, state):
    current = snapshot(source)
    old = state['contours']
    if current == old:
        return False
    outlines = target['layerOutline']['contours']
    remaining = list(range(len(current)))
    groups = state['groups']
    def local(point):
        return {key: value - target['left' if i % 2 == 0 else 'top']
                for i, (key, value) in enumerate(zip(COORDS, point[1:]))}

    for before in old:
        prior = {p[0]: p for p in before['points']}
        group = groups.get(str(before['group']))
        matches = [(len(ids(current[i]) & prior.keys()), i) for i in remaining]
        score, index = max(matches, default=(0, None))
        after = current[index] if score else None
        if after is not None:
            remaining.remove(index)
        if after == before:
            continue
        candidates = [(len({v['id'] for v in c['vertices']} & prior.keys()), i)
                      for i, c in enumerate(outlines) if c.get('fillGroup', 0) == group]
        score, ci = max(candidates, default=(0, None))
        if not score:
            continue  # This contour was independently removed from the merge.
        if after is None:
            outlines.pop(ci)
            continue
        loop = outlines[ci]
        pts = after['points']
        new_ids = ids(after)
        vertices = [v for v in loop['vertices'] if v['id'] not in prior or v['id'] in new_ids]
        by_id = {v['id']: v for v in vertices}
        for i, p in enumerate(pts):
            key = p[0]
            if key in prior:
                if key in by_id:
                    changed = local(p)
                    for j, coord in enumerate(COORDS, 1):
                        if p[j] != prior[key][j]:
                            by_id[key][coord] = changed[coord]
            else:
                v = dict(id=key, edgeKind=source['layerOutline']['contours'][index]['vertices'][i]['edgeKind'], **local(p))
                # Insert into source order while retaining independently added target anchors.
                predecessor = next((pts[(i-j) % len(pts)][0] for j in range(1,len(pts))
                                    if pts[(i-j) % len(pts)][0] in by_id), None)
                at = vertices.index(by_id[predecessor])+1 if predecessor else len(vertices)
                vertices.insert(at,v); by_id[key]=v
        if len(vertices)>=2:
            loop['vertices'] = vertices
        else:
            outlines.pop(ci)
    for i in remaining:
        shape = deepcopy(source['layerOutline']['contours'][i])
        group = str(current[i]['group'])
        if group not in groups:
            groups[group] = 1 + max((g for member in target['mergeInputs'].values()
                                     for g in member['groups'].values()), default=-1)
        shape['fillGroup'] = groups[group]
        for v,p in zip(shape['vertices'],current[i]['points']):
            v.update(local(p))
            for tag in ('junctionId','seamId','seamReverse','weldId'):
                v.pop(tag,None)
        outlines.append(shape)
    state['contours'] = current
    target['layerOutline'].update(edited=True,transferredSpans=[])
    return True
