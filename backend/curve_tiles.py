"""Dirty source-pixel tiles for a local edit to one closed Bézier outline."""
from collections import Counter, defaultdict
import math

TILE_SIZE = 256


def changed_tiles(before, after, size):
    def segments(shape):
        for contour in shape['contours']:
            points = contour['vertices']
            for i, p in enumerate(points):
                q = points[(i+1) % len(points)]
                yield (contour.get('fillGroup', 0), p['x'], p['y'], p['outX'], p['outY'],
                       q['inX'], q['inY'], q['x'], q['y'])

    old, new = Counter(segments(before)), Counter(segments(after))
    changed = (old-new) | (new-old)
    if not changed:
        return []
    # The hull includes the old and new handles and the interior of a removed
    # loop. Limiting invalidation to edge tiles would leave holes filled in.
    # Separate edits at opposite ends of a layer should not dirty the tiles
    # between them. Old and new arcs meet at their unchanged endpoints.
    incident = defaultdict(list)
    remaining = set(changed)
    for edge in remaining:
        for endpoint in (edge[1:3], edge[-2:]):
            incident[(edge[0], endpoint)].append(edge)
    w, h = size
    tiles = set()
    while remaining:
        pending = [remaining.pop()]
        xs, ys = [], []
        while pending:
            edge = pending.pop()
            xs.extend(edge[1::2])
            ys.extend(edge[2::2])
            for endpoint in (edge[1:3], edge[-2:]):
                for neighbor in incident.pop((edge[0], endpoint), ()):
                    if neighbor in remaining:
                        remaining.remove(neighbor)
                        pending.append(neighbor)
        left = max(0, math.floor(min(xs)-1)) // TILE_SIZE * TILE_SIZE
        top = max(0, math.floor(min(ys)-1)) // TILE_SIZE * TILE_SIZE
        right, bottom = min(w, math.ceil(max(xs)+1)), min(h, math.ceil(max(ys)+1))
        tiles.update((x,y,min(TILE_SIZE,w-x),min(TILE_SIZE,h-y))
                     for y in range(top,bottom,TILE_SIZE) for x in range(left,right,TILE_SIZE))
    return sorted(tiles, key=lambda tile: (tile[1], tile[0]))
