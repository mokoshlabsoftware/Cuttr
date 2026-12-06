"""Composed extraction operations. All geometry is registered to the document."""
from pathlib import Path
from typing import NotRequired, TypedDict

from PIL import Image, ImageChops

from eye_division import divide_eyes
from face_extract import FEATURES, extract_face
from hair_strands import strand_name
from layer_recipe import working_copy
from multi_division import divide_model, read_mask


class RegisteredMask(TypedDict):
    path: str
    bounds: NotRequired[tuple[int, int, int, int] | None]


class Fork(TypedDict):
    mask: RegisteredMask
    attachment_fill: RegisteredMask
    continue_element: NotRequired[int]


class MajorLock(TypedDict):
    mask: RegisteredMask
    # An explicit null records the review of a freely hanging lock.
    remainder_fill: RegisteredMask | None
    forks: list[Fork]
    continue_element: NotRequired[int]


class HairSelection(TypedDict):
    locks: list[MajorLock]
    final_fixed: bool
    final_forks: list[Fork]


class BrowSelection(TypedDict):
    owner_id: str
    attachment_id: str
    effect_id: str
    left: RegisteredMask
    right: RegisteredMask


class FaceSelection(TypedDict):
    eye_map_path: str
    ears: RegisteredMask
    mouth: RegisteredMask
    nose: RegisteredMask
    brows: BrowSelection


def png_path(path):
    path = Path(path)
    if not path.is_absolute() or not path.is_file():
        raise ValueError(f'Choose an existing absolute PNG path: {path}')
    return str(path)


def registered(spec):
    return dict(path=png_path(spec['path']), bounds=spec.get('bounds'))


def hair_cut(engine, doc, source_id, name, retained_name, mask, extension, separate=True):
    source = engine.workspace_split_target(doc, source_id)
    if source.get('isLatent'):
        raise ValueError('Choose an active hair layer.')
    selection = mask if mask.get('saved') or mask.get('regionId') else registered(mask)
    covered, _ = read_mask(engine, doc, source, selection)
    local = None
    if extension:
        # Underpaint belongs only underneath the removed part, even if the
        # reviewed attachment mask extends beyond the edge of its crop.
        requested, _ = read_mask(engine, doc, source, registered(extension))
        local = ImageChops.multiply(covered, requested)
        with Image.open(engine.path(source['image'])) as opened:
            local = ImageChops.multiply(local,opened.getchannel('A').point(lambda a: 255 if a else 0))
        if not local.getbbox():
            raise ValueError(f'The Fill shape for {retained_name} must intersect {name}.')
    def spec(image, offset=(0,0)):
        x,y = source['left']+offset[0],source['top']+offset[1]
        return dict(path=engine.path(engine.png(image,'masks')), bounds=(x,y,x+image.width,y+image.height))

    masks = [dict(selection, name=name)]
    fill = spec(local) if local is not None else None
    pieces, count = divide_model(engine, doc, source_id, masks, retained_name, remainder_fill=fill,
                                hair_cut=True,split_remainder=separate)
    return pieces[0]['id'], [p['id'] for p in pieces[1:]], count



def full_hair(engine, doc, layer_id, selection):
    source = engine.workspace_split_target(doc, layer_id)
    if source.get('isLatent'):
        raise ValueError('Choose an active hair layer.')
    locks = selection['locks']
    if not locks and source.get('isInitialImage'):
        working_copy(engine, doc, layer_id)
        layer_id = doc['recipeSteps'][-1]['outputs'][0]['id']
    strands, islands = [], []

    def cut(source_id, name, rest, evidence, extension):
        choice = evidence.get('continue_element')
        part, retained, count = hair_cut(engine,doc,source_id,name,rest,evidence['mask'],extension)
        if choice is not None and (type(choice) is not int or not 1<=choice<=len(retained)):
            raise ValueError(f'Choose a continuation element between 1 and {len(retained)}.')
        current = retained[(choice or 1)-1]
        islands.append(dict(layer_id=current,count=count,elements=retained))
        return part,current

    def subdivide(trunk_id, name, forks, motion):
        branches = []
        for i, fork in enumerate(forks, 1):
            branch, trunk_id = cut(trunk_id,f'{name} fork {i}',name,fork,fork['attachment_fill'])
            branches.append(branch)
        engine.workspace_split_target(doc, trunk_id)['hairMotion'] = motion
        return dict(trunk=trunk_id, branches=branches, motion=motion)

    for i, lock in enumerate(locks, 1):
        name = strand_name(i)
        final = i == len(locks)
        rest_name = ('Hair base' if selection['final_fixed'] else strand_name(i+1)) if final else f'Hair remainder {i}'
        part, layer_id = cut(layer_id,name,rest_name,lock,lock['remainder_fill'])
        strands.append(subdivide(part, name, lock['forks'], 'movable'))
    name = engine.workspace_split_target(doc, layer_id)['name']
    strands.append(subdivide(layer_id, name, selection['final_forks'], 'fixed' if selection['final_fixed'] else 'movable'))
    return dict(strands=strands, remainders=islands)


def full_face(engine, doc, layer_id, selection):
    eyes = divide_eyes(engine, doc, layer_id, png_path(selection['eye_map_path']))
    masks = [dict(registered(selection[name]), name=name) for name in FEATURES]
    face = extract_face(engine, doc, eyes['remainder'][0], masks, bundle_eyes=True, brows=selection['brows'])
    brows = extract_brows(engine, doc, selection['brows'], face['folder'])
    return dict(eyes=eyes, eyebrows=brows, **face)


def extract_brows(engine, doc, brows, folder_id):
    from layer_stack import move_above
    source = dict(layerId=brows['owner_id'], attachmentId=brows['attachment_id'],
                  effectId=brows['effect_id'], useEffectMask=False)
    eyebrow_ids = {}
    for side in ('left', 'right'):
        mask = registered(brows[side])
        part = engine.extract_from_reconstruction(doc, source, mask['path'], f'{side.title()} eyebrow',
                                                  bounds=mask['bounds'])
        if not part.get('parentId'):
            part['folderId'] = folder_id
        # Render the brows above the filled skin in their shared feature folder.
        move_above(doc, [part['id']], (p['id'] for p in doc['layers'] if p.get('folderId') == folder_id))
        eyebrow_ids[side] = part['id']
    return eyebrow_ids
