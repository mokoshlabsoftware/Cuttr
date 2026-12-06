"""Registered whole-illustration extraction. Every division records its native recipe."""
import math
import re
import uuid
from typing import NotRequired, TypedDict

import numpy as np
from extraction_settings import cut_options
from PIL import Image, ImageChops, ImageDraw
from joint_cushions import joint_tile, registered_joint
from scipy.ndimage import binary_erosion

from extraction_packages import RegisteredMask, HairSelection, extract_brows, full_face, full_hair, hair_cut, registered
from layer_recipe import record_effect, target
from multi_division import divide_model, read_mask
from reconstruction import reconstruction_effect


class Scalp(TypedDict):
    image: RegisteredMask
    left: RegisteredMask
    right: RegisteredMask
    visible_brows: NotRequired[list[RegisteredMask]]


class HairPlan(TypedDict):
    hair_mask: RegisteredMask
    scalp: Scalp
    hair: HairSelection


class HeadPlan(HairPlan):
    mouth_details: NotRequired[RegisteredMask]
    eye_map_path: str
    ears: RegisteredMask
    mouth: RegisteredMask
    nose: RegisteredMask


class Joint(TypedDict):
    owners: tuple[str, str]
    cut: list[tuple[float, float]]
    depth: float


class BodyPart(RegisteredMask):
    name: str
    fill_shape: NotRequired[RegisteredMask]


class Division(TypedDict):
    parts: list[BodyPart]
    remainder: str
    joints: list[Joint]
    remainder_fill: NotRequired[RegisteredMask]


class Digits(Division):
    owner: str


class HeldItem(TypedDict):
    name: str
    holders: list[str]


class BodyPlan(Division):
    articulate_digits: bool
    digits: list[Digits]
    held_items: list[HeldItem]


def assess_body(body):
    validate_body_joints(body)
    parts = {p['name']:p for p in body['parts']}
    seen = set()
    for item in body['held_items']:
        name,holders = item['name'],item['holders']
        if name in seen or name not in parts or not holders or name in holders or not set(holders)<=parts.keys():
            raise ValueError('List each held item as its own cut and identify its holding limb or limbs.')
        if not parts[name].get('fill_shape'):
            raise ValueError(f'Supply the full editable Fill shape for {name}, including its surface beneath the grip.')
        seen.add(name)


def validate_body_joints(body):
    """Check neighboring named segments independently of which side supplied the mask."""
    inventory = {}
    for name in [p['name'] for p in body['parts']] + [body['remainder']]:
        words = re.findall(r'[a-z]+', name.casefold())
        side = tuple(w for w in words if w in ('front', 'back', 'left', 'right'))
        for segment in ('forearm', 'arm', 'hand', 'calf', 'foot', 'hip'):
            if segment in words:
                inventory.setdefault((side, segment), []).append(name)
                break
    connections = {frozenset(j['owners']) for j in body['joints']}
    for (side, segment), first in inventory.items():
        for neighbor in {'forearm': ('arm', 'hand'), 'calf': ('hip', 'foot')}.get(segment, ()):
            second = inventory.get((side, neighbor), [])
            if len(first) == len(second) == 1 and frozenset((first[0], second[0])) not in connections:
                raise ValueError(f'Measure the joint between {first[0]} and {second[0]} before dividing.')
    if body['articulate_digits']:
        for division in body['digits']:
            joints = {frozenset(j['owners']) for j in division['joints']}
            for digit in division['parts']:
                if frozenset((digit['name'],division['remainder'])) not in joints:
                    raise ValueError(f"Measure the base joint for {digit['name']}.")


