"""Shared anchors and cubic edges between independently cropped layer outlines."""
from collections import defaultdict
from math import dist, hypot
import uuid


def is_contact_junction(vertex):
    return (vertex.get('junctionId') or '').startswith('contact-')


def register_divide_contacts(layers, parent_id=None):
    """Keep coincident Division anchors together across different crop origins."""
    latent = {layer['id'] for layer in layers if layer.get('isLatent')}
    contacts = defaultdict(list)
    for layer in layers:
        parent = layer.get('vectorParentId')
        if (layer.get('divideTrace') or parent not in latent or parent_id is not None and parent != parent_id or
                not layer.get('vectorOwnershipReference') or not layer.get('vectorOwnership') or
                layer.get('isLatent') or layer.get('isInitialImage')):
            continue
        for vertex, _ in edges(layer):
            x, y = canvas_point(layer, vertex)
            contacts[parent, round(x, 8), round(y, 8)].append((layer['id'], vertex))

    for members in contacts.values():
        if len({owner for owner, _ in members}) < 2:
            continue
        junctions = {v['junctionId'] for _, v in members if v.get('junctionId')}
        if len(junctions) > 1:
            continue
        junction = next(iter(junctions)) if junctions else 'contact-' + uuid.uuid4().hex
        for _, vertex in members:
            vertex['junctionId'] = junction


def edges(layer):
    outline = layer.get('layerOutline')
    if outline:
        for contour in outline['contours']:
            vertices = contour['vertices']
            for index, start in enumerate(vertices):
                yield start, vertices[(index + 1) % len(vertices)]


def canvas_point(layer, vertex, x='x', y='y'):
    return layer['left'] + vertex[x], layer['top'] + vertex[y]


def set_point(layer, vertex, point, x='x', y='y'):
    vertex[x], vertex[y] = point[0] - layer['left'], point[1] - layer['top']


def move_anchor(layer, vertex, point):
    x, y = canvas_point(layer, vertex)
    if (x, y) == point:
        return False
    dx, dy = point[0] - x, point[1] - y
    set_point(layer, vertex, point)
    for x_key, y_key in (('inX', 'inY'), ('outX', 'outY')):
        vertex[x_key] += dx
        vertex[y_key] += dy
    return True


def cubic(layer, start, end):
    points = (canvas_point(layer, start), canvas_point(layer, start, 'outX', 'outY'),
              canvas_point(layer, end, 'inX', 'inY'), canvas_point(layer, end))
    return points[::-1] if start.get('seamReverse') else points


def restore_stitched_guides(layers):
    """Recover legacy edge identity and reconcile saved tangents, one handle at a time."""
    latent = {layer['id'] for layer in layers if layer.get('isLatent')}
    candidates, explicit = defaultdict(list), defaultdict(list)
    references = {}
    for layer in layers:
        parent = layer.get('vectorParentId')
        legacy = (parent in latent and layer.get('vectorOwnership') and layer.get('vectorOwnershipReference')
                  and not layer.get('divideTrace') and not layer.get('contactSeamsMigrated'))
        if legacy:
            layer['contactSeamsMigrated'] = True
        for a,b in edges(layer):
            entry = (layer,a,b)
            if a.get('seamId'):
                explicit[a['seamId']].append(entry)
            elif legacy and is_contact_junction(a) and is_contact_junction(b) and a['junctionId']!=b['junctionId']:
                candidates[parent,tuple(sorted((a['junctionId'],b['junctionId'])))].append(entry)

    def reference(layer,a,b):
        if layer['id'] not in references:
            references[layer['id']] = {(v['id'],w['id']):(v,w) for v,w in edges(
                dict(layer,layerOutline=layer.get('vectorOwnershipReference')))}
        return references[layer['id']].get((a['id'],b['id']))

    for pair in candidates.values():
        if len(pair)!=2:
            continue
        (left,a,b),(right,c,d)=pair
        if (left is right or a['junctionId']!=d['junctionId'] or b['junctionId']!=c['junctionId']):
            continue
        first,second=reference(left,a,b),reference(right,c,d)
        if not first or not second:
            continue
        def original_controls(layer,p,q):
            return (canvas_point(layer,p),canvas_point(layer,p,'outX','outY'),
                    canvas_point(layer,q,'inX','inY'),canvas_point(layer,q))
        if any(dist(p,q)>1e-7 for p,q in zip(original_controls(left,*first),original_controls(right,*second)[::-1])):
            continue  # Two different arcs can join the same pair of junctions.
        if any(dist(canvas_point(left,v),canvas_point(right,w))>1e-7 for v,w in ((a,d),(b,c))):
            continue
        identity=':'.join(sorted((left['id']+'/'+a['id'],right['id']+'/'+c['id'])))
        seam='divide-'+uuid.uuid5(uuid.NAMESPACE_URL,'cuttr:legacy-edge:'+identity).hex
        a['seamId']=c['seamId']=seam
        a['seamReverse'],c['seamReverse']=False,True
        explicit[seam]=pair

    changed=set()
    for incidences in explicit.values():
        if len(incidences)<2:
            continue
        # Compare handle vectors relative to the anchor. Moving an anchor
        # translates its handles and does not constitute a tangent edit.
        for end in (0,1):
            controls=[]
            for layer,a,b in incidences:
                outgoing = end==int(bool(a.get('seamReverse')))
                v,x,y=(a,'outX','outY') if outgoing else (b,'inX','inY')
                controls.append((layer,a,b,v,x,y,canvas_point(layer,v,x,y)))
            if all(dist(row[-1],controls[0][-1])<1e-8 for row in controls):
                continue
            def edit_score(row):
                layer,a,b,v,x,y,_=row
                saved=reference(layer,a,b)
                if saved is None:
                    return (0.,layer['id'])
                old=saved[0] if v is a else saved[1]
                return (dist((v[x]-v['x'],v[y]-v['y']),(old[x]-old['x'],old[y]-old['y'])),layer['id'])
            point=max(controls,key=edit_score)[-1]
            for layer,_,_,v,x,y,old_point in controls:
                if dist(old_point,point)>1e-8:
                    set_point(layer,v,point,x,y)
                    layer['layerOutline'].update(edited=True,transferredSpans=[])
                    changed.add(layer['id'])
    return changed


