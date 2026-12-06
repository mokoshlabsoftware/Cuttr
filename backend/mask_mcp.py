"""Local stdio MCP server for masks and editable Cuttr layer projects."""
import base64
import hashlib
import json
import os
from extraction_settings import cut_options, recorded_options
from pathlib import Path
import tempfile
from contextlib import contextmanager
from threading import Lock
from typing import Annotated, Literal, NotRequired, TypedDict

import numpy as np
from mcp.server.fastmcp import FastMCP
from mcp.types import CallToolResult, ImageContent, TextContent
from PIL import Image, ImageChops
from pydantic import Field

from gpu_budget import GPU_LOCK
from extraction_packages import RegisteredMask, FaceSelection, HairSelection, full_face, full_hair
from rig_extraction import BodyPlan, HeadPlan, Joint, Scalp, extract_figure, extract_head, hair_stage
from cast_shadow import refine_shadow_evidence
from region_expand import MAX_RADIUS
from regions import rasterize
from reconstruction import guide_image, reconstruction_effect, registration, resolve_effect
from workspace_edges import move_anchor
import uuid
from worker import DEFAULT_ARTIFACT_THRESHOLD, Engine, ROOT


server = FastMCP('Cuttr')
_mask_engine = None
_mask_lock = Lock()


@server.tool(name='help')
def command_help() -> str:
    """Print the available artwork operations and their command names."""
    from eye_division import command_reference
    return command_reference()


