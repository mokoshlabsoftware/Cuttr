"""Deterministic ownership of SAM selections, in source-layer coordinates."""
import hashlib
import re

import numpy as np
from scipy.ndimage import find_objects, label


def largest_alpha_island(pixels):
    """Area in source pixels; diagonal neighbors belong to the same island."""
    labels, count = label(pixels, structure=np.ones((3, 3), dtype=bool))
    if not count:
        return 0
    return int(np.bincount(labels.ravel(), minlength=count + 1)[1:].max())


def carve_islands(pixels, percent):
    """Return tight masks for qualifying 8-connected components of the remainder."""
    if type(percent) not in (int, float) or not 0 <= percent <= 100:
        raise ValueError('Island area cutoff must be between 0 and 100 percent.')
    labels, count = label(pixels, structure=np.ones((3, 3), dtype=bool))
    if not count:
        return []
    areas = np.bincount(labels.ravel())
    minimum = areas[1:].max() * percent
    islands = []
    for index, box in enumerate(find_objects(labels), 1):
        if areas[index] * 100 >= minimum:
            y, x = box
            islands.append(((x.start, y.start, x.stop, y.stop), labels[box] == index))
    return islands


def combine_carve_islands(islands):
    """Keep disjoint elements in one local mask, including their holes."""
    if len(islands) == 1:
        return islands[0]
    boxes = [box for box, _ in islands]
    left, top = min(b[0] for b in boxes), min(b[1] for b in boxes)
    right, bottom = max(b[2] for b in boxes), max(b[3] for b in boxes)
    mask = np.zeros((bottom-top, right-left), dtype=bool)
    for (x,y,r,b), pixels in islands:
        mask[y-top:b-top, x-left:r-left] |= pixels
    return (left, top, right, bottom), mask


def name_carve_islands(islands, name):
    """Split spatially along the widest axis. Nested suffixes disambiguate groups."""
    if len(islands) <= 1:
        return [(name, island) for island in islands]
    def center(island, axis):
        box = island[0]
        return box[axis] + box[axis + 2]
    axis = max((0, 1), key=lambda a: max(center(i, a) for i in islands) - min(center(i, a) for i in islands))
    ordered = sorted(islands, key=lambda i: (center(i, axis), center(i, 1-axis), i[0]))
    middle = len(ordered) // 2
    low, high = ('left', 'right') if axis == 0 else ('up', 'down')
    return (name_carve_islands(ordered[:middle], name + '_' + low) +
            name_carve_islands(ordered[middle:], name + '_' + high))


def remove_artifact_islands(pixels, alpha, minimum_area=0, minimum_alpha=0, details=None):
    """Drop detached components below the artifact area or mean source alpha.

    Runs BEFORE island splitting and outline application: artifacts never
    become regions, and their pixels are excluded from output and retained
    separately for diagnostics. minimum_alpha is a percent of full opacity over the
    component's own pixels. Returns (filtered mask, dropped count, dropped
    pixels). When supplied, details receives audit records for the first 20
    dropped components with exact area, bounds, mean alpha, and rejection reasons.
    """
    if minimum_area <= 0 and minimum_alpha <= 0:
        return pixels, 0, 0
    labels, count = label(pixels, structure=np.ones((3, 3), dtype=bool))
    if not count:
        return pixels, 0, 0
    areas = np.bincount(labels.ravel(), minlength=count + 1)
    keep = areas >= max(0, minimum_area)
    mean_alpha = None
    if minimum_alpha > 0:
        alpha_sums = np.bincount(labels.ravel(), weights=np.asarray(alpha, dtype=np.float64).ravel(), minlength=count + 1)
        mean_alpha = alpha_sums / np.maximum(areas, 1) / 2.55
        keep &= mean_alpha >= minimum_alpha
    dropped = ~keep
    dropped[0] = False  # Background is not a dropped component.
    keep[0] = False
    if details is not None:
        boxes = find_objects(labels)
        for component in np.flatnonzero(dropped)[:20]:
            y, x = boxes[component - 1]
            reasons = []
            if minimum_area > 0 and areas[component] < minimum_area:
                reasons.append('area')
            if minimum_alpha > 0 and mean_alpha is not None and mean_alpha[component] < minimum_alpha:
                reasons.append('alpha')
            details.append(dict(area=int(areas[component]),
                bounds=(x.start, y.start, x.stop, y.stop),
                meanAlpha=round(float(mean_alpha[component]), 2) if mean_alpha is not None else None,
                reasons=reasons))
    return keep[labels], int(dropped.sum()), int(areas[dropped].sum())


