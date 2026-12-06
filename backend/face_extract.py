"""Editable facial features, skin underpaint and a portable Face extract recipe node."""
import uuid

import numpy as np
from extraction_settings import cut_options
from PIL import Image, ImageChops, ImageDraw
from scipy.ndimage import binary_dilation, binary_erosion, binary_fill_holes, distance_transform_edt, find_objects, label
from scipy.spatial import ConvexHull

from layer_recipe import ensure_recipe, pack_mask, registered_mask, target
from layer_stack import move_above
from multi_division import divide_model
from reconstruction import reconstruction_effect, resolve_effect


FEATURES = ('ears', 'mouth', 'nose')
BASE = 'head no eyes no mouth no ears'
SKIN_PROMPT = 'keep the missing areas empty with just skin color and no other details'


def place_eyes_above_skin(doc, face, eyes):
    """The filled face must draw behind its eye parts in the composite."""
    eye_sources = {p['id'] for p in doc['layers'] if p.get('vectorParentId') == eyes['id']}
    eye_parts = [p['id'] for p in doc['layers'] if p.get('vectorParentId') in eye_sources]
    move_above(doc, eye_parts, (p['id'] for p in face))


def brow_skin_evidence(engine, doc, head, brows):
    source = dict(layerId=brows['owner_id'], attachmentId=brows['attachment_id'], effectId=brows['effect_id'])
    owner, patch, _ = resolve_effect({l['id']:l for l in doc['layers']}, source)
    frame = dict(owner, **{k:patch[k] for k in ('left','top','width','height')})
    combined = Image.new('L', (frame['width'],frame['height']))
    for side in ('left','right'):
        mask = brows[side]
        evidence, _ = engine.read_workspace_mask(doc,frame,mask['path'],side,'auto',mask.get('bounds'),trace=False)
        if ImageChops.multiply(combined,evidence).getbbox():
            raise ValueError('The left and right eyebrow masks must select separate strokes.')
        combined = ImageChops.lighter(combined,evidence)
    for mask in brows.get('visible_brows', []):
        evidence, _ = engine.read_workspace_mask(doc,frame,mask['path'],'Visible brow','auto',mask.get('bounds'),trace=False)
        combined = ImageChops.lighter(combined,evidence)
    return pack_mask(head,combined,(frame['left']-head['left'],frame['top']-head['top']))


def cut_brows_from_surface(engine,doc,layer,mask,bounds):
    """Subtract registered brow paint before native underpaint and reconstruction."""
    from regions import trace_region
    x,y=layer['left']-bounds[0],layer['top']-bounds[1]
    local=mask.crop((x,y,x+layer['width'],y+layer['height']))
    with Image.open(engine.path(layer['image'])) as opened:
        removed=(np.asarray(local)>=128) & (np.asarray(opened.getchannel('A'))>0)
    if not removed.any():
        return False
    if existing:=layer.get('browCutout'):
        frame=(layer['left'],layer['top'],layer['width'],layer['height'])
        removed |= np.asarray(engine.workspace_curve_mask(existing,frame[:2],frame))>=128
    # Keep unrelated Outline shape anchors and native source evidence unchanged.
    geometry=trace_region(removed,removed,layer['id'],is_alpha=True,compact=True,synthesize=True,
                          **engine.curve_options(doc))
    layer['browCutout']=engine.layer_outline(layer,doc,geometry)
    layer['browCutout']['id']='brow-cutout:'+layer['id']
    return True


def remove_source_brows(engine,doc,head,brows):
    # Explicit original strokes can extend outside the reconstructed shapes.
    # An empty reviewed list means both original brows were completely hidden.
    selections=brows.get('visible_brows')
    if selections is None:
        selections=[brows['left'],brows['right']]
    combined=Image.new('L',(head['width'],head['height']))
    for spec in selections:
        bounds=spec.get('bounds')
        if bounds is None and brows.get('image',{}).get('bounds'):
            frame=brows['image']['bounds']
            with Image.open(spec['path']) as opened:
                if opened.size==(frame[2]-frame[0],frame[3]-frame[1]):bounds=frame
        if bounds and (bounds[2]<=head['left'] or bounds[3]<=head['top'] or
                       bounds[0]>=head['left']+head['width'] or bounds[1]>=head['top']+head['height']):
            continue
        mask,_=engine.read_workspace_mask(doc,head,spec['path'],'Original brow','auto',bounds,trace=False)
        combined=ImageChops.lighter(combined,mask)
    if cut_brows_from_surface(engine,doc,head,combined,(head['left'],head['top'])):
        engine.update_workspace_cuts(doc,{head['id']})


