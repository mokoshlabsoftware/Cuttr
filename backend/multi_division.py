"""Divide registered masks together so every output shares one pixel source."""
import copy
import math

import numpy as np
from PIL import Image
from scipy.ndimage import distance_transform_edt

from joint_cushions import DEFAULT_ALPHA_BLUR, append_fill_group, strand_joints
from divide_topology import DivideFitter, bridge_seam_fringes, trace_owner
from layer_recipe import ensure_recipe, pack_mask, registered_mask, target
from outline_artifacts import clean_divide_outline
from region_expand import outline_region, validate_radius
from regions import rasterize_coverage, trace_region
from separation import carve_islands, combine_carve_islands, name_carve_islands


def read_mask(engine, doc, source, spec):
    if spec.get('saved'):
        path, bounds = registered_mask(engine, source, spec['saved'])
    elif spec.get('regionId'):
        region = next((r for r in doc.get('sourceRegions', []) if r['id']==spec['regionId']
                       and r['layerId']==source['id'] and not r.get('deleted') and not r.get('isAlpha')),None)
        if region is None:
            raise ValueError('Choose a region on the selected source.')
        image = rasterize_coverage(region,(source['width'],source['height']))
        return image, (image,(0,0))
    else:
        path, bounds = spec['path'], spec.get('bounds')
    image, registered = engine.read_workspace_mask(doc,source,path,'Part','auto',bounds,trace=False)
    return image, registered


def partition_fill(source, elements, registered):
    """Assign the registered fill, including overhang, to its nearest surviving island."""
    mask,(x,y) = registered
    boxes = [box for _,(box,_) in elements] + [(x,y,x+mask.width,y+mask.height)]
    left,top = min(b[0] for b in boxes),min(b[1] for b in boxes)
    right,bottom = max(b[2] for b in boxes),max(b[3] for b in boxes)
    labels = np.zeros((bottom-top,right-left),dtype=np.int32)
    for index,(_,((l,t,r,b),bits)) in enumerate(elements,1):
        labels[t-top:b-top,l-left:r-left][bits] = index
    nearest = labels[tuple(distance_transform_edt(labels==0,return_distances=False,return_indices=True))]
    nearest = nearest[y-top:y-top+mask.height,x-left:x-left+mask.width]
    coverage = np.asarray(mask)>0
    return [pack_mask(source,Image.fromarray((nearest==index)&coverage).convert('L'),(x,y))
            for index in range(1,len(elements)+1)]