def body_infographic(engine, doc, owner, body, head_mask=None):
    source = engine.workspace_split_target(doc,owner)
    with Image.open(engine.path(source['image'])) as opened:
        image = opened.convert('RGBA')
    remaining = np.asarray(image.getchannel('A')) >= 128
    if head_mask:
        head,_ = read_mask(engine,doc,source,registered(head_mask))
        remaining &= np.asarray(head)<128
    width,height = image.size
    image.thumbnail((1200,850))
    names = [p['name'] for p in body['parts']] + [body['remainder']]
    sheet = Image.new('RGB',(image.width+220,max(image.height,24*(len(names)+1))),'#494949')
    sheet.paste(image,(0,0),image)
    draw = ImageDraw.Draw(sheet)
    for i,name in enumerate(names):
        if i<len(body['parts']):
            mask,_ = read_mask(engine,doc,source,registered(body['parts'][i]))
            selected = (np.asarray(mask)>=128) & remaining
            remaining &= ~selected
        else:
            selected = remaining
        yy,xx = np.nonzero(selected)
        if not len(xx):
            raise ValueError(f'Empty selection for {name}.')
        # Keep the number on actual paint for concave and disconnected parts.
        step = max(1,len(xx)//4000)
        xs,ys = xx[::step],yy[::step]
        spot = np.argmin((xs-np.median(xs))**2+(ys-np.median(ys))**2)
        pos = (xs[spot]*image.width/width, ys[spot]*image.height/height)
        draw.text(pos,str(i+1),fill='white',stroke_width=2,stroke_fill='black')
        draw.text((image.width+8,(i+1)*24),f'{i+1}. {name}',fill='white')
    return sheet


def divide_pair(engine, doc, owner, mask, first, remainder):
    pieces = engine.divide_workspace_layer(doc, owner, first, remainder, filename=mask['path'],
        bounds=mask.get('bounds'), first_on_top=True, island_area_percent=.15,**cut_options())
    retained = pieces[1]
    if len(pieces) > 2:
        retained = engine.merge_workspace_islands(doc, [p['id'] for p in pieces[1:]], remainder)
    return pieces[0]['id'], retained['id']


def reconstruct_scalp(engine, doc, owner, selection):
    spec = registered(selection['image'])
    with Image.open(spec['path']) as opened:
        if opened.mode != 'RGBA':
            raise ValueError('Register a transparent bald-head reconstruction.')
        pixels = opened.copy()
    bounds = spec['bounds']
    if not bounds or pixels.size != (bounds[2]-bounds[0], bounds[3]-bounds[1]):
        raise ValueError('Register the scalp PNG at its native document bounds.')
    layer = engine.workspace_split_target(doc, owner)
    with Image.open(engine.path(layer['image'])) as opened:
        dx,dy = bounds[0]-layer['left'],bounds[1]-layer['top']
        original = opened.getchannel('A').crop((dx,dy,dx+pixels.width,dy+pixels.height))
    silhouette = ImageChops.lighter(original,pixels.getchannel('A'))
    coverage = ImageChops.subtract(pixels.getchannel('A'),original)
    if not coverage.getbbox():
        raise ValueError('The scalp reconstruction must extend into the removed hair.')
    engine.set_workspace_filler(doc,owner,filename=engine.path(engine.png(silhouette,'masks')),
                                bounds=bounds,full_silhouette=False)
    fx = reconstruction_effect(owner,coverage,0,0,**engine.curve_options(doc))
    patch = dict(id=uuid.uuid4().hex,image=engine.png(pixels,'reconstructions'),left=bounds[0],top=bounds[1],
                 width=pixels.width,height=pixels.height,pixelWidth=pixels.width,pixelHeight=pixels.height,
                 visible=False,effects=[fx])
    layer.setdefault('reconstructions',[]).append(patch)
    record_effect(doc['recipeSteps'],target(patch,'reconstruction','Bald scalp and eyebrows',owner),fx,0,patch)
    engine.update_workspace_cuts(doc,{owner})
    return dict(owner_id=owner,attachment_id=patch['id'],effect_id=fx['id'],left=selection['left'],right=selection['right'],
                visible_brows=selection.get('visible_brows',[]))


def hair_stage(engine, doc, owner, plan):
    hair_mask=plan['hair_mask']
    locks=plan['hair']['locks']
    for lock in locks:
        front,back=set(lock.get('covers',[])),set(lock.get('behind',[]))
        if front & back or not (front|back)<={'ears','nose','mouth','eyes'}:
            raise ValueError('Mark each crossing once as in front of or behind a known face feature.')
    if any(lock.get('covers') for lock in locks):
        source=engine.workspace_split_target(doc,owner)
        coverage,_=read_mask(engine,doc,source,registered(hair_mask))
        for lock in locks:
            if lock.get('covers'):
                foreground,_=read_mask(engine,doc,source,registered(lock['mask']))
                coverage=ImageChops.lighter(coverage,foreground)
        hair_mask=dict(path=engine.path(engine.png(coverage,'masks')),
                       bounds=(source['left'],source['top'],source['left']+source['width'],source['top']+source['height']))
    hair, head = divide_pair(engine,doc,owner,hair_mask,'Hair','head_without_hair_raw')
    from face_extract import remove_source_brows
    owner_layer=engine.workspace_split_target(doc,head)
    remove_source_brows(engine,doc,owner_layer,plan['scalp'])
    brows = reconstruct_scalp(engine,doc,head,plan['scalp'])
    brows['layers'] = extract_brows(engine,doc,brows,engine.workspace_split_target(doc,head)['folderId'])
    major = dict(plan['hair'],locks=[dict(lock,forks=[]) for lock in locks],final_forks=[])
    result = full_hair(engine,doc,hair,major)
    return head,brows,result


def plan_head_crossings(engine,doc,owner,plan):
    """Find contacts in registered evidence. The artwork determines their depth."""
    from region_expand import outline_region
    from hair_strands import strand_name
    source=engine.workspace_split_target(doc,owner)
    features={}
    for name in ('ears','mouth','nose'):
        mask,_=read_mask(engine,doc,source,registered(plan[name]))
        features[name]=np.asarray(mask)>=128
    with Image.open(plan['eye_map_path']) as image:
        eyes=image.getchannel('R')
        if origin:=image.info.get('cuttr.eye.origin'):
            x,y=map(int,origin.split(','))
        elif eyes.size==(source['width'],source['height']):
            x,y=source['left'],source['top']
        elif eyes.size==(doc['width'],doc['height']):
            x,y=0,0
        else:
            raise ValueError('Register the cropped eye map in document coordinates before reviewing crossings.')
        left,top=source['left']-x,source['top']-y
        features['eyes']=np.asarray(eyes.crop((left,top,left+source['width'],top+source['height'])))>0
    crossings=[]
    radius=cut_options()['outline_expansion_px']
    for i,lock in enumerate(plan['hair']['locks'],1):
        tile,_=read_mask(engine,doc,source,registered(lock['mask']))
        contact=outline_region(np.asarray(tile)>=128,radius)
        for name,feature in features.items():
            area=Image.fromarray(contact & feature).getbbox()
            marked='covers' if name in lock.get('covers',[]) else 'behind' if name in lock.get('behind',[]) else None
            if area or marked:
                bounds=[p+offset for p,offset in zip(area,(source['left'],source['top'])*2)] if area else None
                crossings.append(dict(strand=strand_name(i),feature=name,bounds=bounds,relation=marked))
    return crossings


def extract_head(engine, doc, owner, plan):
    head,brows,hair = hair_stage(engine,doc,owner,plan)
    front={i for i,lock in enumerate(plan['hair']['locks']) if lock.get('covers')}
    finish_forks(engine,doc,hair,plan['hair'],only=front)
    face = full_face(engine,doc,head,dict(plan,brows=brows),require_eyelids=True)
    finish_forks(engine,doc,hair,plan['hair'],only=set(range(len(hair['strands'])))-front)
    apply_face_crossings(doc,plan['hair']['locks'],hair,face)
    return dict(hair=hair,face=face,head_without_hair_raw=head)


def apply_face_crossings(doc,locks,hair,face):
    """Keep the original paint order wherever it already respects reviewed crossings."""
    from graphlib import TopologicalSorter, CycleError
    from heapq import heapify, heappop, heappush
    order=doc['stackOrder']
    positions={key:i for i,key in enumerate(order)}
    graph=TopologicalSorter({key:() for key in order})
    for lock,strand in zip(locks,hair['strands']):
        for key in ('covers','behind'):
            for name in lock.get(key,[]):
                if name=='eyes':
                    feature=[i for eye in face['eyes']['parts'].values() for i in eye.values()]
                elif name=='mouth' and face.get('mouth_details'):
                    feature=list(face['mouth_details']['parts'].values())
                else:
                    feature=[face['parts'][name]]
                for part in [strand['trunk'],*strand['branches']]:
                    for target_id in feature:
                        high,low=(part,target_id) if key=='covers' else (target_id,part)
                        graph.add(high,low)
    try:
        graph.prepare()
    except CycleError as error:
        raise ValueError('The reviewed crossings require contradictory stacking at this cut. Split the crossing section first.') from error
    ready=[positions[k] for k in graph.get_ready()]
    heapify(ready)
    result=[]
    while ready:
        key=order[heappop(ready)]
        result.append(key)
        graph.done(key)
        for available in graph.get_ready():heappush(ready,positions[available])
    doc['stackOrder']=result


def finish_forks(engine,doc,hair,selection,*,only=None):
    forks = [lock['forks'] for lock in selection['locks']] + [selection['final_forks']]
    for index,(strand, selections) in enumerate(zip(hair['strands'],forks,strict=True)):
        if only is not None and index not in only:
            continue
        for i, fork in enumerate(selections,1):
            trunk = engine.workspace_split_target(doc,strand['trunk'])
            branch, rest, _ = hair_cut(engine,doc,trunk['id'],f"{trunk['name']} fork {i}",trunk['name'],
                                       fork['mask'],fork['attachment_fill'])
            strand['branches'].append(branch)
            choice = fork.get('continue_element',1)
            if not 1 <= choice <= len(rest):
                raise ValueError('Choose an existing trunk element after the fork cut.')
            strand['trunk'] = rest[choice-1]
            engine.workspace_split_target(doc,strand['trunk'])['hairMotion'] = strand['motion']


def articulated_division(engine,doc,owner,plan,*,island_area_percent=.06,min_loop_area=1,alpha_magnet_px=None,outline_expansion_px=None):
    source = engine.workspace_split_target(doc,owner)
    names = [p['name'] for p in plan['parts']]+[plan['remainder']]
    tiles = {name:[] for name in names}
    for joint in plan['joints']:
        first,second = joint['owners']
        if first==second or first not in tiles or second not in tiles:
            raise ValueError('A joint needs two distinct outputs in this division.')
        tile = registered_joint(engine,doc,joint)
        for name in (first,second):
            tiles[name].append(tile)
    parts = [dict(registered(p),name=p['name'],fillShape=p.get('fill_shape'),
                  jointFills=tiles[p['name']]) for p in plan['parts']]
    pieces,_ = divide_model(engine,doc,owner,parts,plan['remainder'],
                            remainder_fill=plan.get('remainder_fill'),
                            remainder_joint_fills=tiles[plan['remainder']],island_area_percent=island_area_percent,
                            min_loop_area=min_loop_area,**cut_options(multi=True,alpha_magnet_px=alpha_magnet_px,outline_expansion_px=outline_expansion_px))
    named = {p['name']: [p] for p in pieces}
    named[plan['remainder']] = pieces[len(parts):]
    for joint in plan['joints']:
        tile,(x,y) = joint_tile(joint)
        def alpha(layer):
            l,t = x-layer['left'], y-layer['top']
            with Image.open(engine.path(layer['image'])) as opened:
                return opened.crop((l,t,l+tile.width,t+tile.height)).getchannel('A')
        expected = binary_erosion(np.asarray(alpha(source))>=128,iterations=2) & (np.asarray(tile)>0)
        interior = binary_erosion(expected, iterations=2)
        assembled = Image.new('L',tile.size)
        for owner_name in joint['owners']:
            isolated = Image.new('L',tile.size)
            for piece in named[owner_name]:
                isolated = ImageChops.screen(isolated,alpha(piece))
            if (interior & (np.asarray(isolated)<128)).any():
                raise ValueError(f'The cushion on {owner_name} leaves a gap at {joint["owners"]}. Review this cut.')
            assembled = ImageChops.screen(assembled, isolated)
        if (expected & (np.asarray(assembled)<128)).any():
            raise ValueError(f"New gap at {joint['owners']}. Review the cut and repeat the division.")
    return {p['name']:p['id'] for p in pieces}


def extract_figure(engine,doc,owner,head_mask,head,body,*,detailed_head):
    if type(detailed_head) is not bool or detailed_head and not head:
        raise ValueError("Choose head detail and supply a head plan when detailed extraction is requested.")
    assess_body(body)
    head_id,body_id = divide_pair(engine,doc,owner,head_mask,'Head','Body')
    result = extract_head(engine,doc,head_id,head) if detailed_head else {}
    parts = articulated_division(engine,doc,body_id,body)
    digits = {}
    if body['articulate_digits']:
        for division in body['digits']:
            name = division['owner']
            digits[name] = articulated_division(engine,doc,parts[name],division)
    held_items = [dict(layer_id=parts[item['name']],holder_ids=[parts[name] for name in item['holders']])
                  for item in body['held_items']]
    return dict(result,head_id=head_id,detailed_head=detailed_head,body=parts,digits=digits,held_items=held_items)