def synchronize_outline_edges(doc, active):
    authored = list(edges(active))
    seams = {a['seamId']: cubic(active, a, b) for a, b in authored if a.get('seamId')}
    nodes = {a['junctionId']: canvas_point(active, a) for a, _ in authored if a.get('junctionId')}
    changed = {active['id']}
    if not seams and not nodes:
        return changed
    for layer in doc['layers']:
        if layer is active:
            continue
        touched = False
        for a, b in edges(layer):
            if a.get('junctionId') in nodes:
                touched |= move_anchor(layer, a, nodes[a['junctionId']])
            if a.get('seamId') in seams:
                canonical = seams[a['seamId']]
                if cubic(layer, a, b) == canonical:
                    continue
                p0, p1, p2, p3 = canonical[::-1] if a.get('seamReverse') else canonical
                move_anchor(layer, a, p0)
                move_anchor(layer, b, p3)
                set_point(layer, a, p1, 'outX', 'outY')
                set_point(layer, b, p2, 'inX', 'inY')
                touched = True
        if touched:
            layer['layerOutline']['edited'] = True
            layer['layerOutline']['transferredSpans'] = []
            changed.add(layer['id'])
    return changed


def link_outline_edges(source, source_vertex, target, target_vertex):
    a, b = next(((a, b) for a, b in edges(source) if a['id'] == source_vertex), (None, None))
    c, d = next(((c, d) for c, d in edges(target) if c['id'] == target_vertex), (None, None))
    if a is None or c is None or a.get('seamId') or c.get('seamId'):
        raise ValueError('Choose an unlinked outline edge on each layer.')
    pa, pb = canvas_point(source, a), canvas_point(source, b)
    pc, pd = canvas_point(target, c), canvas_point(target, d)

    def distance(first, second):
        return hypot(first[0] - second[0], first[1] - second[1])

    reverse = distance(pa, pd) + distance(pb, pc) < distance(pa, pc) + distance(pb, pd)
    pairs = tuple(zip((a, b), (d, c) if reverse else (c, d)))
    if any(v.get('junctionId') and w.get('junctionId') and v['junctionId'] != w['junctionId'] for v, w in pairs):
        raise ValueError('Unlink the conflicting boundary before joining these endpoints.')
    for v, w in pairs:
        junction = v.get('junctionId') or w.get('junctionId') or uuid.uuid4().hex
        v['junctionId'] = w['junctionId'] = junction
    a['seamId'] = c['seamId'] = uuid.uuid4().hex
    a['seamReverse'], c['seamReverse'] = False, reverse


def unlink_outline_edge(doc, layer, vertex_id):
    start = next((a for a, _ in edges(layer) if a['id'] == vertex_id and a.get('seamId')), None)
    if start is None:
        raise ValueError('Choose a linked outline edge.')
    seam = start['seamId']
    all_edges = [edge for candidate in doc['layers'] for edge in edges(candidate)]
    for a, _ in all_edges:
        if a.get('seamId') == seam:
            a.pop('seamId', None)
            a.pop('seamReverse', None)
    used = {vertex.get('junctionId') for a, b in all_edges if a.get('seamId') for vertex in (a, b)}
    for a, _ in all_edges:
        if not is_contact_junction(a) and a.get('junctionId') not in used:
            a.pop('junctionId', None)


def detach_removed_links(doc, removed):
    vertices = [v for contour in removed for v in contour['vertices']]
    seams = {v['seamId'] for v in vertices if v.get('seamId')}
    nodes = {v['junctionId'] for v in vertices if v.get('junctionId')}
    if not seams and not nodes:
        return
    owners = {}
    survivors = []
    for layer in doc['layers']:
        for vertex, _ in edges(layer):
            if vertex.get('seamId') in seams:
                vertex.pop('seamId', None)
                vertex.pop('seamReverse', None)
            node = vertex.get('junctionId')
            if node in nodes:
                owners.setdefault(node,set()).add(layer['id'])
                survivors.append(vertex)
    for vertex in survivors:
        if len(owners[vertex['junctionId']]) == 1:
            vertex.pop('junctionId')