@server.tool()
def open_project_in_editor(source_path: str) -> dict:
    """Open or select a project tab in the current Cuttr editor and return its process ID."""
    import subprocess
    project = Path(source_path)
    if not project.is_absolute() or project.suffix.lower() != '.cuttr' or not project.is_file():
        raise ValueError('Choose the absolute path of an existing .cuttr project.')
    def open_tab():
        if os.name != 'nt':
            return None
        import ctypes
        from ctypes import wintypes
        session = wintypes.DWORD()
        if not ctypes.windll.kernel32.ProcessIdToSessionId(os.getpid(), ctypes.byref(session)):
            raise ctypes.WinError()
        pipe = rf'\\.\pipe\Cuttr.Documents.{session.value}'
        try:
            stream = open(pipe, 'r+b', buffering=0)
        except FileNotFoundError:
            return None
        except OSError as error:
            if error.winerror != 231:  # ERROR_PIPE_BUSY
                raise
            if not ctypes.windll.kernel32.WaitNamedPipeW(pipe, 10000):
                raise ctypes.WinError()
            stream = open(pipe, 'r+b', buffering=0)
        with stream:
            stream.write((json.dumps([str(project.resolve())]) + '\n').encode())
            return dict(path=str(project.resolve()), process_id=int(stream.readline(64)))

    existing = open_tab()
    if existing is not None:
        return existing
    build = Path(os.environ.get('CUTTR_BUILD_DIR') or ROOT.parent / 'build')
    editor = build / 'dotnet/bin/Cuttr.App/Release/net8.0-windows/Cuttr.App.exe'
    if not editor.is_file():
        raise FileNotFoundError('Build the Cuttr desktop app before opening a project.')
    environment = os.environ.copy()
    # Windows MCP clients can pass SystemRoot alone. WPF resolves its font directory through WINDIR.
    if 'SYSTEMROOT' in os.environ:
        environment.setdefault('WINDIR', os.environ['SYSTEMROOT'])
    process = subprocess.Popen([str(editor), str(project.resolve())], cwd=ROOT, env=environment,
                               stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    try:
        code = process.wait(timeout=1)
    except subprocess.TimeoutExpired:
        return dict(path=str(project.resolve()), process_id=process.pid)
    if code == 0 and (existing := open_tab()) is not None:
        return existing
    raise RuntimeError(f'Cuttr exited during startup (exit code {code}).')


@server.tool()
def project_open_receipt(process_id: Annotated[int, Field(gt=0)]) -> dict:
    """Read the latest successful project-open event for a Cuttr editor process."""
    directory = Path(os.environ['LOCALAPPDATA']) / 'Cuttr/logs'
    log = max(directory.glob(f'cuttr-*-{process_id}.log'), default=None)
    if log is not None:
        with log.open(encoding='utf-8', errors='replace') as stream:
            path = None
            for line in stream:
                marker = '] [Project] Opened: '
                if marker in line:
                    path = line.partition(marker)[2].rstrip('\r\n')
            if path:
                return dict(process_id=process_id, opened=True, path=path)
    return dict(process_id=process_id, opened=False, path=None)


@server.tool()
def hair_strand_extraction(source_path: str, output_dir: str, layer_id: str,
                           action: Literal['inspect','start','select','fill_shape','fill'] = 'inspect',
                           registration: str | None = None, movable_count: int | None = None,
                           fixed_base: bool = True, mask_path: str | None = None,
                           mask_bounds: tuple[int,int,int,int] | None = None, no_fill: bool = False,
                           island_area_percent: Annotated[float, Field(ge=0, le=100)] | None = None,
                           min_loop_area: Annotated[float, Field(ge=0, le=1000000)] | None = None) -> dict[str, object]:
    """Extract animatable hair in a resumable front-to-back loop. Inspect first for the count infographic.

    Start with its movable_count and whether the stationary hair forms one fixed_base. Discard its
    locations. Follow each returned instruction on the returned project path and layer_id. Select
    one frontmost movable lock from the fresh image. Use fill_shape to extend its remainder before selecting again.
    After major cuts, review every lock and fixed base in isolation, including fringe, sides and rear hair.
    Trace every visible tip to its fork, cut across the branch base, and verify separate stem and branch cushions.
    Return named outputs for each fork or record the reviewed lock as unforked.
    Mutations require the latest registration. Native crop mask_bounds are canvas L,T,R,B.
    Surviving disconnected remainder islands become separate editable layers automatically.
    """
    from hair_strands import extract
    dest = existing_output_dir(output_dir)
    if action != 'select' and (island_area_percent is not None or min_loop_area is not None):
        raise ValueError('Island and loop cleanup apply during strand selection.')
    island_area_percent, min_loop_area = divide_cleanup_settings(island_area_percent,min_loop_area)
    with tempfile.TemporaryDirectory(prefix='cuttr-hair-') as directory:
        engine = Engine(directory)
        doc = read_source(engine, source_path)
        if not doc.get('layerWorkspace'):
            engine.open_layer_workspace(doc)
        result = extract(engine,doc,layer_id,'fill' if action=='fill_shape' else action,lambda im,prefix:write_png(im,dest,prefix),
                         movable_count=movable_count,fixed_base=fixed_base,token=registration,
                         mask_path=existing_mask_path(mask_path) if mask_path else None,
                         bounds=mask_bounds,no_fill=no_fill,island_area_percent=island_area_percent,
                         min_loop_area=min_loop_area)
        result['path'] = source_path if action == 'inspect' else save_new_project(engine,doc,dest,'cuttr-hair-')
        return result


@server.tool()
def divide_eyes(source_path: str, output_dir: str, layer_id: str, map_path: str,
                split_remainder: bool = True) -> dict:
    """Split eyes from the face into EYE_L (image-left) and EYE_R (image-right).

    Inspect each eye at native resolution. Supply a registered RGB PNG. Red labels are
    0 background, 32 sclera, 64 retina (iris), 96 pupil, 128 glint, 160 eyelash_down,
    192 eyelash_up, 208 eyelid_down and 224 eyelid_up. Green and blue are binary full sclera and iris silhouettes.
    Use layer or canvas dimensions, or set PNG text cuttr.eye.origin to canvas x,y.
    Surviving head remainder islands become separate layers by default.
    """
    from eye_division import divide_eyes as divide
    destination = existing_output_dir(output_dir)
    mask = existing_mask_path(map_path)
    with tempfile.TemporaryDirectory(prefix='cuttr-eyes-') as directory:
        engine = Engine(directory)
        doc = engine.open_layer_workspace(read_source(engine, source_path))
        result = divide(engine, doc, layer_id, mask, split_remainder=split_remainder)
        return dict(path=save_new_project(engine, doc, destination, 'cuttr-eyes-'), **result)


class FaceMask(TypedDict):
    path: str
    bounds: NotRequired[tuple[int,int,int,int] | None]


def run_extraction_package(source_path, output_dir, *, hair=None, face=None, require_eyelids=False):
    dest = existing_output_dir(output_dir)
    if hair and face and hair[0] == face[0]:
        raise ValueError('Choose distinct Hair and Head working layers.')
    with tempfile.TemporaryDirectory(prefix='cuttr-extraction-') as directory:
        engine = Engine(directory)
        doc = engine.open_layer_workspace(read_source(engine, source_path))
        result = {}
        if face:
            owner = engine.workspace_split_target(doc,face[0])
            if owner.get('isLatent') or owner.get('eyeSourceId'):
                raise ValueError('Choose an active head with intact eyes for full face extraction.')
            brows = face[1]['brows']
            resolve_effect({layer['id']:layer for layer in doc['layers']},
                           dict(layerId=brows['owner_id'],attachmentId=brows['attachment_id'],effectId=brows['effect_id']))
        if hair:
            result['hair'] = full_hair(engine, doc, *hair)
        if face:
            result['face'] = full_face(engine, doc, *face, require_eyelids=require_eyelids)
            if hair:
                from rig_extraction import apply_face_crossings
                apply_face_crossings(doc,hair[1]['locks'],result['hair'],result['face'])
        engine.validate(doc)
        result['path'] = save_new_project(engine, doc, dest, 'cuttr-extraction-')
        return result


@server.tool()
def full_hair_extraction(source_path: str, output_dir: str, layer_id: str, hair: HairSelection,
                         hair_mask: FaceMask | None = None, scalp: Scalp | None = None) -> dict[str, object]:
    """Divide reviewed major locks front to back and detach their visible forks. Supply each lock's
    mask, remainder_fill (null for a free lock) and forks (empty for an unbranched lock). Each fork
    needs a registered attachment_fill at the fork base. Inspect every major lock and the fixed base.
    Verify separate native cushions on both owners and record the resulting named strand IDs.
    Review final_forks on the retained group.
    Masks use document bounds for crops. Report the separated remainder elements.
    Set continue_element to select a one-based continuation in directional order.
    Each separated element remains independently editable."""
    if hair_mask is None and scalp is None:
        return run_extraction_package(source_path, output_dir, hair=(layer_id, hair))
    if not hair_mask or not scalp:
        raise ValueError('Supply both the hair mask and the registered bald scalp.')
    from rig_extraction import finish_forks
    with tempfile.TemporaryDirectory(prefix='cuttr-hair-') as work:
        engine = Engine(work)
        doc = engine.open_layer_workspace(read_source(engine,source_path))
        head,brows,result = hair_stage(engine,doc,layer_id,dict(hair_mask=hair_mask,scalp=scalp,hair=hair))
        finish_forks(engine,doc,result,hair)
        return dict(path=save_new_project(engine,doc,existing_output_dir(output_dir),'cuttr-hair-'),
                    head_without_hair_raw=head,hair=result,eyebrows=brows['layers'],brow_source=brows)


@server.tool()
def set_fill_shape_alpha_blur(source_path: str,output_dir: str,layer_id: str,fill_group: int,
                              radius: Annotated[int,Field(ge=0,le=128)]) -> dict:
    """Set one Fill shape group's alpha box blur in pixels. A positive radius renders that group
    at its saved size percentage about its center before feathering. Zero restores full size. Groups are zero based."""
    dest=existing_output_dir(output_dir)
    with tempfile.TemporaryDirectory(prefix='cuttr-fill-blur-') as work:
        engine=Engine(work)
        doc=engine.open_layer_workspace(read_source(engine,source_path))
        engine.set_fill_group_blur(doc,layer_id,fill_group,radius)
        return dict(path=save_new_project(engine,doc,dest,'cuttr-fill-blur-'),layer_id=layer_id,
                    fill_group=fill_group,radius=radius)


@server.tool()
def detailed_mouth_extraction(source_path: str, output_dir: str, layer_id: str, mouth_map: RegisteredMask) -> dict:
    """Divide visible lips, tooth rows, gums, tongue and interior on an active mouth layer.
    Use an 8-bit grayscale PNG: 32 upper lip, 64 lower lip, 96 upper teeth, 128 lower teeth,
    160 tongue, 192 upper gums, 208 lower gums, 224 mouth interior, 0 surrounding skin.
    Supply document bounds for a crop, or match the layer or canvas dimensions."""
    from mouth_extraction import divide_mouth
    dest = existing_output_dir(output_dir)
    with tempfile.TemporaryDirectory(prefix='cuttr-mouth-') as work:
        engine = Engine(work)
        doc = engine.open_layer_workspace(read_source(engine,source_path))
        result = divide_mouth(engine,doc,layer_id,mouth_map)
        return dict(result,path=save_new_project(engine,doc,dest,'cuttr-mouth-'))


@server.tool()
def full_face_extraction(source_path: str, output_dir: str, layer_id: str, face: FaceSelection) -> dict[str, object]:
    """Divide both complete eyes, extract ears, mouth and nose, reconstruct skin and extract two brows
    from the registered reconstruction identified by owner, attachment and effect IDs. Supply reviewed
    masks and an RGB eye map for an intact face. Inspect brows with snapshot_reconstruction first."""
    return run_extraction_package(source_path, output_dir, face=(layer_id, face), require_eyelids=True)


@server.tool()
def full_head_extraction(source_path: str, output_dir: str, hair_layer_id: str | None = None,
                         head_layer_id: str | None = None, hair: HairSelection | None = None,
                         face: FaceSelection | None = None, head: HeadPlan | None = None) -> dict[str, object]:
    """Start an intact Head with a registered head plan. Divide Hair, reconstruct scalp and brows,
    separate major locks, extract face including eyelids, then detach visible forks."""
    if not head_layer_id:
        raise ValueError('Choose the head layer to extract.')
    if head is None and hair_layer_id and hair and face:
        return run_extraction_package(source_path,output_dir,hair=(hair_layer_id,hair),face=(head_layer_id,face))
    if head is None or any(v is not None for v in (hair_layer_id,hair,face)):
        raise ValueError('Choose an intact head plan or a previously separated head package.')
    with tempfile.TemporaryDirectory(prefix='cuttr-head-') as work:
        engine = Engine(work)
        doc = engine.open_layer_workspace(read_source(engine,source_path))
        result = extract_head(engine,doc,head_layer_id,head)
        return dict(result,path=save_new_project(engine,doc,existing_output_dir(output_dir),'cuttr-head-'))


@server.tool()
def plan_head_occlusions(source_path: str, layer_id: str, head: HeadPlan) -> dict:
    """Locate strand contacts with face features. Inspect the returned canvas bounds, follow the
    continuous stroke at each crossing, and record covers or behind on the lock before extraction."""
    from rig_extraction import plan_head_crossings
    with tempfile.TemporaryDirectory(prefix='cuttr-crossings-') as directory:
        engine=Engine(directory)
        doc=engine.open_layer_workspace(read_source(engine,source_path))
        return dict(crossings=plan_head_crossings(engine,doc,layer_id,head))


@server.tool()
def plan_body_extraction(source_path: str, output_dir: str, layer_id: str, body: BodyPlan,
                         infographic: bool = False) -> dict[str, object]:
    """Review predicted body cuts, held items and their holders. Optionally render the numbered infographic."""
    from rig_extraction import assess_body, body_infographic
    assess_body(body)
    result = dict(parts=[part['name'] for part in body['parts']]+[body['remainder']],held_items=body['held_items'],
                  digits=[part['name'] for group in body['digits'] for part in group['parts']] if body['articulate_digits'] else [])
    if infographic:
        with tempfile.TemporaryDirectory(prefix='cuttr-plan-') as work:
            engine = Engine(work)
            doc = engine.open_layer_workspace(read_source(engine,source_path))
            result['path'] = write_png(body_infographic(engine,doc,layer_id,body),existing_output_dir(output_dir),'body-plan-')
    return result


@server.tool()
def full_head_and_body_extraction(source_path: str, output_dir: str, layer_id: str,
                                  head_mask: FaceMask | None = None, head: HeadPlan | None = None,
                                  body: BodyPlan | None = None, detailed_head: bool | None = None) -> dict[str, object]:
    """Rig an intact illustration. Inspect each grip and list held_items as distinct cuts with holders.
    Review predicted parts, offer a labeled infographic and ask about digits.
    Pass registered masks and joint cut polylines with both owners and depth.
    Ask whether the user wants a detailed head before planning head features. A false choice
    keeps the separated Head intact and requires only head_mask and body. A true choice also needs head."""
    if detailed_head is None:
        return dict(status='needs_input',field='detailed_head',question='Would you like a detailed head cut?',
                    choices=['Yes, extract head features','No, keep the head intact and process the body'])
    if not head_mask or not body or detailed_head and not head:
        raise ValueError('Supply head_mask and body, plus head when detailed_head is true.')
    with tempfile.TemporaryDirectory(prefix='cuttr-figure-') as work:
        engine = Engine(work)
        doc = engine.open_layer_workspace(read_source(engine,source_path))
        result = extract_figure(engine,doc,layer_id,head_mask,head,body,detailed_head=detailed_head)
        return dict(result,path=save_new_project(engine,doc,existing_output_dir(output_dir),'cuttr-figure-'))


@server.tool()
def face_extract(source_path: str, output_dir: str, layer_id: str, ears: FaceMask | None = None,
                 mouth: FaceMask | None = None, nose: FaceMask | None = None, eye_map_path: str | None = None,
                 recipe_path: str | None = None) -> dict:
    """Apply the Face extract package and save a new project. Start from head no eyes, or supply
    an eye map for an intact head. Inspect the native artwork, generate the masks with image
    generation, then supply three registered binary PNGs. Use canvas bounds for crops and null for full-frame masks.
    Alternatively supply a saved single-node Face extract recipe_path to apply its whole registered
    package. Create the deeper feature folder, head base, skin fill and editable reconstruction effect.
    """
    from eye_division import divide_eyes as divide, replay_eye_map
    from face_extract import FEATURES, SKIN_PROMPT, extract_face
    destination = existing_output_dir(output_dir)
    with tempfile.TemporaryDirectory(prefix='cuttr-face-') as directory:
        engine = Engine(directory)
        doc = engine.open_layer_workspace(read_source(engine, source_path))
        eye_result = None
        brow_skin_mask = None
        if recipe_path:
            if any((ears,mouth,nose,eye_map_path)):
                raise ValueError('Choose the saved package or supply replacement masks.')
            recipe = json.loads(Path(recipe_path).read_text(encoding='utf-8-sig'))
            steps = recipe.get('steps') or []
            if (recipe.get('format')!='cuttr-layer-recipe' or recipe.get('version')!=1 or len(steps)!=1 or
                    steps[0].get('operation')!='faceExtract' or steps[0].get('skinPrompt')!=SKIN_PROMPT):
                raise ValueError('Choose a single-node Face extract recipe with its skin reconstruction prompt.')
            outputs = {p.get('role'):p for p in steps[0]['outputs']}
            if any(not outputs.get(n,{}).get('mask') for n in FEATURES):
                raise ValueError('The face recipe must contain all three registered feature masks.')
            masks = [dict(name=n,saved=outputs[n]['mask']) for n in FEATURES]
            brow_skin_mask = steps[0].get('browSkinMask')
            if stage := steps[0].get('eyeStage'):
                if not stage.get('mask'):
                    raise ValueError('The face recipe needs a registered Eye division map.')
                eye_map_path = str(replay_eye_map(engine,engine.workspace_split_target(doc,layer_id),stage['mask']))
        else:
            if not all((ears,mouth,nose)):
                raise ValueError('Supply one saved face package or the three reviewed feature masks.')
            masks = [dict(name=name, path=str(existing_mask_path(spec['path'])), bounds=spec.get('bounds'))
                     for name,spec in [('ears',ears),('mouth',mouth),('nose',nose)]]
        if eye_map_path:
            eye_result = divide(engine,doc,layer_id,existing_mask_path(eye_map_path))
            layer_id = eye_result['remainder'][0]
        result = extract_face(engine,doc,layer_id,masks,bundle_eyes=eye_result is not None,brow_skin_mask=brow_skin_mask,
            cut_settings=recorded_options(steps[0]) if recipe_path else None)
        return dict(path=save_new_project(engine,doc,destination,'cuttr-face-'),eyes=eye_result,**result)


@contextmanager
def mask_session():
    """Keep one SAM model resident, with private scratch assets for each request."""
    global _mask_engine
    with _mask_lock, tempfile.TemporaryDirectory(prefix='cuttr-mask-') as directory:
        if _mask_engine is None:
            _mask_engine = Engine(directory)
        else:
            _mask_engine.directory = Path(directory)
        try:
            yield _mask_engine
        finally:
            _mask_engine.cache.clear()
            _mask_engine.vision = None
            _mask_engine.vision_key = None


class MaskResult(TypedDict):
    path: str
    processing: Literal['raw', 'bezier']
    extension_px: float
    layer_id: str
    left: int
    top: int
    width: int
    height: int
    bounds: tuple[int, int, int, int] | None
    confidence: float | None


class ReconstructionSource(TypedDict):
    layer_id: str
    attachment_id: str
    effect_id: str
    use_effect_mask: bool


class ProjectLayer(TypedDict):
    id: str
    name: str
    width: int
    height: int
    left: int
    top: int
    hasPixels: bool
    folder_id: str | None
    is_initial_image: bool
    is_latent: bool
    hair_motion: str | None
    pixel_parent_id: str | None
    merge_input_ids: list[str]
    outline_shape_id: str | None
    fill_shape_id: str | None
    fill_occluder_id: str | None
    fill_group_alpha_blur: dict[str, int]
    reconstruction_ids: list[str]
    reconstruction_effects: dict[str, list[str]]
    reconstruction_source: ReconstructionSource | None


class DivideResult(TypedDict):
    path: str
    source_layer_id: str
    pieces: list[ProjectLayer]
    remainder_island_count: int


class FolderResult(TypedDict):
    path: str
    folder_id: str
    name: str
    layer_ids: list[str]
    parent_folder_id: str | None

class ProjectFolder(TypedDict):
    id: str
    name: str
    parent_folder_id: str | None

class CopyResult(TypedDict):
    path: str
    layer: ProjectLayer

class VertexPosition(TypedDict):
    id: str
    x: Annotated[float, Field(allow_inf_nan=False)]
    y: Annotated[float, Field(allow_inf_nan=False)]

class LayerVertex(VertexPosition):
    contour: int
    index: int
    incoming: tuple[float, float]
    outgoing: tuple[float, float]

class SnapshotResult(TypedDict):
    path: str
    layer_id: str
    bounds: tuple[int, int, int, int]
    selection_bounds: tuple[int, int, int, int]
    selection_path: str | None
    confidence: float | None


class ReconstructionGuide(TypedDict):
    snapshot: str
    guide: str
    registration: str
    size: tuple[int, int]
    origin: tuple[int, int]
    color: str


class ReconstructionResult(TypedDict):
    path: str
    owner: str
    bounds: tuple[int, int, int, int]


def describe_layer(layer) -> ProjectLayer:
    source = layer.get('reconstructionSource')
    return dict(id=layer['id'], name=layer['name'], width=layer['width'], height=layer['height'],
                left=layer['left'], top=layer['top'], hasPixels=layer['hasPixels'], folder_id=layer.get('folderId'),
                is_initial_image=bool(layer.get('isInitialImage')), is_latent=bool(layer.get('isLatent')),
                hair_motion=layer.get('hairMotion'),
                pixel_parent_id=layer.get('vectorParentId'),
                merge_input_ids=list(layer.get('mergeInputs') or ()),
                outline_shape_id=(layer.get('layerOutline') or {}).get('id'),
                fill_shape_id=(layer.get('fillerOutline') or {}).get('id'), fill_occluder_id=layer.get('fillOccluderId'),
                fill_group_alpha_blur={str(c.get('fillGroup',0)):c.get('alphaBoxBlur',0)
                    for c in (layer.get('fillerOutline') or {}).get('contours',[])},
                reconstruction_ids=[p['id'] for p in layer.get('reconstructions', [])],
                reconstruction_effects={p['id']: [e['id'] for e in p['effects'] if e['kind']=='reconstruction']
                                        for p in layer.get('reconstructions', [])},
                reconstruction_source=dict(layer_id=source['layerId'], attachment_id=source['attachmentId'],
                    effect_id=source['effectId'], use_effect_mask=source.get('useEffectMask', False)) if source else None)


def existing_output_dir(output_dir):
    destination = Path(output_dir)
    if not destination.is_absolute() or not destination.is_dir():
        raise ValueError('output_dir must be the absolute path of an existing directory.')
    return destination


def existing_mask_path(mask_path):
    mask = Path(mask_path)
    if not mask.is_absolute() or not mask.is_file():
        raise ValueError('mask_path must be the absolute path of an existing PNG.')
    return mask


def save_new_project(engine, doc, directory, prefix):
    with tempfile.NamedTemporaryFile(dir=directory, prefix=prefix, suffix='.cuttr', delete=False) as output:
        result_path = Path(output.name)
    try:
        engine.save(doc, result_path)
    except BaseException:
        result_path.unlink(missing_ok=True)
        raise
    return str(result_path)


def write_png(image, directory, prefix):
    with tempfile.NamedTemporaryFile(dir=directory, prefix=prefix, suffix='.png', delete=False) as output:
        try:
            image.save(output, format='PNG')
        except BaseException:
            output.close()
            Path(output.name).unlink(missing_ok=True)
            raise
        return output.name


def require_sam_acceptance():
    license_hash = hashlib.sha256((ROOT / 'licenses/SAM_LICENSE.txt').read_bytes()).hexdigest()
    try:
        record = json.loads((Path(os.environ['LOCALAPPDATA']) / 'Cuttr/license-acceptance.json')
                            .read_text(encoding='utf-8-sig'))
        if (isinstance(record, dict) and record.get('LicenseId') == 'meta-sam-license-2025-11-19'
                and str(record.get('LicenseSha256')).lower() == license_hash):
            return
    except (OSError, KeyError, ValueError):
        pass
    raise ValueError('Open Cuttr and accept the installed SAM license before requesting SAM inference.')


def read_source(engine, source_path):
    path = Path(source_path)
    if not path.is_absolute() or not path.is_file():
        raise ValueError('source_path must be the absolute path of an existing image, PSD, or .cuttr project.')
    if path.suffix.lower() in ('.psd', '.psb'):
        return engine.import_psd(path)
    if path.suffix.lower() == '.cuttr':
        return engine.open_layer_workspace(engine.load(path))
    with Image.open(path) as source:
        if max(source.size) > 30000:
            raise ValueError('Images must be at most 30,000 pixels on each side.')
        rgba = source.convert('RGBA')
    layer = engine.source_layer(rgba, 'image', path.stem)
    return dict(version=1, name=path.stem, sourceName=path.name, layers=[layer],
                width=rgba.width, height=rgba.height, promptLists=[], connections=[], outputs=[], results=[],
                outputStale=False, hasProcessed=False, threshold=.25, artifactThreshold=DEFAULT_ARTIFACT_THRESHOLD,
                mode='Source', graphZoom=1, graphX=0, graphY=0)


def select_layer(doc, layer_id):
    layers = [layer for layer in doc['layers'] if layer.get('kind') != 'group'
              and (layer_id is None or layer['id'] == layer_id)]
    if len(layers) != 1:
        raise ValueError('Choose one layer_id returned by list_mask_layers.')
    return layers[0]


@server.tool()
def list_mask_layers(source_path: str) -> list[ProjectLayer]:
    """List initial images and working pieces, with IDs, sizes, and canvas offsets."""
    with tempfile.TemporaryDirectory(prefix='cuttr-layers-') as directory:
        engine = Engine(directory)
        doc = read_source(engine, source_path)
        engine.organize_initial_images(doc)
        return [describe_layer(layer) for layer in doc['layers'] if layer.get('kind') != 'group']


ShapeKind = Literal['outline_shape', 'fill_shape', 'reconstruction', 'outline', 'filler']


def vertex_frame(layer, shape, attachment_id):
    if shape != 'reconstruction':
        return layer.get('layerOutline' if shape in ('outline','outline_shape') else 'fillerOutline'), layer
    matches = [p for p in layer.get('reconstructions', []) if attachment_id is None or p['id']==attachment_id]
    if len(matches) != 1:
        raise ValueError('Choose a reconstruction attachment_id from list_mask_layers.')
    patch = matches[0]
    effect = next((f for f in patch['effects'] if f['kind']=='reconstruction'), None)
    return effect['shape'] if effect else None, patch


@server.tool()
def list_layer_vertices(source_path: str, layer_id: str, shape: ShapeKind = 'outline_shape',
                        bounds: tuple[float, float, float, float] | None = None, attachment_id: str | None = None) -> list[LayerVertex]:
    """List existing anchors and handles in document pixels, for outline_shape, fill_shape or reconstruction, optionally inside document bounds."""
    with tempfile.TemporaryDirectory(prefix='cuttr-vertices-') as directory:
        layer = select_layer(read_source(Engine(directory), source_path), layer_id)
        geometry, frame = vertex_frame(layer, shape, attachment_id)
        if not geometry:
            raise ValueError(f'This layer has no {shape}.')
        result = []
        for contour, loop in enumerate(geometry['contours']):
            for index, v in enumerate(loop['vertices']):
                x, y = frame['left'] + v['x'], frame['top'] + v['y']
                if bounds and not (bounds[0] <= x <= bounds[2] and bounds[1] <= y <= bounds[3]):
                    continue
                result.append(dict(id=v['id'], x=x, y=y, contour=contour, index=index,
                                   incoming=(frame['left'] + v['inX'], frame['top'] + v['inY']),
                                   outgoing=(frame['left'] + v['outX'], frame['top'] + v['outY'])))
        return result


@server.tool()
def move_layer_vertices(source_path: str, output_dir: str, layer_id: str, vertices: list[VertexPosition],
                        shape: ShapeKind = 'outline_shape', attachment_id: str | None = None) -> CopyResult:
    """Move anchors by stable ID to absolute document pixel coordinates in a new .cuttr copy.

    Get IDs with list_layer_vertices. Both tangent handles follow their anchor.
    Use outline_shape for a stitched cut boundary or fill_shape for independent underpaint geometry.
    """
    destination = existing_output_dir(output_dir)
    if not vertices or len({v['id'] for v in vertices}) != len(vertices):
        raise ValueError('Provide at least one vertex and use each ID once.')
    with tempfile.TemporaryDirectory(prefix='cuttr-move-') as directory:
        engine = Engine(directory)
        doc = read_source(engine, source_path)
        layer = select_layer(doc, layer_id)
        geometry, frame = vertex_frame(layer, shape, attachment_id)
        if layer.get('isInitialImage') or not layer.get('vectorSource') or not geometry:
            raise ValueError(f'Choose a working layer with an existing {shape}.')
        anchors = {v['id']: v for loop in geometry['contours'] for v in loop['vertices']}
        if any(position['id'] not in anchors for position in vertices):
            raise ValueError('A vertex ID does not belong to this shape.')
        junction_moves = {}
        for position in vertices:
            vertex = anchors[position['id']]
            point = position['x'], position['y']
            if shape in ('outline','outline_shape') and (junction := vertex.get('junctionId')):
                if junction_moves.setdefault(junction, point) != point:
                    raise ValueError('Give all incidences of a shared anchor the same position.')
            else:
                move_anchor(frame, vertex, point)
        if junction_moves:
            for vertex in anchors.values():
                if (point := junction_moves.get(vertex.get('junctionId'))) is not None:
                    move_anchor(frame, vertex, point)
        geometry['edited'] = True
        geometry['transferredSpans'] = []
        if shape in ('outline','outline_shape'):
            engine.edit_workspace_outline(doc, layer_id)
        else:
            engine.update_workspace_cuts(doc, {layer_id})
        path = save_new_project(engine, doc, destination, 'cuttr-vertices-')
        return dict(path=path, layer=describe_layer(layer))


class PrimitiveResult(TypedDict):
    path: str
    layer_id: str
    anchor_id: str


@server.tool()
def edit_fill_shape_primitive(source_path: str, output_dir: str, layer_id: str,
                              kind: Literal['circle','rectangle','rounded_square','delete'],
                              bounds: tuple[float,float,float,float] | None = None,
                              anchor_id: str | None = None) -> PrimitiveResult:
    """Insert a closed, editable contour inside document bounds (left, top, right, bottom).
    Circles and rounded squares fit centrally inside the box. Delete one contour by any of its
    current anchor IDs. Use list_layer_vertices and move_layer_vertices to reshape it."""
    from fill_primitives import edit_primitive
    dest = existing_output_dir(output_dir)
    with tempfile.TemporaryDirectory(prefix='cuttr-shape-') as directory:
        engine = Engine(directory)
        doc = read_source(engine, source_path)
        anchor = edit_primitive(engine, doc, layer_id, kind, bounds, anchor_id)
        return dict(path=save_new_project(engine, doc, dest, 'cuttr-shape-'), layer_id=layer_id, anchor_id=anchor)


@server.tool()
def list_layer_folders(source_path: str) -> list[ProjectFolder]:
    """List folders and their parent IDs in a saved local project."""
    with tempfile.TemporaryDirectory(prefix='cuttr-folders-') as directory:
        engine = Engine(directory)
        doc = read_source(engine, source_path)
        engine.organize_initial_images(doc)
        return [dict(id=folder['id'], name=folder['name'], parent_folder_id=folder.get('parentFolderId'))
                for folder in doc.get('layerFolders', []) if folder['scope'] == 'Source']


@server.tool()
def create_layer_folder(source_path: str, output_dir: str, name: str, layer_ids: list[str] | None = None,
                        parent_folder_id: str | None = None) -> FolderResult:
    """Create a named folder in a new editable project copy. Optionally move listed layers into it.

    Pass absolute local paths and IDs from list_mask_layers. For an empty folder,
    omit layer_ids. Use parent_folder_id from list_layer_folders to create a
    subfolder. Use the returned .cuttr path to continue editing.
    """
    destination = existing_output_dir(output_dir)
    with tempfile.TemporaryDirectory(prefix='cuttr-folder-') as directory:
        engine = Engine(directory)
        doc = engine.open_layer_workspace(read_source(engine, source_path))
        folder = engine.create_workspace_folder(doc, name, layer_ids or [], parent_folder_id)
        path = save_new_project(engine, doc, destination, 'cuttr-folder-')
        return dict(path=path, folder_id=folder['id'], name=folder['name'], layer_ids=layer_ids or [],
                    parent_folder_id=parent_folder_id)


@server.tool()
def merge_layer_islands(source_path: str, output_dir: str, layer_ids: list[str], name: str) -> CopyResult:
    """Merge disconnected sibling Divide layers into one named editable layer in a new project copy.

    Supply IDs from list_mask_layers for pieces in the same folder and pixel-source parent.
    The merged outline retains its stitched edges. The former pieces become latent.
    """
    destination = existing_output_dir(output_dir)
    with tempfile.TemporaryDirectory(prefix='cuttr-merge-') as work:
        engine = Engine(work)
        doc = engine.open_layer_workspace(read_source(engine, source_path))
        merged = engine.merge_workspace_islands(doc, layer_ids, name)
        return dict(path=save_new_project(engine, doc, destination, 'cuttr-merge-'), layer=describe_layer(merged))


@server.tool()
def snapshot_reconstruction(source_path: str, output_dir: str, layer_id: str, attachment_id: str,
                            effect_id: str, use_effect_mask: bool = False) -> SnapshotResult:
    """Save the registered PNG at the selected reconstruction stage and its canvas bounds (L,T,R,B).

    Get IDs from list_mask_layers. Inspect the returned native PNG when preparing a detail mask.
    Add the returned origin to PNG-local crop bounds before extracting. use_effect_mask limits the
    source to the effect's masked output. Use the same setting for extraction.
    """
    destination = existing_output_dir(output_dir)
    with tempfile.TemporaryDirectory(prefix='cuttr-effect-') as work:
        engine = Engine(work)
        doc = read_source(engine, source_path)
        source = dict(layerId=layer_id, attachmentId=attachment_id, effectId=effect_id, useEffectMask=use_effect_mask)
        _, patch, pixels = engine.reconstruction_source(doc, source)
        x, y = patch['left'], patch['top']
        bounds = (x, y, x + pixels.width, y + pixels.height)
        return dict(path=write_png(pixels, destination, 'cuttr-effect-'), bounds=bounds, layer_id=layer_id,
                    selection_bounds=bounds, selection_path=None, confidence=None)


@server.tool()
def extract_from_reconstruction(source_path: str, output_dir: str, layer_id: str, attachment_id: str,
                                effect_id: str, mask_path: str, name: str, use_effect_mask: bool = False,
                                mask_space: Literal['auto','layer','canvas'] = 'auto',
                                mask_bounds: tuple[int,int,int,int] | None = None) -> CopyResult:
    """Create one editable layer linked to this reconstruction effect in a new project copy.

    Use snapshot_reconstruction to inspect the registered image. Supply a white-on-black PNG,
    using layer space for an attachment-sized mask or canvas bounds (L,T,R,B) for a crop.
    The default samples the generated image through this effect's color and lattice adjustments,
    including detail outside its mask. Separate masks create separate layers. The owner keeps its pixels.
    """
    destination, mask = existing_output_dir(output_dir), existing_mask_path(mask_path)
    with tempfile.TemporaryDirectory(prefix='cuttr-extract-') as work:
        engine = Engine(work)
        doc = read_source(engine, source_path)
        source = dict(layerId=layer_id, attachmentId=attachment_id, effectId=effect_id, useEffectMask=use_effect_mask)
        piece = engine.extract_from_reconstruction(doc, source, mask, name, mask_space, mask_bounds)
        return dict(path=save_new_project(engine, doc, destination, 'cuttr-extracted-'), layer=describe_layer(piece))


@server.tool()
def divide_layer(source_path: str, mask_path: str, output_dir: str, layer_id: str, first_name: str,
                 remainder_name: str, mask_space: Literal['auto', 'layer', 'canvas'] = 'auto',
                 mask_bounds: tuple[int, int, int, int] | None = None,
                 island_area_percent: Annotated[float, Field(ge=0, le=100)] | None = None,
                 min_loop_area: Annotated[float, Field(ge=0, le=1000000)] | None = None,
                 split_remainder: bool = True, first_on_top: bool = False,
                 alpha_magnet_px: Annotated[int, Field(ge=0,le=64)] | None = None,
                 outline_expansion_px: Annotated[float, Field(ge=0,le=64)] | None = None) -> DivideResult:
    """Divide a source into two named parts and save a new project.

    Generate the first part's mask from the original native crop. The alpha magnet follows
    aligned source alpha Bézier spans within alpha_magnet_px native pixels. outline_expansion_px
    adds source pixels along the named cut before fitting. Omitted values use Common settings.
    Set either distance to zero to disable that adjustment.
    Register a crop using its canvas mask_bounds. Pixels outside that same mask
    form remainder_name. Keep the named part together. Each surviving remainder island becomes its own editable layer by default.
    For a limb joint, add an elliptical cushion to the continuing segment's native Fill shape
    after division. Match the cut width and check coverage through the intended bend.
    """
    destination = existing_output_dir(output_dir)
    mask = existing_mask_path(mask_path)
    island_area_percent, min_loop_area = divide_cleanup_settings(island_area_percent,min_loop_area)
    with tempfile.TemporaryDirectory(prefix='cuttr-divide-') as directory:
        engine = Engine(directory)
        doc = engine.open_layer_workspace(read_source(engine, source_path))
        counts = []
        pieces = engine.divide_workspace_layer(doc, layer_id, first_name, remainder_name, filename=mask,
                    space=mask_space, bounds=mask_bounds, island_area_percent=island_area_percent,
                    min_loop_area=min_loop_area, split_remainder=split_remainder, island_counts=counts,
                    first_on_top=first_on_top,**cut_options(alpha_magnet_px=alpha_magnet_px,outline_expansion_px=outline_expansion_px))
        path = save_new_project(engine, doc, destination, 'cuttr-divide-')
        return dict(path=path, source_layer_id=layer_id, pieces=[describe_layer(piece) for piece in pieces],
                    remainder_island_count=counts[1])


class ModelPart(TypedDict):
    name: str
    path: str
    bounds: NotRequired[tuple[int,int,int,int]]
    fill_shape: NotRequired[FaceMask]


@server.tool()
def divide_model(source_path: str, output_dir: str, layer_id: str, parts: list[ModelPart],
                 remainder_name: str, remainder_fill_shape: FaceMask | None = None,
                 island_area_percent: Annotated[float, Field(ge=0,le=100)] = 0,
                 min_loop_area: Annotated[float, Field(ge=0,le=1000000)] = 1,
                 joints: list[Joint] | None = None,
                 alpha_magnet_px: Annotated[int, Field(ge=0,le=64)] | None = None,
                 outline_expansion_px: Annotated[float, Field(ge=0,le=64)] | None = None) -> DivideResult:
    """Split one model into named sibling layers in one operation. Supply name and PNG path
    for each part, front to back. Optional bounds register cropped PNGs in canvas coordinates.
    Each output has its own editable fill shape. An optional fill_shape mask extends only that output.
    For articulation, pass joints with both owner names, a cut polyline and cushion depth.
    Each joint adds an independently editable cushion to each owner.
    Unclaimed artwork forms the remainder. Separate its surviving islands automatically."""
    from multi_division import divide_model as divide
    destination = existing_output_dir(output_dir)
    def checked(mask):
        return dict(path=str(existing_mask_path(mask['path'])),bounds=mask.get('bounds'))
    masks = [dict(checked(p),name=p['name'],fillShape=checked(p['fill_shape']) if p.get('fill_shape') else None) for p in parts]
    with tempfile.TemporaryDirectory(prefix='cuttr-model-') as directory:
        engine = Engine(directory)
        doc = engine.open_layer_workspace(read_source(engine,source_path))
        if joints is not None:
            from rig_extraction import articulated_division, validate_body_joints
            plan = dict(parts=parts,remainder=remainder_name,remainder_fill=remainder_fill_shape,
                        joints=joints,articulate_digits=False)
            validate_body_joints(plan)
            ids = articulated_division(engine,doc,layer_id,plan,island_area_percent=island_area_percent,
                                       min_loop_area=min_loop_area,alpha_magnet_px=alpha_magnet_px,outline_expansion_px=outline_expansion_px)
            outputs = [engine.workspace_split_target(doc,key) for key in ids.values()]
            count = len(outputs)-len(parts)
        else:
            outputs,count = divide(engine,doc,layer_id,masks,remainder_name,
                remainder_fill=checked(remainder_fill_shape) if remainder_fill_shape else None,
                island_area_percent=island_area_percent,min_loop_area=min_loop_area,
                **cut_options(multi=True,alpha_magnet_px=alpha_magnet_px,outline_expansion_px=outline_expansion_px))
        path = save_new_project(engine,doc,destination,'cuttr-model-')
        return dict(path=path,source_layer_id=layer_id,pieces=[describe_layer(p) for p in outputs],remainder_island_count=count)


def divide_cleanup_settings(island_area_percent, min_loop_area):
    prefs = app_preferences()
    def preference(key, default, maximum):
        value = prefs.get(key, default)
        return value if type(value) in (float,int) and 0 <= value <= maximum else default
    return (preference('IslandAreaPercent',5,100) if island_area_percent is None else island_area_percent,
            preference('MinimumLoopArea',16,1000000) if min_loop_area is None else min_loop_area)


@server.tool()
def set_layer_fill_shape(
    source_path: str,
    output_dir: str,
    layer_id: str,
    mask_path: str | None = None,
    mask_bounds: tuple[int, int, int, int] | None = None,
    occluder_layer_id: str | None = None,
    enabled: bool = True,
    curve_tolerance: Annotated[float, Field(ge=.1, le=8)] | None = None,
    curve_max_span: Annotated[int, Field(ge=8, le=256)] | None = None,
    full_silhouette: bool | None = None,
    sampling_radius: Annotated[int, Field(ge=1, le=128)] | None = None,
    donor_inset: Annotated[int, Field(ge=0, le=64)] | None = None,
    distance_blur: Annotated[int, Field(ge=0, le=300)] | None = None,
    cross_blur: Annotated[int, Field(ge=0, le=128)] | None = None,
) -> CopyResult:
    """Set an optional editable fill shape curve and save a new project.

    With no PNG, the fill shape starts as a copy of the outline shape. With a PNG,
    supply a layer- or canvas-sized mask, or register a crop with mask_bounds.
    Fill shape extends colors from visible pixels on the layer's Bézier outline. Choose a direct
    dependent layer as an occluder to fill where it overlaps the parent. The
    occluder retains its original source pixels. To reconstruct a scalp, infer
    a bald head silhouette from a registered Head snapshot using image
    generation, then supply that mask, its snapshot bounds, and the Hair ID.
    New artwork fill shapes use the full silhouette by default. This clips the parent
    to that footprint. Set full_silhouette=false to preserve art outside it.
    Set enabled=false to remove
    the fill shape and render the original cut again.
    For a smooth inferred silhouette, curve_tolerance and curve_max_span can
    fit a mask with fewer anchors without changing the project's tracing settings.
    sampling_radius blends nearby outline samples (default 21 px). donor_inset
    excludes samples near the occluder (default 9 px). For a full silhouette
    over transparent gaps it also repaints the exposed fringe from farther
    inside the cut. distance_blur scales distance-dependent blur (default 20%).
    cross_blur blends seams where colors from different borders meet. Its radius
    ranges from 0 (off, the default) to 128 source pixels. Settings alone keep
    the current fill shape geometry and occluder.
    """
    destination = existing_output_dir(output_dir)
    if mask_path is None and mask_bounds is not None:
        raise ValueError('Supply a PNG mask when setting mask_bounds.')
    if (curve_tolerance is not None or curve_max_span is not None) and (not enabled or mask_path is None):
        raise ValueError('Curve fitting applies to an enabled fill shape with a PNG mask.')
    mask = existing_mask_path(mask_path) if mask_path is not None else None
    with tempfile.TemporaryDirectory(prefix='cuttr-filler-') as directory:
        engine = Engine(directory)
        doc = read_source(engine, source_path)
        if not doc.get('layerWorkspace'):
            engine.open_layer_workspace(doc)
        settings={k:v for k,v in [('samplingRadius',sampling_radius),('donorInset',donor_inset),
                                  ('distanceBlur',distance_blur),('crossBlur',cross_blur)] if v is not None}
        if settings:
            owner=engine.workspace_split_target(doc,layer_id)
            owner['fillerSettings']=(owner.get('fillerSettings') or {}) | settings
            if mask is None and occluder_layer_id is None:
                occluder_layer_id=owner.get('fillOccluderId')
        layer = engine.set_workspace_filler(doc, layer_id, mask, mask_bounds, occluder_layer_id, enabled,
                                           curve_tolerance, curve_max_span, full_silhouette)
        path = save_new_project(engine, doc, destination, 'cuttr-filler-')
        return dict(path=path, layer=describe_layer(layer))


# Existing clients can continue calling the old tool name and signature.
set_layer_filler = set_layer_fill_shape
server.tool(name='set_layer_filler',description='Compatibility alias for set_layer_fill_shape.')(set_layer_fill_shape)


@server.tool()
def refine_cast_shadow_mask(source_path: str, receiver_id: str, guide_path: str, output_dir: str,
                            lit_rgb: tuple[int, int, int], shade_rgb: tuple[int, int, int],
                            guide_bounds: tuple[int, int, int, int] | None = None,
                            search_radius_px: Annotated[int, Field(ge=1, le=512)] = 48,
                            extra_seeds: list[tuple[int, int]] | None = None) -> str:
    """Snap a registered shadow guide to painted colors near the receiver's covering layer.

    Sample lit_rgb and shade_rgb on the same material in the original artwork. Guide bounds
    and optional extra search seeds are in document pixels. Returns a receiver-sized PNG.
    """
    destination = existing_output_dir(output_dir)
    with tempfile.TemporaryDirectory(prefix='cuttr-shadow-guide-') as directory:
        engine = Engine(directory)
        doc = read_source(engine, source_path)
        receiver = select_layer(doc, receiver_id)
        if not receiver.get('fillOccluderId'):
            raise ValueError('Assign the covering layer on the receiver first.')
        caster = select_layer(doc, receiver['fillOccluderId'])
        guide, _ = engine.read_workspace_mask(doc, receiver, existing_mask_path(guide_path),
                                              'Shadow guide', 'auto', guide_bounds)
        seeds = np.array(guide) >= 128
        x, y = receiver['left'], receiver['top']
        for px, py in extra_seeds or []:
            if not (0 <= px-x < guide.width and 0 <= py-y < guide.height):
                raise ValueError('Place search seeds inside the receiver frame.')
            seeds[py-y, px-x] = True
        if not seeds.any():
            raise ValueError('Supply a guide or seed that intersects the receiver.')
        frame = (x, y, *guide.size)
        cover = np.asarray(engine.projected_outline(caster, 'layerOutline', frame))
        raw, _ = engine.workspace_source_pixels(doc, receiver, frame)
        with Image.open(engine.path(receiver['image'])) as opened:
            raw.putalpha(opened.getchannel('A'))
        result = refine_shadow_evidence(raw, seeds, cover, dict(litRgb=lit_rgb, shadeRgb=shade_rgb), search_radius_px)
        if not result.getbbox():
            raise ValueError('No matching painted shadow was found in the search area.')
        return write_png(result, destination, 'cuttr-shadow-mask-')


@server.tool()
def separate_cast_shadow(source_path: str, receiver_id: str, mask_path: str, output_dir: str, name: str,
                         lit_rgb: tuple[int, int, int], shade_rgb: tuple[int, int, int],
                         mask_bounds: tuple[int, int, int, int] | None = None) -> CopyResult:
    """Lift visible shadow paint from a receiver into a separate editable overlay in a new project.

    Use a registered mask of the visible paint and two RGB samples from that material.
    Its fill shape starts from the receiver's scalp and extends under its assigned occluder.
    Edit the shadow outline or fill shape with move_layer_vertices or set_layer_fill_shape.
    """
    destination = existing_output_dir(output_dir)
    with tempfile.TemporaryDirectory(prefix='cuttr-shadow-') as directory:
        engine = Engine(directory)
        doc = read_source(engine, source_path)
        layer = engine.separate_workspace_shadow(doc, receiver_id, name, existing_mask_path(mask_path), mask_bounds,
                                                 dict(litRgb=list(lit_rgb), shadeRgb=list(shade_rgb)))
        path = save_new_project(engine, doc, destination, 'cuttr-shadow-')
        return dict(path=path, layer=describe_layer(layer))


@server.tool()
def prepare_fill_shape_reconstruction(source_path: str, layer_id: str, output_dir: str,
                                fill_shape_color: str | None = None, *, filler_color: str | None = None) -> ReconstructionGuide:
    """Save an isolated native-resolution layer snapshot and registered ImageGen fill shape guide."""
    destination = existing_output_dir(output_dir)
    with tempfile.TemporaryDirectory(prefix='cuttr-fill-') as work:
        engine = Engine(work)
        doc = read_source(engine, source_path)
        layer = select_layer(doc, layer_id)
        isolated, coverage = reconstruction_inputs(engine, doc, layer)
        color = fill_shape_color or filler_color or app_preferences().get('ReconstructionColor', '#FF00FF')
        return dict(snapshot=write_png(isolated, destination, 'isolated-'),
                    guide=write_png(guide_image(isolated, coverage, color), destination, 'fill-guide-'),
                    registration=registration(layer, isolated, coverage), size=isolated.size,
                    origin=(layer['left'], layer['top']), color=color)

prepare_fill_reconstruction = prepare_fill_shape_reconstruction
server.tool(name='prepare_fill_reconstruction',description='Compatibility alias for prepare_fill_shape_reconstruction.')(prepare_fill_shape_reconstruction)


def app_preferences():
    root = os.environ.get('LOCALAPPDATA')
    if root:
        try:
            data = json.loads((Path(root) / 'Cuttr/preferences.json').read_text(encoding='utf-8-sig'))
            return data if isinstance(data, dict) else {}
        except (OSError, ValueError):
            pass
    return {}


def reconstruction_inputs(engine, doc, layer):
    if layer.get('isInitialImage') or not layer.get('vectorSource') or not layer.get('fillerOutline'):
        raise ValueError('Select a working layer with a fill shape.')
    _, coverage = engine.render_workspace_piece(doc, layer, stages=True)
    if not coverage.getbbox():
        raise ValueError('No missing or occluded pixels inside this fill shape.')
    with Image.open(engine.path(layer['image'])) as opened:
        return opened.convert('RGBA'), coverage


@server.tool()
def attach_fill_shape_reconstruction(source_path: str, layer_id: str, generated_path: str, output_dir: str,
                               guide_registration: str, outline_px: int | None = None,
                               feather_px: int | None = None, scale_to_guide: bool = False) -> ReconstructionResult:
    """Embed the complete generated PNG with an editable reconstruction effect. Set scale_to_guide only for a proportionally resized registered frame."""
    destination = existing_output_dir(output_dir)
    prefs = app_preferences()
    with tempfile.TemporaryDirectory(prefix='cuttr-fill-') as work:
        engine = Engine(work)
        doc = read_source(engine, source_path)
        layer = select_layer(doc, layer_id)
        isolated, coverage = reconstruction_inputs(engine, doc, layer)
        if guide_registration != registration(layer, isolated, coverage):
            raise ValueError('The layer changed since the guide was captured. Prepare a new guide.')
        with Image.open(existing_mask_path(generated_path)) as opened:
            if opened.format != 'PNG':
                raise ValueError('Choose a generated PNG.')
            if opened.size != isolated.size and (not scale_to_guide or
                    abs(opened.width/opened.height*isolated.height-isolated.width)>2):
                raise ValueError('Register the complete generated frame to the guide first.')
            patch = opened.convert('RGBA')
            if not patch.getbbox():
                raise ValueError('The generated reconstruction is empty.')
        effect = reconstruction_effect(layer_id, coverage,
            prefs.get('ReconstructionOutline', 2) if outline_px is None else outline_px,
            prefs.get('ReconstructionFeather', 2) if feather_px is None else feather_px, **engine.curve_options(doc))
        attachment = dict(image=engine.png(patch, 'reconstructions'), id=uuid.uuid4().hex,
                          left=layer['left'], top=layer['top'], width=isolated.width, height=isolated.height,
                          pixelWidth=patch.width, pixelHeight=patch.height, visible=True, effects=[effect])
        layer.setdefault('reconstructions', []).append(attachment)
        from layer_recipe import record_effect, target
        record_effect(doc['recipeSteps'], target(attachment, 'reconstruction',
            f"{layer['name']} / Reconstruction {len(layer['reconstructions'])}",layer_id), effect, 0, attachment)
        engine.update_workspace_cuts(doc, {layer_id})
        return dict(path=save_new_project(engine, doc, destination, 'cuttr-reconstructed-'),
                    owner=layer_id, bounds=(attachment['left'], attachment['top'], isolated.width, isolated.height))

attach_fill_reconstruction = attach_fill_shape_reconstruction
server.tool(name='attach_fill_reconstruction',description='Compatibility alias for attach_fill_shape_reconstruction.')(attach_fill_shape_reconstruction)


@server.tool()
def create_mask(
    source_path: str,
    output_dir: str,
    prompt: str | None = None,
    selection_path: str | None = None,
    layer_id: str | None = None,
    processing: Literal['raw', 'bezier'] = 'raw',
    extension_px: Annotated[float, Field(ge=0, le=MAX_RADIUS)] | None = None,
    threshold: Annotated[float, Field(ge=0.01, le=0.99)] | None = None,
) -> MaskResult:
    """Create a layer-sized grayscale PNG in an existing output directory. Use absolute local paths.

    Supply one short SAM text prompt OR a layer-sized grayscale PNG selection (white selects).
    Use list_mask_layers to choose a layer in a multi-layer PSD or Cuttr project.
    Raw returns the binary evidence. Bezier applies Cuttr's selection cleanup, full outline
    extension (default 6 px), Bezier tracing and antialiased rasterization on the layer canvas.
    Set extension_px to 0 for tracing alone. Threshold sets SAM confidence (project value or 0.25).
    The result includes the new path, bounds and canvas offset. Empty selections produce a black PNG.
    """
    if (prompt is None) == (selection_path is None):
        raise ValueError('Supply exactly one of prompt and selection_path.')
    if prompt is not None:
        prompt = ' '.join(prompt.split())
        if not prompt:
            raise ValueError('Supply a nonempty prompt.')
        require_sam_acceptance()
    elif threshold is not None:
        raise ValueError('threshold applies to SAM prompts only.')
    if processing == 'raw' and extension_px is not None:
        raise ValueError('Choose bezier processing to set extension_px.')
    destination = existing_output_dir(output_dir)
    radius = (6 if extension_px is None else extension_px) if processing == 'bezier' else 0
    with mask_session() as engine:
        doc = read_source(engine, source_path)
        layer = select_layer(doc, layer_id)
        size = (layer['width'], layer['height'])
        confidence = None
        alpha = None
        if processing == 'bezier' or prompt is not None:
            rgba, rejected, _, _ = engine.clean_source(doc, layer)
            alpha = rgba[:, :, 3].copy()
            alpha[rejected] = 0
        evidence = dict(prompt=prompt or 'selection', cacheKey='mcp')
        if selection_path is not None:
            path = Path(selection_path)
            if not path.is_absolute():
                raise ValueError('selection_path must be absolute.')
            with Image.open(path) as selection:
                if selection.format != 'PNG' or selection.mode not in ('1', 'L') or selection.size != size:
                    raise ValueError('Supply a layer-sized black-and-white or 8-bit grayscale PNG selection.')
                mask = selection.convert('L').point(lambda value: 255 if value >= 128 else 0)
            if processing == 'bezier':
                evidence['rawMask'] = engine.png(mask, 'evidence')
        else:
            mask = Image.new('L', size)
            confidence = 0.0
            if alpha.any():
                import torch
                with GPU_LOCK, torch.inference_mode():
                    engine.load_model(engine.sam_resolution(doc))
                    engine.validate_prompt_lengths([prompt])
                    acquisition_layer = engine.filtered_layer(layer, rgba, rejected)
                    cutoff = doc.get('threshold', 0.25) if threshold is None else threshold
                    evidence.update(engine.acquire_mask(acquisition_layer, prompt, cutoff, 'mcp'))
                confidence = evidence['confidence']
                if processing == 'raw' and evidence.get('rawMask'):
                    with Image.open(engine.path(evidence['rawMask'])) as raw:
                        mask = raw.copy()
        if processing == 'bezier':
            curves, _ = engine.source_prompt_regions(doc, layer, evidence, alpha, [], outline=radius)
            mask = Image.new('L', size)
            for region in curves:
                mask = ImageChops.lighter(mask, rasterize(region, size))
        path = write_png(mask, destination, 'cuttr-mask-')
        return dict(path=path, processing=processing, extension_px=radius,
                    layer_id=layer['id'], left=layer['left'], top=layer['top'],
                    width=size[0], height=size[1], bounds=mask.getbbox(), confidence=confidence)


@server.tool()
def inspect_layer_split(
    source_path: str, output_dir: str, moving_layer_id: str, retained_layer_id: str,
    bounds: tuple[int, int, int, int] | None = None,
    pivot: tuple[float, float] | None = None,
    swing_degrees: Annotated[float, Field(gt=0, le=180)] = 15,
    coverage_bounds: tuple[int, int, int, int] | None = None,
) -> Annotated[CallToolResult, dict[str, object]]:
    """Review a saved split without opening the editor. Choose two direct outputs by ID.

    Returns a PNG sheet and native pixel counts for the immediate split in document stack
    order, including hidden outputs for isolation. Bounds are document left, top, right,
    bottom (exclusive). Compare the source and split at rest, hide the moving piece, and
    inspect the retained Fill shape and Outline shape anchors. A document-space pivot adds
    counterclockwise and clockwise swing previews. Use coverage_bounds for a small joint area
    that should stay filled. The report counts pixels below alpha 128 there for each pose.
    At rest, lost/gained coverage uses alpha 128; RGB changes exceed 8 in any channel where
    both images have coverage. Counts describe the chosen bounds and can include intentional edits.
    """
    from split_review import render_review
    destination = existing_output_dir(output_dir)
    with tempfile.TemporaryDirectory(prefix='cuttr-review-') as directory:
        engine = Engine(directory)
        doc = read_source(engine, source_path)
        sheet, report = render_review(engine, doc, moving_layer_id, retained_layer_id,
                                      bounds, pivot, swing_degrees, coverage_bounds)
    path = write_png(sheet, destination, 'cuttr-split-review-')
    report['path'] = path
    content = [TextContent(type='text', text=json.dumps(report)),
               ImageContent(type='image', mimeType='image/png', data=base64.b64encode(Path(path).read_bytes()).decode('ascii'))]
    return CallToolResult(content=content, structuredContent=report)


@server.tool()
def snapshot_region(
    source_path: str,
    output_dir: str,
    layer_id: str | None = None,
    prompt: str | None = None,
    bounds: tuple[int, int, int, int] | None = None,
    padding_px: Annotated[int, Field(ge=0, le=2048)] = 32,
    threshold: Annotated[float, Field(ge=0.01, le=0.99)] | None = None,
) -> Annotated[CallToolResult, SnapshotResult]:
    """Inspect an area at native pixel resolution. Use a short SAM prompt or explicit canvas bounds.

    Bounds are left, top, right, bottom with exclusive right and bottom edges.
    The saved PNG is cropped from the original layer and retains its exact pixels.
    The response includes the crop's canvas bounds and an inline preview when
    the file fits. A SAM prompt also returns its preliminary layer-sized mask
    and confidence. Pass tighter canvas bounds to inspect a smaller detail.
    """
    destination = existing_output_dir(output_dir)
    if (prompt is None) == (bounds is None):
        raise ValueError('Supply exactly one of prompt or bounds.')
    if bounds is not None and (bounds[2] <= bounds[0] or bounds[3] <= bounds[1]):
        raise ValueError('Bounds must have positive width and height.')
    if threshold is not None and prompt is None:
        raise ValueError('threshold applies to SAM prompts only.')
    with tempfile.TemporaryDirectory(prefix='cuttr-snapshot-') as directory:
        engine = Engine(directory)
        doc = read_source(engine, source_path)
        layer = select_layer(doc, layer_id)
        lx, ly = layer['left'], layer['top']
        selection_path = None
        confidence = None
        if prompt is not None:
            selection = create_mask(source_path, output_dir, prompt=prompt, layer_id=layer['id'], threshold=threshold)
            if selection['bounds'] is None:
                Path(selection['path']).unlink(missing_ok=True)
                raise ValueError('SAM did not find the requested region.')
            x1, y1, x2, y2 = selection['bounds']
            bounds = (lx + x1, ly + y1, lx + x2, ly + y2)
            selection_path = selection['path']
            confidence = selection['confidence']
        x1, y1, x2, y2 = bounds
        clipped = (max(0, x1 - lx), max(0, y1 - ly),
                   min(layer['width'], x2 - lx), min(layer['height'], y2 - ly))
        if clipped[2] <= clipped[0] or clipped[3] <= clipped[1]:
            raise ValueError('The selected area does not intersect this layer.')
        local = (max(0, clipped[0] - padding_px), max(0, clipped[1] - padding_px),
                 min(layer['width'], clipped[2] + padding_px), min(layer['height'], clipped[3] + padding_px))
        with Image.open(engine.path(layer['image'])) as original:
            path = Path(write_png(original.crop(local), destination, 'cuttr-snapshot-'))
    result = dict(path=str(path), layer_id=layer['id'],
                  bounds=(local[0] + lx, local[1] + ly, local[2] + lx, local[3] + ly),
                  selection_bounds=bounds, selection_path=selection_path, confidence=confidence)
    content = [TextContent(type='text', text=json.dumps(result))]
    if path.stat().st_size <= 5 * 1024**2:
        content.append(ImageContent(type='image', mimeType='image/png', data=base64.b64encode(path.read_bytes()).decode('ascii')))
    return CallToolResult(content=content, structuredContent=result)


if __name__ == '__main__':
    import sys
    if sys.argv[1:] in (['help'], ['--help'], ['-h']):
        print(command_help())
    else:
        server.run(transport='stdio')