def island_regions(pixels):
    """Partition visible raw selection into substantial 8-connected islands.

    Tiny detached marks stay with the nearest substantial region (by bounding
    box distance); they are never erased. Very fragmented selections stay intact.
    Run BEFORE ownership subtraction: holes cut by other parts are not evidence
    that SAM detected multiple instances. Returned masks are tightly cropped.
    """
    labels, count = label(pixels, structure=np.ones((3, 3), dtype=bool))
    areas = np.bincount(labels.ravel(), minlength=count + 1)
    areas[0] = 0
    if not count:
        return []
    boxes = find_objects(labels)
    minimum = max(8, int(np.ceil(areas.sum() * .02)), int(np.ceil(areas.max() * .1)))
    anchors = [i for i in range(1, count + 1) if areas[i] >= minimum]
    if not 2 <= len(anchors) <= 8:
        x, y = min(box[1].start for box in boxes), min(box[0].start for box in boxes)
        r, b = max(box[1].stop for box in boxes), max(box[0].stop for box in boxes)
        return [dict(bounds=(x, y, r-x, b-y), pixels=pixels[y:b, x:r].copy())]
    anchors.sort(key=lambda i: (boxes[i-1][1].start, boxes[i-1][0].start, i))
    owners = np.zeros(count + 1, dtype=np.int32)
    for index, anchor in enumerate(anchors, 1):
        owners[anchor] = index
    def distance(a, b):
        return sum(max(0, a[k].start - b[k].stop + 1, b[k].start - a[k].stop + 1)**2 for k in (0, 1))
    for i in range(1, count + 1):
        if not owners[i]:
            nearest = min(anchors, key=lambda a: (distance(boxes[i-1], boxes[a-1]), -areas[a], a))
            owners[i] = owners[nearest]
    labels = owners[labels]
    regions = []
    for index, box in enumerate(find_objects(labels), 1):
        y, x = box
        region = labels[box] == index
        bounds = (x.start, y.start, x.stop-x.start, y.stop-y.start)
        digest = hashlib.sha256(np.asarray(bounds, dtype='<i4').tobytes() + np.packbits(region).tobytes()).hexdigest()
        regions.append(dict(bounds=bounds, pixels=region, islandKey=digest))
    return regions


def island_name(prompt, index, regions):
    # Spatial position is explicit, never an inferred anatomical side.
    base = ' '.join(re.sub(r'\b(left|right)\b', '', prompt, flags=re.I).split()) or prompt
    if len(regions) == 2:
        a, b = [r['bounds'] for r in regions]
        if a[0] + a[2] <= b[0]:
            return f"{base} · image {'left' if index == 0 else 'right'}"
    return f'{base} · island {index + 1}'


def merge_duplicate_islands(candidates):
    """Coalesce near-equivalent detections, retaining their full union.

    Island-derived peers of the same semantic part qualify. An anatomical child
    also absorbs a near-identical parent whether or not the selection was split;
    this prevents exclusive ownership from turning duplicate broad/narrow prompts
    into a parent-shaped rim. Genuinely contained details still use normal
    ownership. Empty losers remain as Shared results so removing a prompt can
    restore their raw evidence. Returns detailed audit records for logging.
    """
    audits = []
    order = sorted(range(len(candidates)), key=lambda i: (-candidates[i]['confidence'],
        candidates[i]['prompt'].casefold(), candidates[i]['id']))
    for position, i in enumerate(order):
        a = candidates[i]
        if not a['pixels'].any():
            continue
        for j in order[position+1:]:
            b = candidates[j]
            if not b['pixels'].any():
                continue
            anatomy_a, anatomy_b = anatomy(a['prompt']), anatomy(b['prompt'])
            part_a, part_b = anatomy_a[1], anatomy_b[1]
            equivalent = ((part_a and part_a == part_b) or
                          a['prompt'].casefold() == b['prompt'].casefold())
            a_is_child = is_child(anatomy_a, anatomy_b)
            b_is_child = is_child(anatomy_b, anatomy_a)
            hierarchy = a_is_child or b_is_child
            if not hierarchy and not (equivalent and
                    (a['entry'].get('islandKey') or b['entry'].get('islandKey'))):
                continue
            shared = overlap(a, b)
            total = int(a['pixels'].sum() + b['pixels'].sum()) - shared
            if not shared or shared / total < .9:
                continue
            if hierarchy:
                winner, loser = (a, b) if a_is_child else (b, a)
                relation = 'parent-child'
            else:
                # `order` already places the confidence/stable-identity winner first.
                winner, loser = a, b
                relation = 'equivalent'
            winner_before = int(winner['pixels'].sum())
            loser_before = int(loser['pixels'].sum())
            ax, ay, aw, ah = winner['bounds']
            bx, by, bw, bh = loser['bounds']
            x, y, r, d = min(ax, bx), min(ay, by), max(ax+aw, bx+bw), max(ay+ah, by+bh)
            union = np.zeros((d-y, r-x), dtype=bool)
            union[ay-y:ay-y+ah, ax-x:ax-x+aw] |= winner['pixels']
            union[by-y:by-y+bh, bx-x:bx-x+bw] |= loser['pixels']
            union_area = int(union.sum())
            audits.append(dict(relation=relation,
                source=loser['entry'].get('displayName') or loser['prompt'],
                destination=winner['entry'].get('displayName') or winner['prompt'],
                sourcePixels=loser_before, destinationPixelsBefore=winner_before,
                destinationPixelsAfter=union_area, movedPixels=union_area-winner_before,
                overlapPixels=shared, iou=shared/total))
            winner.update(bounds=(x, y, r-x, d-y), pixels=union)
            winner['entry']['originalPixels'] = union_area
            winner['entry']['mergedDetections'] = winner['entry'].get('mergedDetections', 0) + 1
            loser['pixels'] = np.zeros((0, 0), dtype=bool)
            loser['bounds'] = (0, 0, 0, 0)
            if loser is a:
                break
    return audits