def extract_face(engine, doc, layer_id, masks, *, bundle_eyes=False, brows=None, brow_skin_mask=None, cut_settings=None):
    head = engine.workspace_split_target(doc, layer_id)
    if head.get('isLatent') or [m['name'] for m in masks] != list(FEATURES):
        raise ValueError('Select an active head and supply registered masks for ears, mouth and nose.')
    steps = ensure_recipe(doc)
    start = len(steps)
    eye_stage = steps[-1] if bundle_eyes and steps else None
    if bundle_eyes and (not eye_stage or eye_stage['operation']!='eyeDivision' or
            not any(p['id']==layer_id and p.get('role')=='head:0' for p in eye_stage['outputs'])):
        raise ValueError('The eye stage must produce this head for the Face extract package.')
    pieces, _ = divide_model(engine,doc,layer_id,masks,BASE,**(cut_options() if cut_settings is None else cut_settings))
    steps = doc['recipeSteps']
    split = steps[-1]
    layers = {p['id']:p for p in doc['layers']}
    parts = {p['name']:p for p in pieces[:len(masks)]}
    bases = pieces[len(masks):]
    if not bases:
        raise ValueError('The selected features leave no remaining face.')
    branch = next(f for f in doc['layerFolders'] if f['id']==split['branchId'])
    branch['name'] = 'Face extract'
    # Work in the registered head frame even when an ear or the remaining cut is tightly cropped.
    def alpha(layer):
        x,y = head['left']-layer['left'], head['top']-layer['top']
        with Image.open(engine.path(layer['image'])) as opened:
            return np.asarray(opened.getchannel('A').crop((x,y,x+head['width'],y+head['height']))) > 0

    owners = np.zeros((head['height'],head['width']),dtype=np.int32)
    for index,piece in enumerate(bases,1):
        owners[alpha(piece)] = index
    skin = owners>0
    gaps = alpha(parts['mouth']) | alpha(parts['nose'])
    eyes = layers.get(head.get('eyeSourceId'))
    if eyes:
        place_eyes_above_skin(doc,pieces,eyes)
        gaps |= alpha(eyes)
    ears = alpha(parts['ears'])
    # A thin antialiased rim can make a projecting ear look like an enclosed hole.
    # Only replace an ear with skin when its evidence lies inside the head silhouette.
    ear_labels, _ = label(ears,np.ones((3,3)))
    head_depth = distance_transform_edt(np.pad(alpha(head),1))[1:-1,1:-1]
    outside = np.unique(ear_labels[(head_depth<=5) & ears])
    gaps |= ears & ~np.isin(ear_labels,outside)
    if outside.size:
        # Connect the two sides of the retained head at an ear root. Restrict
        # the interpolation to removed ear pixels, leaving the projecting tip out.
        core = binary_erosion(skin | gaps,iterations=3)
        components, count = label(core)
        if count:
            main = components == (np.bincount(components.ravel())[1:].argmax()+1)
            yy,xx=np.nonzero(main & ~binary_erosion(main))
            points=np.column_stack((xx,yy))
            if len(points)>2 and np.linalg.matrix_rank(points-points[0])==2:
                hull=Image.new('1',(skin.shape[1],skin.shape[0]))
                ImageDraw.Draw(hull).polygon([tuple(p) for p in points[ConvexHull(points).vertices].tolist()],fill=1)
                gaps |= ears & np.asarray(hull)
    if not eyes:
        gaps |= binary_fill_holes(skin | gaps) & ~skin & ~ears
    gaps &= ~skin
    if brows:
        brow_skin_mask = brow_skin_evidence(engine,doc,head,brows)
    if brow_skin_mask:
        path, box = registered_mask(engine,head,brow_skin_mask)
        evidence, _ = engine.read_workspace_mask(doc,head,path,'Eyebrows','auto',box,trace=False)
        gaps |= (np.asarray(evidence)>0) & skin
        retained=layers[layer_id]
        if retained.get('vectorSource') and not retained.get('isInitialImage'):
            cut_brows_from_surface(engine,doc,retained,evidence,(head['left'],head['top']))
        for base in bases:
            cut_brows_from_surface(engine,doc,base,evidence,(head['left'],head['top']))
    if not gaps.any():
        raise ValueError('The selected features leave no missing skin to fill.')
    distance = distance_transform_edt(~gaps)
    donors = skin & (distance > 1) & (distance <= 12)
    if not donors.any():
        donors = skin
    def png(mask):
        return engine.path(engine.png(Image.fromarray(mask), 'masks'))
    bounds = (head['left'],head['top'],head['left']+head['width'],head['top']+head['height'])
    # The boundary can still carry blended lash/lip pigment. Replace its narrow
    # interior fringe as well. The original source and the visible feature cuts survive.
    fringe = binary_dilation(gaps,iterations=2) & skin
    gaps |= fringe
    donors &= ~gaps
    if not donors.any():
        donors = skin & ~gaps
    if not donors.any():
        raise ValueError('The selected features leave no surrounding skin for reconstruction.')
    nearest = owners[tuple(distance_transform_edt(~skin,return_distances=False,return_indices=True))] if len(bases)>1 else owners
    outputs = [target(parts[n]) | dict(role=n,mask=next(p['mask'] for p in split['outputs'] if p['id']==parts[n]['id']))
               for n in FEATURES]
    # The primary edit target is the component that owns the most reconstructed skin.
    order = sorted(range(1,len(bases)+1),key=lambda i:np.count_nonzero(gaps & (nearest==i)),reverse=True)
    for position,index in enumerate(order):
        piece = bases[index-1]
        suffix = ':' + str(position) if position else ''
        outputs.append(target(piece) | dict(role='base'+suffix))
        missing = gaps if len(bases)==1 else gaps & (nearest==index)
        if not missing.any():
            continue
        local_donors = donors & (owners==index)
        piece['fillerSettings'] = dict(sampleInterior=True,donorInset=1,crossBlur=18)
        engine.set_workspace_filler(doc,piece['id'],filename=png((owners==index) | missing),bounds=bounds,full_silhouette=True)
        fx,patch = skin_reconstruction(engine,doc,head,piece,missing,local_donors if local_donors.any() else donors)
        piece.setdefault('reconstructions',[]).append(patch)
        outputs.append(target(patch,'reconstruction','Skin fill reconstruction',piece['id']) | dict(role='patch'+suffix))
        if position==0:
            base,effect_id = piece,fx['id']
    engine.update_workspace_cuts(doc,{piece['id'] for piece in bases})
    package = dict(operation='faceExtract',target=target(head),outputs=outputs,branchId=branch['id'],
                   skinPrompt=SKIN_PROMPT,reconstructionEffectId=effect_id)
    package.update({key: split[key] for key in ('alphaMagnetPx','outlineExpansionPx','fillDefaults') if key in split})
    if brow_skin_mask:
        package['browSkinMask'] = brow_skin_mask
    if eye_stage:
        package.update(target=eye_stage['target'],eyeStage=eye_stage,outputs=[*eye_stage['outputs'],*outputs,
            dict(id=eye_stage['branchId'],name=eye_stage['target']['name'],kind='folder',role='eyeBranch')])
        start -= 1
    steps[start:] = [package]
    return dict(parts={p['role']:p['id'] for p in outputs} | {'fill':base['id']},folder=branch['id'],effect=effect_id)


