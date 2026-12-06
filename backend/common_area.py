"""Feathered source-pixel overlap at selected endpoints of a stitched curve."""
import math

import numpy as np
from PIL import Image, ImageChops
from scipy.spatial import cKDTree

from workspace_edges import canvas_point, edges


def paired_edges(doc, owner):
    authored = [(a, b) for a, b in edges(owner) if a.get('seamId')]
    ids = {a['seamId'] for a, _ in authored}
    peers = {}
    if ids:
        for layer in doc['layers']:
            if layer['id'] != owner['id'] and not layer.get('isInitialImage'):
                for start, _ in edges(layer):
                    if start.get('seamId') in ids:
                        peers.setdefault(start['seamId'], []).append(layer)
    return [(a, b, matches[0]) for a, b in authored
            if len(matches := peers.get(a['seamId'], [])) == 1]


def validate(layer):
    widths = layer.get('commonEdgeWidths')
    if widths is not None and (not isinstance(widths, dict) or any(
            not isinstance(seam, str) or not seam or type(width) not in (int, float)
            or not 1 <= width <= 256 for seam, width in widths.items())):
        raise ValueError('Invalid common edge extrusion distance.')
    settings = layer.get('commonAreas')
    if settings is None:
        return
    if not isinstance(settings, dict):
        raise ValueError('Invalid anchor common areas.')
    for anchor, entry in settings.items():
        if not isinstance(anchor, str) or not anchor or not isinstance(entry, dict):
            raise ValueError('Invalid common area anchor.')
        radius, feather = entry.get('range'), entry.get('feather')
        if (not all(type(v) in (float, int) and math.isfinite(v) for v in (radius, feather))
                or not 1 <= radius <= 256 or not 0 <= feather <= radius):
            raise ValueError('Invalid common area range or feather.')
        seams = entry.get('seams')
        if not isinstance(seams, list) or not seams or not all(isinstance(s, str) and s for s in seams):
            raise ValueError('Invalid same-limb stitch identifiers.')


def active_edges(doc, layer):
    settings = layer.get('commonAreas') or {}
    widths = layer.get('commonEdgeWidths') or {}
    if not settings and not widths:
        return
    for a, b, peer in paired_edges(doc, layer):
        if width := widths.get(a['seamId']):
            yield a, b, peer, [(width, width), (width, width)]
            continue
        ends = []
        for vertex in (a, b):
            entry = settings.get(vertex['id'])
            ends.append((entry['range'], entry['feather']) if entry and a['seamId'] in entry['seams'] else (0, 0))
        if max(ends[0][0], ends[1][0]) > 0:
            yield a, b, peer, ends


def configure(engine, doc, layer_id, ids, same_limb_seams, distance, feather):
    layer = engine.workspace_split_target(doc, layer_id)
    if layer.get('isInitialImage') or not ids or not isinstance(ids, list):
        raise ValueError('Select stitched anchors on an editable layer outline.')
    if not isinstance(same_limb_seams,list) or not all(isinstance(s,str) for s in same_limb_seams):
        raise ValueError('Identify the stitches that join two parts of the same limb.')
    if not all(type(v) in (float,int) and math.isfinite(v) for v in (distance,feather)) or not 0 <= feather <= distance <= 256 or (same_limb_seams and distance < 1):
        raise ValueError('Use a range of 1–256 source pixels and a feather between zero and the range.')
    seams = {}
    for a, b, _ in paired_edges(doc, layer):
        for v in (a, b):
            seams.setdefault(v['id'],set()).add(a['seamId'])
    if any(v not in seams for v in ids):
        raise ValueError('Common area requires an anchor on a stitched edge with an existing neighbor.')
    approved = set(same_limb_seams)
    if not approved.issubset(set.union(*(seams[v] for v in ids))):
        raise ValueError('A same-limb stitch must belong to the selected anchors.')
    settings = dict(layer.get('commonAreas') or {})
    for v in ids:
        if eligible := seams[v] & approved:
            settings[v] = dict(range=distance,feather=feather,seams=sorted(eligible))
        else:
            settings.pop(v,None)
    if settings:
        layer['commonAreas'] = settings
    else:
        layer.pop('commonAreas',None)
    engine.update_workspace_cuts(doc,{layer_id})
    return doc


def extrude(engine, doc, layer_id, seam_id, distance):
    layer = engine.workspace_split_target(doc, layer_id)
    if type(distance) not in (float, int) or not (distance == 0 or 1 <= distance <= 256):
        raise ValueError('Choose an extrusion distance of 1–256 pixels, or zero to remove it.')
    if not any(a['seamId'] == seam_id for a, _, _ in paired_edges(doc, layer)):
        raise ValueError('Select an outline edge stitched to a neighboring layer.')
    widths = dict(layer.get('commonEdgeWidths') or {})
    if distance:
        widths[seam_id] = distance
    else:
        widths.pop(seam_id, None)
    if widths:
        layer['commonEdgeWidths'] = widths
    else:
        layer.pop('commonEdgeWidths', None)
    engine.update_workspace_cuts(doc, {layer_id})
    return doc