def divide_model(engine, doc, layer_id, masks, remainder_name, *, remainder_fill=None, remainder_joint_fills=None,
                 island_area_percent=0, min_loop_area=1, hair_cut=False, split_remainder=True, alpha_magnet_px=0,
                 outline_expansion_px=0, joint_blur_px=DEFAULT_ALPHA_BLUR, joint_scale_percent=90, fill_settings=None):
    """First mask owns shared visible pixels. Fill extensions never claim cut ownership."""
    work = copy.deepcopy(doc)
    source = engine.workspace_split_target(work,layer_id)
    if source.get('isLatent') or not masks:
        raise ValueError('Choose an active source and at least one named mask.')
    if not math.isfinite(min_loop_area) or not 0 <= min_loop_area <= 1_000_000:
        raise ValueError('Minimum loop area must be between 0 and 1,000,000 pixels.')
    names = [s['name'].strip() for s in masks]+[remainder_name.strip()]
    if not all(names) or len({n.casefold() for n in names})!=len(names):
        raise ValueError('Give every part and the remainder a distinct name.')
    if hair_cut:
        masks=[dict(m) for m in masks]
        for part in masks:
            if not part.get('jointFills'):
                selection,_=read_mask(engine,work,source,part)
                hint=part.get('jointHint')
                part['jointFills']=strand_joints(engine,work,source,selection,hint)
        if not remainder_joint_fills:
            remainder_joint_fills=[joint for m in masks for joint in m['jointFills']]
    steps = ensure_recipe(work)
    with Image.open(engine.path(source['image'])) as opened:
        image = opened.convert('RGBA')
    remaining = np.asarray(image.getchannel('A'))>0
    validate_radius(outline_expansion_px)
    if type(alpha_magnet_px) is not int or not 0<=alpha_magnet_px<=64:
        raise ValueError('Alpha magnet distance must be 0 to 64 source pixels.')
    magnet = None
    if alpha_magnet_px and (source.get('layerOutline') or {}).get('contours'):
        from alpha_magnet import AlphaMagnet
        magnet=AlphaMagnet(source['layerOutline'],alpha_magnet_px)
    if magnet or outline_expansion_px:
        support=remaining.copy()
        # A magnetic extension never steals paint explicitly assigned to another named part.
        reserved=np.zeros_like(support)
        for item in masks:
            selection,_=read_mask(engine,work,source,item)
            reserved |= np.asarray(selection)>=128
        magnet_box=Image.fromarray(reserved).getbbox()
    labels = np.zeros(remaining.shape,dtype=np.int32)
    pieces, boxes, outputs, hidden_masks = [], [], [], []
    remainder_count = 0
    packed_remainder_fill = None
    packed_remainder_joints = []
    for i,name in enumerate(names):
        hidden = None
        remainder = i==len(masks)
        if remainder:
            if not remaining.any():
                if len(masks) == 1:
                    raise ValueError('The mask covers the entire source. Leave some pixels for the remainder.')
                if remainder_fill:
                    raise ValueError('There are no remainder pixels for this fill shape.')
                break
            owned = remaining
            extension = remainder_fill
        else:
            mask, evidence = read_mask(engine,work,source,masks[i])
            footprint = np.asarray(mask)>=128
            if magnet or outline_expansion_px:
                expanded = magnet.expand(mask,support,engine.curve_options(work)['tolerance']) if magnet else mask
                growth = outline_region(np.asarray(expanded)>=128, outline_expansion_px)
                footprint |= growth & ~reserved
            owned = remaining & footprint
            # Earlier parts keep these pixels. The later part still needs its full
            # registered shape when isolated or moved away from its occluder.
            if i:
                behind = footprint & (labels>0)
                if behind.any():
                    hidden = Image.fromarray(behind).convert('L')
            remaining &= ~owned
            extension = masks[i].get('fillShape') or masks[i].get('fill')
        islands = carve_islands(owned,island_area_percent)
        if not islands:
            raise ValueError(f'{name} has no visible pixels after earlier masks.')
        if remainder:
            remainder_count = len(islands)
        elements = name_carve_islands(islands,name) if remainder and split_remainder else [(name,combine_carve_islands(islands))]
        fills = [None] * len(elements)
        joint_fills = [[] for _ in elements]
        for joint in ((remainder_joint_fills or []) if remainder else masks[i].get('jointFills') or []):
            _, evidence_tile = read_mask(engine,work,source,joint)
            packed_joint = pack_mask(source,*evidence_tile)
            if not packed_joint:
                raise ValueError(f'Empty joint cushion on {name}.')
            if remainder:
                packed_remainder_joints.append(packed_joint)
            index = 0
            if len(elements)>1:
                # One physical socket belongs to the nearest retained surface.
                # Splitting its ellipse between islands introduces a second moving seam.
                shares = partition_fill(source,elements,evidence_tile)
                def area(share):
                    if not share:
                        return 0
                    path,_ = registered_mask(engine,source,share)
                    with Image.open(path) as opened:
                        return sum(opened.histogram()[128:])
                index = max(range(len(shares)),key=lambda i:area(shares[i]))
            joint_fills[index].append(packed_joint)
        if extension:
            _, registered = read_mask(engine,work,source,extension)
            packed = pack_mask(source,*registered)
            if not packed:
                raise ValueError(f'The fill shape for {name} is empty.')
            if remainder:
                packed_remainder_fill = packed
            fills = partition_fill(source,elements,registered) if len(elements)>1 else [packed]
        for element_index,(label,(box,bits)) in enumerate(elements):
            x,y,r,b = box
            labels[y:b,x:r][bits] = len(pieces)+1
            pixels = engine.mask_source_pixels(image.crop(box),Image.fromarray(bits).convert('L'))
            part = engine.build_workspace_piece(work,source,label,pixels,box,{'contours':[]},len(pieces)+1)
            part['vectorOwnership'] = trace_region(bits,bits,part['id'],tolerance=.1)
            part.update(visible=True)
            output = target(part)
            if not remainder:
                output['mask'] = pack_mask(source,*evidence)
            if remainder:
                output['role'] = 'remainder:' + str(element_index)
            if fills[element_index]:
                output['fillMask'] = fills[element_index]
            if joint_fills[element_index]:
                output['jointFills'] = joint_fills[element_index]
            hidden_masks.append(pack_mask(source,hidden,(0,0)) if hidden is not None else None)
            boxes.append(box)
            pieces.append(part)
            outputs.append(output)

    tolerance = engine.curve_options(work)['tolerance']
    bridge_seam_fringes(labels)
    fitter = DivideFitter(tolerance)
    for i,(piece,box) in enumerate(zip(pieces,boxes),1):
        rings = trace_owner(labels,box,i,(source['left'],source['top']))
        outline = piece['layerOutline']
        piece['divideTrace'] = dict(tolerance=tolerance,rings=rings)
        outline['contours'] = fitter.contours(rings,(piece['left'],piece['top']),tolerance)
        if magnet and magnet_box:
            magnet.fit_piece(piece,source,support,magnet_box)
        clean_divide_outline(outline,min_loop_area,island_area_percent,protect_seams=True)
        piece['vectorOwnershipReference'] = copy.deepcopy(outline)
    fitter.validate_pairs()
    # Document layers paint back to front. The specification is front to back.
    engine.replace_workspace_layer(work,source,list(reversed(pieces)))
    branch = engine.create_workspace_folder(work,source['name'],[p['id'] for p in pieces if not p.get('parentId')],
                                            None if source.get('isInitialImage') else source.get('folderId'))
    for part,output,hidden_mask in zip(pieces,outputs,hidden_masks):
        extensions = [mask for mask in (hidden_mask,output.get('fillMask')) if mask]
        if extensions:
            # Synthesize the complete fill footprint once. Separate fitted contours
            # for the cut and overlap would leave an interior seam in the editor.
            with Image.open(engine.path(part['image'])) as opened:
                alpha = opened.getchannel('A')
            tiles = [(alpha, (part['left'],part['top']))]
            for extra in extensions:
                _, (mask,(x,y)) = read_mask(engine,work,source,dict(saved=extra))
                tiles.append((mask,(source['left']+x,source['top']+y)))
            left = min(x for _,(x,y) in tiles)
            top = min(y for _,(x,y) in tiles)
            width = max(x+m.width for m,(x,y) in tiles)-left
            height = max(y+m.height for m,(x,y) in tiles)-top
            if max(width,height) > 30000:
                raise ValueError('The fill shape exceeds the maximum layer size.')
            footprint = np.zeros((height,width),dtype=bool)
            for tile,(x,y) in tiles:
                x,y = x-left,y-top
                footprint[y:y+tile.height,x:x+tile.width] |= np.asarray(tile)>0
            fitted = trace_region(footprint,footprint,part['id'],is_alpha=True,compact=True,
                                  synthesize=True,**engine.curve_options(work))
            shape = engine.layer_outline(part,work,fitted,(part['left']-left,part['top']-top))
            shape['id'] = 'filler:'+part['id']
            part.update(fillerOutline=shape,fillerIsSilhouette=False)
            part['fillerSettings'] = dict(sampleInterior=True,samplingRadius=25,donorInset=9,distanceBlur=40,crossBlur=25)
        else:
            engine.initialize_remainder_fill(part,work)
        if fill_settings is not None:
            part['fillerSettings'] = dict(fill_settings)
        if output.get('jointFills'):
            for joint in output['jointFills']:
                path,bounds=registered_mask(engine,source,joint)
                with Image.open(path) as opened:
                    append_fill_group(engine,work,part,opened.convert('L'),bounds,joint_blur_px,
                                      strand=hair_cut,scale_percent=joint_scale_percent)
        engine.grow_workspace_frame(work,part)
        engine.render_workspace_piece(work,part)
    step = dict(operation='divideModel',target=target(source),outputs=outputs,branchId=branch['id'],
                remainderName=names[-1],islandAreaPercent=island_area_percent,minLoopArea=min_loop_area)
    if remainder_count:
        step['remainderId'] = pieces[len(masks)]['id']
        step['splitRemainder'] = split_remainder
        if packed_remainder_fill and remainder_count>1 and split_remainder:
            step['remainderFillMask'] = packed_remainder_fill
    if hair_cut:
        pieces[0]['hairMotion'] = 'movable'
        step['hairCut'] = True
    if alpha_magnet_px:
        step['alphaMagnetPx'] = alpha_magnet_px
    if outline_expansion_px:
        step['outlineExpansionPx'] = outline_expansion_px
    if fill_settings is not None:
        step['fillDefaults'] = dict(fill_settings)
    if packed_remainder_joints or any(output.get('jointFills') for output in outputs):
        step.update(jointBlurPx=joint_blur_px,jointScalePercent=joint_scale_percent)
    if packed_remainder_joints:
        step['remainderJointFills'] = packed_remainder_joints
    steps.append(step)
    engine.validate(work)
    doc.update(work)
    return pieces,remainder_count
