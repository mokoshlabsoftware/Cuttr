"""Bottom-to-top render order, independent of layer lineage and mask priority."""
from collections import defaultdict
from itertools import groupby


def legacy_layers(doc):
    children, members, folders = defaultdict(list), defaultdict(list), defaultdict(list)
    for layer in doc['layers']:
        if parent := layer.get('parentId'):
            children[parent].append(layer)
        else:
            members[layer.get('folderId')].append(layer)
    for folder in doc.get('layerFolders', []):
        if folder['scope'] == 'Source':
            folders[folder.get('parentFolderId')].append(folder)

    def layer_tree(layer):
        if layer['kind'] != 'group':
            yield layer
        else:
            for child in children[layer['id']]:
                yield from layer_tree(child)

    def folder_tree(parent):
        for layer in members[parent]:
            yield from layer_tree(layer)
        for folder in reversed(folders[parent]):
            yield from folder_tree(folder['id'])

    return list(folder_tree(None))


def stack_ids(doc):
    legacy = [layer['id'] for layer in legacy_layers(doc)]
    saved = set(doc.get('stackOrder') or [])
    # New imports and other insertions inherit their nearest legacy predecessor.
    following = defaultdict(list)
    previous = None
    for key in legacy:
        if key in saved:
            previous = key
        else:
            following[previous].append(key)
    live = set(legacy)
    return following[None] + [item for key in doc.get('stackOrder') or [] if key in live
                              for item in (key, *following[key])]


def insert_after(doc, source_id, ids):
    order = stack_ids(doc)
    slot = order.index(source_id) + 1
    doc['stackOrder'] = order[:slot] + list(ids) + order[slot:]


def move_above(doc, ids, reference_ids):
    order = stack_ids(doc)
    moving = set(ids)
    reference = set(reference_ids)
    remaining = [key for key in order if key not in moving]
    slot = max((i + 1 for i, key in enumerate(remaining) if key in reference), default=None)
    if slot is not None:
        doc['stackOrder'] = remaining[:slot] + [key for key in order if key in moving] + remaining[slot:]


def render_tree(doc):
    """Keep contiguous folders and keep effect groups together as render units.

    An interleaved organizational folder yields its children at their stack
    positions. Carry omitted folders along for the exported visibility flags.
    """
    owners = {item['id']: item for item in (*doc.get('layerFolders', []), *doc['layers'])}
    atomic = {key for key, item in owners.items()
              if item.get('kind') == 'group' or item.get('effects') or item.get('isRenderGroup')}

    def ancestors(layer):
        path = []
        key = layer.get('parentId') or layer.get('folderId')
        while key is not None:
            path.append(key)
            parent = owners[key]
            key = parent.get('parentId') or parent.get('folderId') or parent.get('parentFolderId')
        return tuple(reversed(path))

    def project(entries):
        runs = defaultdict(int)
        by_group = defaultdict(list)
        for key, _ in groupby(entries, key=lambda e: e[0][0] if e[0] else None):
            runs[key] += 1
        for path, leaf, skipped in entries:
            if path:
                by_group[path[0]].append((path[1:], leaf, skipped))
        omitted = {key for key in by_group if runs[key] > 1 and key not in atomic}
        if omitted:
            return project([(path[1:], leaf, (*skipped, path[0])) if path and path[0] in omitted
                            else (path, leaf, skipped) for path, leaf, skipped in entries])
        emitted = set()
        nodes = []
        for path, leaf, skipped in entries:
            if not path:
                nodes.append((leaf, None, skipped))
            elif (key := path[0]) not in emitted:
                emitted.add(key)
                items = by_group[key]
                common = set.intersection(*(set(skipped) for _, _, skipped in items))
                nodes.append((key, project([(p, l, tuple(s for s in skipped if s not in common))
                                            for p, l, skipped in items]), tuple(common)))
        return nodes

    return project([(ancestors(owners[key]), key, ()) for key in stack_ids(doc)
                    if not owners[key].get('isLatent') and owners[key].get('hasPixels')])