def controls(layer, a, b):
    return np.array([canvas_point(layer,a),canvas_point(layer,a,'outX','outY'),
                     canvas_point(layer,b,'inX','inY'),canvas_point(layer,b)],dtype=float)


def bounds(layer, a, b, ends):
    p = controls(layer,a,b)
    reach = max(ends[0][0],ends[1][0])
    return (*np.floor(p.min(axis=0)-reach).astype(int),*np.ceil(p.max(axis=0)+reach).astype(int))


def render(engine, doc, layer, frame, artwork):
    # Accumulate incident spans by maximum coverage so meeting tips never double
    # their opacity. Only read the neighbor's exclusive cut from its source.
    x,y,width,height = frame
    strips = {}
    spans = list(active_edges(doc, layer))
    from collections import Counter
    connections = Counter((peer['id'], v['id']) for a,b,peer,_ in spans for v in (a,b))
    for a,b,peer,ends in spans:
        l,t,r,bot = bounds(layer,a,b,ends)
        l,t,r,bot = max(x,l),max(y,t),min(x+width,r),min(y+height,bot)
        if l >= r or t >= bot:
            continue
        p = controls(layer,a,b)
        length = np.linalg.norm(np.diff(p,axis=0),axis=1).sum()
        if length < 1e-6:
            continue
        u = np.linspace(0,1,max(2,math.ceil(length*2)+1))[:,None]
        v = 1-u
        points = v**3*p[0]+3*v*v*u*p[1]+3*v*u*u*p[2]+u**3*p[3]
        arc = np.r_[0,np.cumsum(np.linalg.norm(np.diff(points,axis=0),axis=1))]
        if arc[-1] == 0:
            continue
        fraction = arc / arc[-1]
        radii, feathers = (start+(end-start)*fraction for start,end in zip(*ends))
        index = cKDTree(points)
        if peer['id'] not in strips:
            strips[peer['id']] = (peer,Image.new('L',artwork.size))
        mask = strips[peer['id']][1]
        # Bound temporary query arrays even for a long diagonal seam.
        for top in range(t,bot,64):
            bottom = min(top+64,bot)
            yy,xx = np.mgrid[top:bottom,l:r]
            samples = np.stack((xx+.5,yy+.5),axis=-1)
            dist,nearest = index.query(samples)
            radius,soft = radii[nearest],feathers[nearest]
            fade = np.clip((radius-dist)/np.maximum(soft,1e-6),0,1)
            # End a designated run at the joint. A round cap could spill into
            # the next, unmarked contact with another limb in the same layer.
            for vertex, tip, inward in ((a,0,1),(b,len(points)-1,len(points)-2)):
                if connections[peer['id'], vertex['id']] == 1:
                    beyond = ((samples - points[tip]) @ (points[inward] - points[tip])) < 0
                    fade[(nearest == tip) & beyond] = 0
            alpha = Image.fromarray(np.uint8(np.rint(fade*255)))
            box = (l-x,top-y,r-x,bottom-y)
            mask.paste(ImageChops.lighter(mask.crop(box),alpha),box[:2])
    if not strips:
        return artwork
    backing = Image.new('RGBA',artwork.size)
    for peer, mask in strips.values():
        box = mask.getbbox()
        if box is None:
            continue
        l,t,r,b = box
        tile = (x+l,y+t,r-l,b-t)
        source, has_parent = engine.workspace_source_pixels(doc,peer,tile)
        owned = engine.cut_coverage(peer,tile,source,has_parent)
        patch = engine.mask_source_pixels(source,ImageChops.multiply(owned,mask.crop(box)))
        backing.alpha_composite(patch,(l,t))
    backing.alpha_composite(artwork)
    return backing


def prune(doc):
    changed = set()
    for layer in doc['layers']:
        settings = layer.get('commonAreas') or {}
        widths = layer.get('commonEdgeWidths') or {}
        if not settings and not widths:
            continue
        attached = {}
        for a,b,_ in paired_edges(doc,layer):
            for v in (a,b):
                attached.setdefault(v['id'],set()).add(a['seamId'])
        if widths:
            live = {seam for seams in attached.values() for seam in seams}
            surviving = {s:w for s,w in widths.items() if s in live}
            if surviving != widths:
                changed.add(layer['id'])
                if surviving:
                    layer['commonEdgeWidths'] = surviving
                else:
                    layer.pop('commonEdgeWidths')
        keep = {key:dict(value,seams=sorted(attached.get(key,set()).intersection(value['seams'])))
                for key,value in settings.items() if attached.get(key,set()).intersection(value['seams'])}
        if keep != settings:
            changed.add(layer['id'])
            if keep:
                layer['commonAreas'] = keep
            else:
                layer.pop('commonAreas',None)
    return changed