def skin_reconstruction(engine, doc, head, fill, gaps, donors):
    with Image.open(engine.path(head['image'])) as opened:
        original = np.asarray(opened.convert('RGB'))
    # Each opening gets one local skin tone. The median rejects residual lash
    # and lip antialias pixels without copying any surrounding linework.
    regions, count=label(gaps,np.ones((3,3)))
    palette=np.zeros((count+1,3),dtype=np.uint8)
    fallback=np.median(original[donors],axis=0)
    for i,box in enumerate(find_objects(regions),1):
        area=tuple(slice(max(0,s.start-14),min(n,s.stop+14)) for s,n in zip(box,gaps.shape))
        ring=binary_dilation(regions[area]==i,iterations=14) & donors[area]
        palette[i]=np.median(original[area][ring],axis=0) if ring.any() else fallback
    nearest=distance_transform_edt(~gaps,return_distances=False,return_indices=True)
    colors=palette[regions[tuple(nearest)]]
    paint = Image.fromarray(colors).convert('RGBA')
    coverage = Image.fromarray(gaps).convert('L')
    box = coverage.getbbox()
    paint, coverage = paint.crop(box), coverage.crop(box)
    fx = reconstruction_effect(fill['id'],coverage,0,0,**engine.curve_options(doc))
    return fx, dict(id=uuid.uuid4().hex,image=engine.png(paint,'reconstructions'),prompt=SKIN_PROMPT,
        left=head['left']+box[0],top=head['top']+box[1],width=paint.width,height=paint.height,
        pixelWidth=paint.width,pixelHeight=paint.height,visible=True,effects=[fx])