# Only explicit anatomical relationships imply ownership. Left/right labels
# are never inferred from image position (characters can face either way).
PARENTS = {
    'finger': 'hand', 'thumb': 'hand', 'hand': 'forearm', 'wrist': 'forearm',
    'forearm': 'arm', 'upper arm': 'arm',
    'toe': 'foot', 'foot': 'lower leg', 'ankle': 'lower leg',
    'lower leg': 'leg', 'thigh': 'leg',
    'eye': 'face', 'eyebrow': 'face', 'nose': 'face', 'mouth': 'face',
    'face': 'head', 'hair': 'head', 'ear': 'head',
    'head': 'body', 'arm': 'body', 'leg': 'body', 'torso': 'body', 'hips': 'body',
}
ALIASES = {'lower arm': 'forearm', 'upper leg': 'thigh', 'calf': 'lower leg',
           'shin': 'lower leg', 'feet': 'foot', 'toes': 'toe', 'fingers': 'finger',
           'hands': 'hand', 'arms': 'arm', 'legs': 'leg', 'eyes': 'eye',
           'ears': 'ear', 'eyebrows': 'eyebrow', 'whole body': 'body'}


def anatomy(prompt):
    text = re.sub(r'[^a-z ]', ' ', prompt.casefold())
    text = ' '.join(text.split())
    sides = set(text.split()) & {'left', 'right'}
    side = next(iter(sides)) if len(sides) == 1 else None
    names = set(PARENTS) | set(PARENTS.values()) | set(ALIASES)
    for name in sorted(names, key=lambda n: (-len(n), n)):
        if re.search(r'\b' + name + r'\b', text):
            return side, ALIASES.get(name, name)
    return side, None


def is_child(child, parent):
    side, part = child
    parent_side, parent_part = parent
    if part is None or parent_part is None or (parent_side and side != parent_side):
        return False
    while part in PARENTS:
        part = PARENTS[part]
        if part == parent_part:
            return True
    return False


def overlap(a, b):
    ax, ay, aw, ah = a['bounds']
    bx, by, bw, bh = b['bounds']
    x, y = max(ax, bx), max(ay, by)
    r, d = min(ax + aw, bx + bw), min(ay + ah, by + bh)
    if r <= x or d <= y:
        return 0
    return int(np.count_nonzero(a['pixels'][y-ay:d-ay, x-ax:r-ax]
                               & b['pixels'][y-by:d-by, x-bx:r-bx]))


def ownership_order(candidates):
    """Contained details precede parents; ambiguous peers use confidence.

    Masks are cropped boolean arrays, so pair comparisons allocate only their
    intersecting rectangles. Dependencies are independent of prompt-list order.
    """
    areas = [int(np.count_nonzero(c['pixels'])) for c in candidates]
    parts = [anatomy(c['prompt']) for c in candidates]
    before = [set() for _ in candidates]
    for i, a in enumerate(candidates):
        for j in range(i):
            shared = overlap(a, candidates[j])
            if not shared:
                continue
            small, large = sorted((i, j), key=lambda k: (areas[k], candidates[k]['id']))
            if areas[small] <= .85 * areas[large] and shared >= .9 * areas[small]:
                # Measured containment overrides a misleading anatomical label.
                before[large].add(small)
            elif is_child(parts[i], parts[j]) and areas[i] <= 1.15 * areas[j] and shared >= .5 * areas[i]:
                before[j].add(i)
            elif is_child(parts[j], parts[i]) and areas[j] <= 1.15 * areas[i] and shared >= .5 * areas[j]:
                before[i].add(j)
            elif shared / (areas[i] + areas[j] - shared) >= .9:
                # Equivalent detections have no evidence for a second body part.
                winner, loser = sorted((i, j), key=lambda k: (-candidates[k]['confidence'], candidates[k]['prompt'].casefold(), candidates[k]['id']))
                before[loser].add(winner)
    pending = set(range(len(candidates)))
    order = []
    while pending:
        eligible = [i for i in pending if not (before[i] & pending)]
        # Contradictory model detections can form a dependency cycle. Break it
        # reproducibly by measured size, then confidence, never by input order.
        chosen = min(eligible or pending, key=lambda i: (areas[i], -candidates[i]['confidence'], candidates[i]['prompt'].casefold(), candidates[i]['id']))
        order.append(chosen)
        pending.remove(chosen)
    return order
