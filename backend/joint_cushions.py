"""Native, independently editable Fill shape groups for articulated cuts."""
import math

import numpy as np
from PIL import Image, ImageDraw
from scipy.ndimage import binary_dilation, distance_transform_edt, find_objects, label
from scipy.spatial import ConvexHull

from regions import trace_region

DEFAULT_ALPHA_BLUR = 10


def joint_tile(joint):
    points = np.asarray(joint['cut'],dtype=float)
    depth = joint['depth']
    if len(points)<2 or not np.isfinite(points).all() or not math.isfinite(depth) or depth<=0:
        raise ValueError('Supply a measured joint cut and positive cushion depth.')
    axis = (points[-1]-points[0])/2
    length = np.linalg.norm(axis)
    if length < 1:
        raise ValueError('Joint endpoints must span the local limb width.')
    normal = np.array([-axis[1],axis[0]])*depth/length
    angles = np.linspace(0,2*np.pi,96,endpoint=False)
    ellipse = (points[0]+axis) + np.outer(np.cos(angles),axis) + np.outer(np.sin(angles),normal)
    cloud = np.vstack((points,ellipse))
    outline = cloud[ConvexHull(cloud).vertices]
    origin = np.floor(outline.min(axis=0)).astype(int)
    size = np.ceil(outline.max(axis=0)).astype(int)-origin+1
    if max(size)>30000:
        raise ValueError('Joint exceeds the supported artwork dimensions.')
    tile = Image.new('L',tuple(size))
    ImageDraw.Draw(tile).polygon(list(map(tuple,outline-origin)),fill=255)
    return tile,tuple(map(int,origin))


def registered_joint(engine,doc,joint):
    mask,(x,y) = joint_tile(joint)
    bleed = max(1,math.ceil(4 * engine.curve_options(doc)['tolerance']))
    expanded = binary_dilation(np.pad(np.asarray(mask)>0,bleed),iterations=bleed)
    cushion = Image.fromarray(expanded).convert('L')
    left,top = x-bleed,y-bleed
    return dict(path=engine.path(engine.png(cushion,'masks')),
                bounds=(left,top,left+cushion.width,top+cushion.height))


def append_fill_group(engine,doc,part,mask,bounds,blur=0,*,strand=False,scale_percent=90):
    shape=part['fillerOutline']
    group=max((c.get('fillGroup',0) for c in shape['contours']),default=-1)+1
    coverage=np.asarray(mask)>0
    geometry=trace_region(coverage,coverage,part['id'],is_alpha=True,compact=True,
                          synthesize=True,**engine.curve_options(doc))
    fitted=engine.layer_outline(part,doc,geometry,(part['left']-bounds[0],part['top']-bounds[1]))
    for contour in fitted['contours']:
        contour.update(fillGroup=group,alphaBoxBlur=blur,blurScalePercent=scale_percent)
        if strand:
            contour['sampleStrandColor'] = True
        shape['contours'].append(contour)
    part.pop('fillShapeFromCut',None)
    part.setdefault('fillerSettings',dict(sampleInterior=True,samplingRadius=25,donorInset=9,distanceBlur=40,crossBlur=25))
    return group


def strand_joints(engine,doc,source,selected,hint=None):
    """Measure contact with the retained paint; a detached island has no socket."""
    with Image.open(engine.path(source['image'])) as opened:
        solid=np.asarray(opened.getchannel('A'))>=128
    branch=(np.asarray(selected)>=128)&solid
    contact=binary_dilation(branch,structure=np.ones((3,3),bool)) & solid & ~branch
    if not contact.any():
        return []
    if hint is not None:
        guided=contact & binary_dilation(np.asarray(hint)>=128,iterations=2)
        if guided.any():
            contact=guided
    marks,count=label(contact,structure=np.ones((3,3),bool))
    sizes=np.bincount(marks.ravel(),minlength=count+1)
    sizes[0]=0
    # Anchor a long curved contact near the thick part of the lock. A reviewed
    # fork guide localizes the contact directly at the observed branch base.
    distance=distance_transform_edt(np.pad(branch,1))[1:-1,1:-1]
    center=np.array(np.unravel_index(distance.argmax(),branch.shape))[::-1]
    radius=max(2,float(distance.max()))
    joints=[]
    for i,box in enumerate(find_objects(marks),1):
        if box is None or sizes[i]<max(2,.12*sizes.max()):continue
        y,x=np.nonzero(marks[box]==i)
        points=np.column_stack((x+box[1].start,y+box[0].start)).astype(float)
        anchor=points[np.argmin(np.linalg.norm(points-center,axis=1))]
        if hint is None:
            points=points[np.linalg.norm(points-anchor,axis=1)<=max(4,2*radius)]
        if len(points)<2:continue
        mean=points.mean(axis=0)
        axis=np.linalg.svd(points-mean,full_matrices=False)[2][0]
        along=(points-mean)@axis
        if np.ptp(along) < 1:continue
        endpoints=mean+np.outer([along.min(),along.max()],axis)+[source['left'],source['top']]
        joints.append(registered_joint(engine,doc,dict(cut=endpoints.tolist(),depth=max(2,np.ptp(along)*.22))))
    return joints
