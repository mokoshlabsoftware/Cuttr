"""Local JSON-lines worker for PSD import, SAM 3 masks, and portable projects."""
from __future__ import annotations

import copy
from collections import OrderedDict, deque
import gc
import hashlib
import json
import os
from extraction_settings import cut_options, recorded_options
from pathlib import Path, PurePosixPath
import queue
import shutil
import sys
import tempfile
import threading
import time
import traceback
import uuid
import zipfile

os.environ['HF_HUB_OFFLINE'] = '1'
os.environ['TRANSFORMERS_OFFLINE'] = '1'
os.environ['HF_HUB_DISABLE_TELEMETRY'] = '1'
os.environ['HF_HUB_DISABLE_PROGRESS_BARS'] = '1'

from layer_paint import paint_assets
from PIL import Image, ImageChops
import numpy as np
from psd_tools import PSDImage
from psd_tools.api.layers import Group, PixelLayer
from psd_tools.constants import BlendMode
from outline import adjusted_mask, settings_for, validate_radius
from regions import trace_region, rasterize, antialias_owned, validate_regions, transfer_spans, region_bounds
from region_editing import RegionEditing
from region_progress import RegionProgress
from region_relax import settings as collapse_settings, VERSION as COLLAPSE_VERSION
from region_fit_live import live_settings, FitControl
from regions import shared_coverage
from region_expand import validate_radius as validate_region_outline
from gpu_budget import gpu_stage, GPU_LOCK
from layer_names import ascii_layer_name, normalize_layer_names
from layer_workspace import LayerWorkspace
from cut_jobs import CutJobQueue
from psd_export import ExportPSD, export_settings, prepare_masked_layer, rejection_mask
from separation import island_name, island_regions, largest_alpha_island, merge_duplicate_islands, ownership_order, remove_artifact_islands

ROOT = Path(__file__).resolve().parents[1]
MAX_PROJECT_MANIFEST_BYTES = 512 * 1024**2
MAX_PROJECT_ARCHIVE_BYTES = 8 * 1024**3
BODY = ['left leg', 'right leg', 'hips', 'torso', 'left foot', 'right foot',
        'right arm', 'right forearm', 'left arm', 'left forearm', 'left hand', 'right hand']
HEAD = ['left eye', 'right eye', 'face', 'hair', 'cat ears']
SAM_RESOLUTIONS = (336, 672, 1008, 1344, 1680)
DEFAULT_SAM_RESOLUTION = 1008
DEFAULT_ARTIFACT_THRESHOLD = 100


def region_outline_option(request):
    radius = (request.get('options') or {}).get('regionOutline', 0)
    validate_region_outline(radius)
    return radius


def bounds_text(bounds):
    if bounds is None:
        return '-'
    return '[' + ','.join(f'{v:.4g}' for v in bounds) + ']'


def atomic_json(path, value):
    path = Path(path)
    temporary = path.with_name(path.name + '.tmp')
    temporary.write_text(json.dumps(value, ensure_ascii=False, indent=2), encoding='utf-8')
    os.replace(temporary, path)


def clean_prompts(text):
    result = []
    seen = set()
    for line in text.splitlines():
        prompt = ' '.join(line.split())
        if prompt and prompt.casefold() not in seen:
            result.append(prompt)
            seen.add(prompt.casefold())
    return result


class Engine(RegionEditing, LayerWorkspace):
    def __init__(self, directory, progress=lambda *args: None):
        self.directory = Path(directory).resolve()
        self.directory.mkdir(parents=True, exist_ok=True)
        self.progress = progress
        self.output_progress = None
        self.region_progress = None
        self.cut_jobs = None
        self.model = None
        self.processor = None
        self.model_resolution = None
        self.cache = {}
        self.preview_cache = OrderedDict()
        self.vision_key = None
        self.vision = None
        self.preview_source_key = None
        self.preview_source = None

    @staticmethod
    def sam_resolution(doc):
        resolution = doc.get('samResolution', DEFAULT_SAM_RESOLUTION)
        if type(resolution) is not int or resolution not in SAM_RESOLUTIONS:
            choices = ', '.join(map(str, SAM_RESOLUTIONS))
            raise ValueError(f'SAM 3 resolution must be one of: {choices}.')
        return resolution

    def path(self, relative):
        # Use one portable spelling; reject Windows ADS, drive names and aliases.
        if (not isinstance(relative, str) or not relative or '\\' in relative or ':' in relative
                or any(p in ('', '.', '..') or p.endswith((' ', '.')) for p in relative.split('/'))
                or PurePosixPath(relative).is_absolute()):
            raise ValueError('Invalid project asset path.')
        reserved = {'con', 'prn', 'aux', 'nul'} | {f'{prefix}{n}' for prefix in ('com', 'lpt') for n in range(1, 10)}
        if any(p.split('.')[0].casefold() in reserved or any(ord(c) < 32 or c in '<>"|?*' for c in p) for p in relative.split('/')):
            raise ValueError('Invalid project asset filename.')
        path = (self.directory / relative).resolve()
        if not path.is_relative_to(self.directory):
            raise ValueError('Project asset path leaves the project folder.')
        return path

    def png(self, image, category):
        relative = f'{category}/{uuid.uuid4().hex}.png'
        path = self.path(relative)
        path.parent.mkdir(parents=True, exist_ok=True)
        image.save(path, compress_level=3)
        return relative

    def source_layer(self, image, layer_id, name, kind='pixel', left=0, top=0, visible=True, parent_id=None, index=0):
        asset = self.png(image, 'source')
        thumb = image.copy()
        thumb.thumbnail((160, 160))
        return dict(id=layer_id, name=ascii_layer_name(name), kind=kind, image=asset,
                    thumbnail=self.png(thumb, 'thumbs'), left=left, top=top,
                    width=image.width, height=image.height, visible=visible, cut=False,
                    hasPixels=image.getbbox() is not None, parentId=parent_id, x=600.0,
                    y=60.0 + index * 170, fingerprint=hashlib.sha256(self.path(asset).read_bytes()).hexdigest())

    def import_image(self, filename, name):
        self.progress('Reading PNG image', 0, 3)
        with Image.open(filename, formats=['PNG']) as source:
            if max(source.size) > 30000:
                raise ValueError('Images must be at most 30,000 pixels on each side.')
            image = source.convert('RGBA')
        self.progress('Preparing source pixels', 1, 3)
        layer = self.source_layer(image, f'layer-{uuid.uuid4().hex}', name)
        layer['isImportedImage'] = True
        self.progress(f'Tracing layer outline / {name}', 2, 3)
        layer['layerOutline'] = self.layer_outline(layer, {}, image=image)
        return layer

    def import_psd(self, filename):
        self.progress('Reading Photoshop document', 0, 1)
        psd = PSDImage.open(filename)
        if psd.width > 30000 or psd.height > 30000:
            raise ValueError('PSD export supports dimensions up to 30,000 pixels. Resize this document first.')
        layers = []
        all_layers = list(psd.descendants())
        for i, layer in enumerate(all_layers):
            self.progress(f'Importing {layer.name}', i, len(all_layers))
            # A layer is evaluated independently, including its own pixel/vector mask.
            image = None
            if layer.width > 0 and layer.height > 0:
                if layer.kind == 'pixel' and not layer.has_mask() and not layer.has_vector_mask() and not layer.has_effects() and not layer.clipping:
                    # Compositing can round antialiased RGB/alpha values. Plain
                    # raster layers are decoded directly for exact pixel fidelity.
                    image = layer.topil()
                    if image is not None and layer.opacity != 255:
                        image = image.convert('RGBA')
                        image.putalpha(image.getchannel('A').point(lambda a: round(a * layer.opacity / 255)))
                else:
                    image = layer.composite(layer_filter=lambda child: child is layer or child.visible)
            if image is None:
                image = Image.new('RGBA', (1, 1))
            parent_id = f'layer-{all_layers.index(layer.parent)}' if layer.parent in all_layers else None
            layers.append(self.source_layer(image.convert('RGBA'), f'layer-{i}', layer.name,
                                            layer.kind, layer.left, layer.top, layer.visible, parent_id, i))
        self.cache = {}
        doc = dict(version=1, name=Path(filename).stem, sourceName=Path(filename).name,
                    width=psd.width, height=psd.height, layers=layers, promptLists=[], connections=[],
                    outputs=[], results=[], outputStale=False, hasProcessed=False, threshold=0.25,
                    samResolution=DEFAULT_SAM_RESOLUTION,
                    maskOutline=2.0, maskFeather=1.0,
                    exportWithMask=True, maskRing=100,
                    artifactThreshold=DEFAULT_ARTIFACT_THRESHOLD, minIslandAlpha=4, capHoles=False,
                    mode='Source', graphZoom=1.0, graphX=0.0, graphY=0.0)
        if any(l.is_group() or l.blend_mode != BlendMode.NORMAL or l.clipping or l.kind != 'pixel'
               or l.has_mask() or l.has_vector_mask() or l.has_effects() for l in all_layers):
            relative = f'original/{uuid.uuid4().hex}.psd'
            self.path(relative).parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(filename, self.path(relative))
            doc['sourcePsd'] = relative
            self.progress('Compositing source document', 0, 0)
            doc['sourcePreview'] = self.png(psd.composite(layer_filter=lambda l: l.visible).convert('RGBA'), 'previews')
        return doc

    def preview(self, doc):
        self.validate(doc)
        if not doc.get('sourcePsd'):
            raise ValueError('This project does not require PSD compositing.')
        self.progress('Compositing source layer visibility', 0, 1)
        psd = PSDImage.open(self.path(doc['sourcePsd']))
        layers = list(psd.descendants())
        psd_layers = [layer for layer in doc['layers'] if not layer.get('isImportedImage')]
        if len(layers) != len(psd_layers):
            raise ValueError('Source PSD does not match the project layers.')
        for original, layer in zip(layers, psd_layers):
            folder = next((f for f in doc.get('layerFolders', []) if f['id'] == layer.get('folderId')), None)
            original.visible = layer['visible'] and (folder is None or folder['visible'])
        return dict(image=self.png(psd.composite(layer_filter=lambda l: l.visible).convert('RGBA'), 'previews'))

    def validate(self, doc, allow_unrendered=False):
        if not isinstance(doc, dict):
            raise ValueError('Invalid project manifest.')
        collapse_settings(doc)
        live_settings(doc)
        if doc.get('version') != 1:
            raise ValueError('This project version is not supported. Use a compatible version of Cuttr.')
        if type(doc.get('layerWorkspace', False)) is not bool:
            raise ValueError('Invalid layer workspace flag.')
        if not all(type(doc.get(k)) is int and 1 <= doc[k] <= 30000 for k in ('width', 'height')):
            raise ValueError('Invalid project canvas size.')
        self.sam_resolution(doc)
        if bool(doc.get('sourcePsd')) != bool(doc.get('sourcePreview')):
            raise ValueError('Incomplete source preview assets.')
        if doc.get('sourcePsd'):
            self.path(doc['sourcePsd'])
            self.path(doc['sourcePreview'])
        for field in ('layers', 'promptLists', 'connections', 'outputs', 'results'):
            if not isinstance(doc.get(field), list) or not all(isinstance(entry, dict) for entry in doc[field]):
                raise ValueError(f'Invalid project field: {field}')
        for entry in doc['layers'] + doc['promptLists']:
            if not isinstance(entry.get('id'), str) or not entry['id'] or not isinstance(entry.get('name'), str):
                raise ValueError('Invalid node identity or name.')
        ids = [x['id'] for x in doc['layers'] + doc['promptLists']]
        if len(ids) != len(set(ids)):
            raise ValueError('Duplicate node identifiers in project.')
        layer_ids = {x['id'] for x in doc['layers']}
        if type(doc.get('splitIslands', True)) is not bool:
            raise ValueError('Invalid island splitting setting.')
        if type(doc.get('capHoles', False)) is not bool:
            raise ValueError('Invalid cap holes setting.')
        export_settings(doc)
        validate_radius(doc.get('maskOutline', 0))
        validate_radius(doc.get('maskFeather', 0))
        if type(doc.get('artifactThreshold', 0)) is not int or not 0 <= doc.get('artifactThreshold', 0) <= 1000000:
            raise ValueError('Artifact threshold must be a whole number from 0 to 1000000 pixels.')
        minimum_alpha = doc.get('minIslandAlpha', 4)
        if type(minimum_alpha) not in (int, float) or not np.isfinite(minimum_alpha) or not 0 <= minimum_alpha <= 100:
            raise ValueError('Minimum island alpha must be a number from 0 to 100 percent.')
        adjustments = doc.get('maskAdjustments', [])
        if not isinstance(adjustments, list):
            raise ValueError('Invalid per-part mask adjustments.')
        adjustment_ids = set()
        for setting in adjustments:
            if (not isinstance(setting, dict) or setting.get('layerId') not in layer_ids
                    or not isinstance(setting.get('prompt'), str) or not setting['prompt'].strip()):
                raise ValueError('Invalid per-part mask adjustment.')
            if setting.get('cutId') is not None and (not isinstance(setting['cutId'], str) or not setting['cutId']):
                raise ValueError('Invalid per-cut mask adjustment identity.')
            identity = (setting['layerId'], setting['prompt'].casefold(), setting.get('cutId'))
            if identity in adjustment_ids:
                raise ValueError('Duplicate per-part mask adjustment.')
            adjustment_ids.add(identity)
            validate_radius(setting.get('maskOutline'))
            validate_radius(setting.get('maskFeather'))
        prompt_ids = {x['id'] for x in doc['promptLists']}
        folders = doc.get('layerFolders', [])
        stack = doc.get('stackOrder')
        if stack is not None and (not isinstance(stack, list) or
                any(not isinstance(key, str) or not key for key in stack) or len(set(stack)) != len(stack)):
            raise ValueError('Invalid layer stack order.')
        from layer_effects import validate_effects
        for folder in folders if isinstance(folders, list) else []:
            if isinstance(folder, dict):
                validate_effects(folder.get('effects', []))
        if not isinstance(folders, list) or not all(isinstance(f, dict) for f in folders):
            raise ValueError('Invalid layer folders.')
        folder_ids = set()
        for folder in folders:
            if not isinstance(folder.get('id'), str) or not folder['id'] or folder['id'] in folder_ids or folder['id'] in ids:
                raise ValueError('Invalid folder identity.')
            if not isinstance(folder.get('name'), str) or folder.get('scope') not in ('Source', 'Output') or type(folder.get('visible')) is not bool:
                raise ValueError('Invalid layer folder.')
            if folder['scope'] == 'Output' and folder.get('sourceLayerId') not in layer_ids:
                raise ValueError('Folder references a missing source layer.')
            folder_ids.add(folder['id'])
        folders_by_id = {folder['id']: folder for folder in folders}
        originals = [f for f in folders if f.get('isInitialImages')]
        if len(originals) > 1 or any(f.get('parentFolderId') or f['scope'] != 'Source' for f in originals):
            raise ValueError('Initial images require one top-level source folder.')
        for folder in folders:
            parent_id = folder.get('parentFolderId')
            if originals and parent_id == originals[0]['id']:
                raise ValueError('The initial images folder is reserved for source artwork.')
            visited = {folder['id']}
            while parent_id is not None:
                parent = folders_by_id.get(parent_id) if isinstance(parent_id, str) else None
                if parent is None or parent_id in visited or folder['scope'] != 'Source' or parent['scope'] != 'Source':
                    raise ValueError('Invalid layer folder hierarchy.')
                visited.add(parent_id)
                parent_id = parent.get('parentFolderId')
        for entry in doc['layers'] + doc['results'] + doc['outputs']:
            if not entry.get('folderId'):
                continue
            folder_id = entry['folderId']
            folder = folders_by_id.get(folder_id) if isinstance(folder_id, str) else None
            is_source = entry in doc['layers']
            if folder is None or folder['scope'] != ('Source' if is_source else 'Output'):
                raise ValueError('Layer references an invalid folder.')
            if is_source and entry.get('parentId') is not None:
                raise ValueError('Only top-level PSD layers can be moved into a custom folder.')
            if not is_source and folder['sourceLayerId'] != entry['layerId']:
                raise ValueError('Output folders must remain inside their source character folder.')
        for link in doc['connections']:
            if link['layerId'] not in layer_ids or link['promptListId'] not in prompt_ids:
                raise ValueError('A project connection references a missing node.')
        if any(len({c['promptListId'] for c in doc['connections'] if c['layerId'] == layer}) > 1 for layer in layer_ids):
            raise ValueError('A layer can have only one attached prompt node.')
        validate_regions(doc.get('sourceRegions', []), layer_ids)
        self.curve_options(doc)
        validate_regions(doc.get('partRegions', []), layer_ids)
        part_ids = set()
        for region in doc.get('partRegions', []):
            if not isinstance(region.get('partId'), str) or not region['partId'] or region['partId'] in part_ids:
                raise ValueError('Invalid part region identity.')
            part_ids.add(region['partId'])
            if region.get('rawMask'): self.path(region['rawMask'])
        region_keys = set()
        for region in doc.get('sourceRegions', []):
            identity = (region['layerId'], region.get('isAlpha', False), region['prompt'].casefold(), region.get('islandKey'))
            if identity in region_keys: raise ValueError('Duplicate source region for one prompt.')
            region_keys.add(identity)
            if region.get('rawMask'): self.path(region['rawMask'])
        for result in doc['results'] + doc['outputs']:
            merged = result.get('mergedIds')
            if merged is not None and (not isinstance(merged, list) or len(merged) < 2 or
                    len(merged) != len(set(merged)) or result.get('id') not in merged or
                    not all(isinstance(value, str) and value for value in merged)):
                raise ValueError('Invalid merged output identity.')
            if result.get('region') is not None:
                validate_regions([result['region']], {result['layerId']})
        if type(doc.get('threshold')) not in (int, float) or not 0.01 <= doc['threshold'] <= 0.99:
            raise ValueError('Confidence threshold must be between 0.01 and 0.99.')
        for layer in doc['layers'] + doc['promptLists']:
            for key in ('x', 'y'):
                if not isinstance(layer[key], (int, float)) or not np.isfinite(layer[key]) or abs(layer[key]) > 1e7:
                    raise ValueError('Invalid node position.')
        for key in ('graphZoom', 'graphX', 'graphY'):
            if not isinstance(doc.get(key), (int, float)) or not np.isfinite(doc[key]) or abs(doc[key]) > 1e7:
                raise ValueError('Invalid graph viewport.')
        if not .15 <= doc['graphZoom'] <= 2.5:
            raise ValueError('Invalid graph zoom.')
        by_id = {layer['id']: layer for layer in doc['layers']}
        from merge_dependencies import validate as validate_merge_dependencies
        from common_area import validate as validate_common_area
        validate_merge_dependencies(by_id)
        for layer in doc['layers']:
            validate_common_area(layer)
            if type(layer.get('isImportedImage', False)) is not bool or (layer.get('isImportedImage') and
                    (layer['kind'] != 'pixel' or layer.get('parentId') is not None)):
                raise ValueError('Invalid imported image layer.')
            if not isinstance(layer.get('fingerprint'), str) or len(layer['fingerprint']) != 64:
                raise ValueError('Invalid source fingerprint.')
            for key in ('left', 'top', 'width', 'height'):
                if type(layer[key]) is not int or abs(layer[key]) > 300000:
                    raise ValueError('Invalid layer bounds.')
            if layer['width'] < 1 or layer['height'] < 1:
                raise ValueError('Invalid layer dimensions.')
            vector = layer.get('vectorSource')
            attachments = layer.get('reconstructions', [])
            if not isinstance(attachments, list) or len(attachments)>256 or (attachments and not vector):
                raise ValueError('Invalid reconstruction attachments.')
            for paint in paint_assets(layer):
                self.path(paint['image'])
            validate_effects(layer.get('effects', []))
            if layer.get('effectSourceImage'):
                self.path(layer['effectSourceImage'])
            if layer.get('baseArtOriginal'):
                self.path(layer['baseArtOriginal'])
            for patch in attachments:
                if (not isinstance(patch, dict) or any(type(patch.get(k)) is not int or
                        abs(patch[k]) > 300000 for k in ('left','top','width','height')) or
                        not all(0 < patch[k] <= 30000 for k in ('width','height'))):
                    raise ValueError('Invalid reconstruction bounds.')
                self.path(patch.get('image'))
                validate_effects(patch.get('effects', []), attachment=True)
                for effect in patch.get('effects', []):
                    if effect.get('kind') == 'reconstruction':
                        validate_regions([effect['shape']], {layer['id']})
                        if not effect['shape']['id'].startswith('reconstruction:'):
                            raise ValueError('Invalid reconstruction curve identity.')
            if layer.get('isInitialImage') and (not originals or vector or layer.get('fillerOutline') or
                                                 (layer.get('layerOutline') or {}).get('edited') or
                                                 (layer.get('layerOutline') or {}).get('pushPull')):
                raise ValueError('Initial images must retain their original pixels and outline.')
            if not (allow_unrendered and vector and 'image' not in layer and 'thumbnail' not in layer):
                self.path(layer['image'])
                self.path(layer['thumbnail'])
            for field, prefix in (('layerOutline', 'outline:'), ('fillerOutline', 'filler:')):
                if (outline := layer.get(field)) is not None:
                    validate_regions([outline], {layer['id']})
                    if outline['id'] != prefix + layer['id'] or not outline.get('isAlpha') or outline.get('isRejected'):
                        raise ValueError('Invalid layer outline.')
            for backing in (layer.get('backing'), vector):
                if backing is None:
                    continue
                if (not isinstance(backing, dict) or
                        any(type(backing.get(k)) is not int or abs(backing[k]) > 300000 for k in ('left', 'top', 'width', 'height')) or
                        any(backing[d] < 1 for d in ('width','height'))):
                    raise ValueError('Invalid layer backing bounds.')
                for k,d in (('left','width'),('top','height')):
                    lo,hi = backing[k],backing[k]+backing[d]
                    if vector:
                        # The backing is registered donor evidence. Underpaint and
                        # hand retouches can extend its rendered frame onto the canvas.
                        lo,hi = min(lo,0),max(hi,doc[d])
                    if not lo <= layer[k] <= layer[k]+layer[d] <= hi:
                        raise ValueError('Invalid layer backing bounds.')
                self.path(backing['image'])
            if vector is not None:
                clips = layer.get('vectorClips', [])
                if not layer.get('layerOutline') or not isinstance(clips, list) or len(clips) > 256:
                    raise ValueError('Invalid curve-driven layer.')
                for clip in clips:
                    if (not isinstance(clip, dict) or not isinstance(clip.get('region'), dict)
                            or any(type(clip.get(k)) is not int or abs(clip[k]) > 300000 for k in ('left', 'top'))
                            or not isinstance(clip['region'].get('layerId'), str)):
                        raise ValueError('Invalid inherited curve boundary.')
                    validate_regions([clip['region']], {clip['region']['layerId']})
                for field in ('vectorOwnership', 'vectorOwnershipReference', 'vectorExclusion', 'browCutout'):
                    if layer.get(field) is not None:
                        validate_regions([layer[field]], {layer['id']})
                if layer.get('divideTrace') is not None:
                    from divide_topology import validate_trace
                    validate_trace(layer['divideTrace'])
            if layer.get('fillerOutline') and not vector:
                raise ValueError('An underpaint curve requires a curve-driven layer.')
            settings = layer.get('fillerSettings')
            if settings is not None and (not isinstance(settings, dict) or type(settings.get('sampleInterior', False)) is not bool or any(
                    type(settings.get(key, low)) is not int or not low <= settings.get(key, low) <= high
                    for key, low, high in [('samplingRadius', 1, 128), ('donorInset', 0, 64),
                                           ('distanceBlur', 0, 300), ('crossBlur', 0, 128)])):
                raise ValueError('Invalid procedural fill shape settings.')
            if type(layer.get('fillerIsSilhouette', False)) is not bool or (
                    layer.get('fillerIsSilhouette') and not layer.get('fillerOutline')):
                raise ValueError('A complete fill shape silhouette requires a fill shape.')
            visited = {layer['id']}
            parent = layer.get('parentId')
            while parent is not None:
                if parent not in by_id or parent in visited or by_id[parent]['kind'] != 'group':
                    raise ValueError('Invalid source layer hierarchy.')
                visited.add(parent)
                parent = by_id[parent].get('parentId')
            visited = {layer['id']}
            parent = layer.get('vectorParentId')
            if parent is not None and not vector:
                raise ValueError('A source dependency requires a curve-driven layer.')
            while parent is not None:
                if not isinstance(parent, str) or parent not in by_id or parent in visited or by_id[parent]['kind'] == 'group':
                    raise ValueError('Invalid layer pixel dependency.')
                visited.add(parent)
                parent = by_id[parent].get('vectorParentId')
            occluder = layer.get('fillOccluderId')
            if (settings := layer.get('castShadow')) is not None:
                from cast_shadow import shadow_paint
                if (not isinstance(settings, dict) or not layer.get('vectorParentId') or not vector or
                        not layer.get('vectorOwnershipReference') or any(
                            not isinstance(settings.get(key), list) or len(settings[key]) != 3 or
                            any(type(v) is not int for v in settings[key]) for key in ('litRgb', 'shadeRgb'))
                        or occluder or layer.get('fillerIsSilhouette')):
                    raise ValueError('Invalid cast shadow settings.')
                shadow_paint(settings)
            if occluder is not None and (not isinstance(occluder, str) or occluder not in by_id or
                                         by_id[occluder].get('vectorParentId') != layer['id'] or by_id[occluder].get('castShadow') or
                                         not layer.get('fillerOutline')):
                raise ValueError('An underpaint occluder must be a direct dependent layer.')
        for node in doc['promptLists']:
            if not isinstance(node['text'], str) or len(node['text']) > 100000:
                raise ValueError('Prompt list is too large.')
        results = {}
        raw_selections = {}
        for result in doc['results']:
            if type(result.get('isUnlabeled', False)) is not bool:
                raise ValueError('Invalid unlabeled result.')
            if result.get('isUnlabeled') and (result.get('prompt') != 'unlabeled' or
                    result.get('status') not in ('Ready', 'Artifact', 'Shared') or result.get('rawMask') or result.get('islandKey')):
                raise ValueError('Invalid unlabeled result.')
            key, island = result.get('cacheKey'), result.get('islandKey')
            if (not isinstance(key, str) or len(key) != 64 or
                    any(c not in '0123456789abcdef' for c in key) or
                    result.get('id') != (key + ':island:' + island if isinstance(island, str) else key)):
                raise ValueError('Invalid mask cache identity.')
            if island is not None and (not isinstance(island, str) or len(island) != 64 or
                    any(c not in '0123456789abcdef' for c in island) or not result.get('rawMask') or
                    type(result.get('islandCount')) is not int or not 2 <= result['islandCount'] <= 8 or
                    type(result.get('islandIndex')) is not int or not 1 <= result['islandIndex'] <= result['islandCount'] or
                    not isinstance(result.get('displayName'), str) or not result['displayName']):
                raise ValueError('Invalid island identity.')
            evidence = (result.get('layerId'), result.get('prompt'), result.get('rawMask'))
            if key in raw_selections and raw_selections[key] != evidence:
                raise ValueError('Conflicting raw masks for one prompt.')
            raw_selections[key] = evidence
            if type(result.get('confidence')) not in (int, float) or not 0 <= result['confidence'] <= 1:
                raise ValueError('Invalid mask confidence.')
            if result['id'] in results or result['layerId'] not in layer_ids:
                raise ValueError('Invalid output layer reference.')
            results[result['id']] = result
            if result['status'] not in ('Ready', 'No mask', 'Shared', 'Artifact') or not isinstance(result['prompt'], str):
                raise ValueError('Invalid mask result.')
            if result.get('rawMask'):
                self.path(result['rawMask'])
            if result['status'] == 'Shared' and not result.get('isUnlabeled') and not result.get('rawMask'):
                raise ValueError('A shared result must retain its original mask.')
            if result['status'] == 'Artifact' and not result.get('isUnlabeled') and not result.get('rawMask'):
                raise ValueError('An artifact result must retain its original mask.')
            for field in ('originalPixels', 'removedPixels'):
                if type(result.get(field, 0)) is not int or result.get(field, 0) < 0:
                    raise ValueError('Invalid separation pixel count.')
            if result.get('removedPixels', 0) > result.get('originalPixels', 0):
                raise ValueError('Invalid separation pixel count.')
            if result['status'] == 'Ready':
                self.path(result['image'])
                self.path(result['mask'])
                if result.get('ownershipMask'):
                    self.path(result['ownershipMask'])
                for key in ('left', 'top', 'width', 'height'):
                    if type(result[key]) is not int or abs(result[key]) > 300000:
                        raise ValueError('Invalid output bounds.')
                if result['width'] < 1 or result['height'] < 1:
                    raise ValueError('Invalid output dimensions.')
            elif result.get('image') or result.get('mask'):
                raise ValueError('An empty result cannot contain cut images.')
            outline = result.get('outlineData')
            if outline is not None:
                if not isinstance(outline, dict) or result['status'] != 'Ready':
                    raise ValueError('Invalid prepared outline data.')
                for field in ('image', 'mask', 'baseImage', 'baseMask', 'sourceImage'):
                    self.path(outline.get(field))
                for field in ('left', 'top', 'width', 'height', 'sourceLeft', 'sourceTop'):
                    if type(outline.get(field)) is not int or abs(outline[field]) > 300000:
                        raise ValueError('Invalid outline bounds.')
                if outline['width'] < 1 or outline['height'] < 1:
                    raise ValueError('Invalid outline dimensions.')
                validate_radius(outline.get('outline'))
                validate_radius(outline.get('feather'))
        output_ids = set()
        for output in doc['outputs']:
            result = results.get(output['id'])
            if result is None or result['status'] != 'Ready' or output['id'] in output_ids:
                raise ValueError('Invalid output collection.')
            if any(output.get(k) != result.get(k) for k in ('image', 'mask', 'rawMask', 'ownershipMask', 'layerId', 'prompt', 'left', 'top', 'width', 'height', 'cacheKey', 'folderId', 'islandKey', 'islandIndex', 'islandCount', 'displayName', 'isUnlabeled', 'mergedIds', 'outlineData', 'region')):
                raise ValueError('Output does not match its selection result.')
            output_ids.add(output['id'])
        if output_ids != {r['id'] for r in doc['results'] if r['status'] == 'Ready'}:
            raise ValueError('Project is missing a cut layer.')

    def desired(self, doc):
        self.validate(doc)
        resolution = self.sam_resolution(doc)
        nodes = {node['id']: node for node in doc['promptLists']}
        jobs = []
        for layer in doc['layers']:
            if not layer['cut'] or not layer['hasPixels']:
                continue
            _, rejected, _, _ = self.clean_source(doc, layer)
            cleanup_key = ([hashlib.sha256(np.packbits(rejected).tobytes()).hexdigest()]
                           if rejected.any() else [])
            lines = []
            for link in doc['connections']:
                if link['layerId'] == layer['id']:
                    lines.extend(clean_prompts(nodes[link['promptListId']]['text']))
            for prompt in clean_prompts('\n'.join(lines)):
                # Preserve the established 1008 cache identity so existing projects
                # do not regenerate their standard-resolution masks. Other sizes get
                # their own namespace and can safely coexist in the worker cache.
                model_key = ['sam3-bf16-union-v2'] if resolution == DEFAULT_SAM_RESOLUTION else [resolution, 'sam3-bf16-union-v3']
                key = hashlib.sha256(json.dumps([layer['id'], layer['fingerprint'], layer['left'], layer['top'], prompt.casefold(),
                    doc['threshold'], *model_key, *cleanup_key], separators=(',', ':')).encode()).hexdigest()
                jobs.append((layer, prompt, key))
        return jobs

    def load_model(self, resolution=DEFAULT_SAM_RESOLUTION):
        if resolution not in SAM_RESOLUTIONS:
            raise ValueError('Unsupported SAM 3 resolution.')
        if (self.model is not None and self.processor is not None and
                (self.model_resolution or DEFAULT_SAM_RESOLUTION) == resolution):
            self.model_resolution = resolution
            return
        self.progress(f'Loading local SAM 3 at {resolution} x {resolution}', 0, 1)
        import torch
        from transformers import Sam3Config, Sam3Model, Sam3Processor
        if not torch.cuda.is_available():
            raise RuntimeError('CUDA is unavailable. Run scripts/setup-python.ps1 and check the NVIDIA driver.')
        self.dtype = torch.bfloat16 if torch.cuda.is_bf16_supported() else torch.float16
        with GPU_LOCK:
            # A different input size needs new fixed rotary-position buffers.
            # Release the resident model first so switching never requires room
            # for two copies of the checkpoint.
            self.model = None
            self.processor = None
            self.model_resolution = None
            self.vision = None
            self.vision_key = None
            gc.collect()
            torch.cuda.empty_cache()
            model = None
            try:
                config = Sam3Config.from_pretrained(str(ROOT / 'sam3'), local_files_only=True)
                config.image_size = resolution
                processor = Sam3Processor.from_pretrained(str(ROOT / 'sam3'), local_files_only=True)
                processor.image_processor.size = dict(height=resolution, width=resolution)
                processor.target_size = resolution
                with gpu_stage(f'Loading SAM 3 at {resolution} x {resolution}'):
                    model = Sam3Model.from_pretrained(str(ROOT / 'sam3'), config=config, local_files_only=True,
                        dtype=self.dtype, attn_implementation='sdpa').eval().to('cuda')
            except Exception:
                del model
                gc.collect()
                torch.cuda.empty_cache()
                raise
            self.processor, self.model, self.model_resolution = processor, model, resolution

    def cache_valid(self, entry):
        if not isinstance(entry, dict):
            return False
        if entry.get('rawMask') and not self.path(entry['rawMask']).is_file():
            return False
        if entry.get('status') in ('Shared', 'Artifact'):
            return bool(entry.get('rawMask')) and not entry.get('image') and not entry.get('mask')
        if entry.get('status') == 'No mask':
            return not entry.get('image') and not entry.get('mask')
        if entry.get('status') == 'Mask ready':
            return bool(entry.get('rawMask')) and self.path(entry['rawMask']).is_file()
        return (entry.get('status') == 'Ready' and all(entry.get(k) and self.path(entry[k]).is_file()
                for k in ('image', 'mask')))

    def validate_prompt_lengths(self, prompts):
        # SAM 3's text processor pads to 32 tokens. A longer sequence would
        # otherwise fail deep in the model with an opaque tensor-size error.
        for prompt in set(prompts):
            count = len(self.processor.tokenizer(prompt, padding=False, truncation=False)['input_ids'])
            if count > 32:
                raise ValueError(f'Prompt is too long for SAM 3 ({count}/32 tokens): {prompt[:80]}. Use a short body-part description.')

    def separate(self, layers, results, split_islands=True):
        """Give each selected source pixel one owner, retaining raw masks for edits.

        Ownership is scoped to one source layer: separate outfits and original
        PSD layers must never erase one another. All work runs on the CPU.
        """
        counts = dict(sourcePixels=0, assignedPixels=0, unlabeledPixels=0,
                      parentChildCollapses=0, parentChildReassignedPixels=0)
        for layer in layers:
            if not layer['cut'] or not layer['hasPixels']:
                continue
            if self.region_progress: self.region_progress.begin(('separate', layer['id']))
            entries = [r for r in results if r['layerId'] == layer['id'] and
                       (r.get('rawMask') or r.get('mask'))]
            self.progress(f"Separating parts / {layer['name']}", 0, len(entries))
            with Image.open(self.path(layer['image'])) as source:
                source_alpha = np.array(source.getchannel('A'))
                source_size = source.size
            selected = np.zeros(source_alpha.shape, dtype=bool)
            candidates = []
            for entry in entries:
                raw = entry.get('rawMask') or entry['mask']
                with Image.open(self.path(entry.get('_regionMask') or raw)) as mask:
                    if mask.size != source_size:
                        raise ValueError('Selection mask dimensions do not match the source layer.')
                    pixels = (np.asarray(mask.convert('L')) >= 128) & (source_alpha > 0)
                selected |= pixels
                bounds = Image.fromarray(pixels).getbbox()
                entry['rawMask'] = raw
                entry['originalPixels'] = int(np.count_nonzero(pixels))
                entry['removedPixels'] = 0
                # Rebuild from raw evidence even when the last run had no unique
                # pixels. Removing a competing prompt can restore this result.
                entry.update(status='Shared' if bounds else 'No mask', image=None, mask=None,
                             left=0, top=0, width=0, height=0)
                if bounds:
                    x, y, right, bottom = bounds
                    regions = island_regions(pixels) if split_islands else [dict(
                        bounds=(x, y, right-x, bottom-y), pixels=pixels[y:bottom, x:right].copy())]
                    derived = []
                    for index, region in enumerate(regions):
                        part = copy.deepcopy(entry) if len(regions) > 1 else entry
                        if len(regions) > 1:
                            part.update(id=entry['cacheKey'] + ':island:' + region['islandKey'],
                                islandKey=region['islandKey'], islandIndex=index+1, islandCount=len(regions),
                                displayName=island_name(entry['prompt'], index, regions),
                                originalPixels=int(region['pixels'].sum()))
                            derived.append(part)
                        candidates.append(dict(id=part['id'], prompt=part['prompt'],
                            confidence=part['confidence'], entry=part, **region))
                    if derived:
                        position = next(i for i, r in enumerate(results) if r is entry)
                        results[position:position+1] = derived
                del pixels
            collapses = merge_duplicate_islands(candidates) or []
            for collapse in collapses:
                print(f"[selection collapse] {layer['name']}: {collapse['source']} -> "
                      f"{collapse['destination']}; relation={collapse['relation']}; "
                      f"overlap={collapse['overlapPixels']}; IoU={collapse['iou']:.4f}; "
                      f"sourcePixels={collapse['sourcePixels']}; destinationPixels="
                      f"{collapse['destinationPixelsBefore']}->{collapse['destinationPixelsAfter']}; "
                      f"movedPixels={collapse['movedPixels']}", file=sys.stderr)
                if collapse['relation'] == 'parent-child':
                    counts['parentChildCollapses'] += 1
                    counts['parentChildReassignedPixels'] += collapse['movedPixels']
            claimed = np.zeros(source_alpha.shape, dtype=bool)
            owned_candidates = []
            order = ownership_order(candidates)
            for completed, index in enumerate(order, 1):
                candidate = candidates[index]
                entry = candidate['entry']
                x, y, width, height = candidate['bounds']
                region = claimed[y:y+height, x:x+width]
                unique = candidate['pixels'] & ~region
                region |= unique
                entry['removedPixels'] = entry['originalPixels'] - int(np.count_nonzero(unique))
                owned = np.zeros(source_alpha.shape, dtype=bool)
                owned[y:y+height, x:x+width] = unique
                owned_candidates.append((entry, candidate, owned))
                self.progress(f"Separating parts / {layer['name']}", completed, len(candidates))
            # Losing overlap in one cut is allowed only when another cut owns
            # those exact source coordinates. Never silently discard selection.
            if not np.array_equal(claimed, selected):
                raise RuntimeError(f"Pixel preservation failed for {layer['name']}. Previous output was kept.")
            # Named Bezier outlines receive pixels only from the still-unlabeled
            # pool. Raw evidence has already established stable island identity
            # and named-vs-named ownership, so overlapping halos cannot merge
            # islands or steal another selection's original pixels.
            finished_named = np.zeros(source_alpha.shape, dtype=bool)
            for entry in entries:
                for item in entry.get('_outlinedRegionMasks', []):
                    with Image.open(self.path(item['mask'])) as outlined:
                        finished_named |= np.asarray(outlined) >= 128
            if any(entry.get('_outlinedRegionMasks') for entry in entries):
                # Curve fitting is allowed to move a thresholded edge by a
                # pixel. Ownership must follow the final Bezier subtraction,
                # so raw evidence outside every finished curve returns to the
                # unlabeled pool instead of being counted by both sides.
                claimed[:] = False
                for _, _, owned in owned_candidates:
                    owned &= finished_named
                    claimed |= owned
            for entry, candidate, owned in owned_candidates:
                specifications = entry.get('_outlinedRegionMasks', [])
                chosen = [item for item in specifications if candidate.get('islandKey') and
                          item.get('islandKey') == candidate.get('islandKey')]
                if not chosen:
                    chosen = specifications if not candidate.get('islandKey') else []
                for item in chosen:
                    with Image.open(self.path(item['mask'])) as outlined:
                        coverage = (np.asarray(outlined) >= 128) & (source_alpha > 0)
                    added = coverage & ~claimed
                    owned |= added
                    claimed |= added
            # A missing island-key match must never leave a hole in the final
            # named union. Ownership priority is already deterministic here.
            remaining = finished_named & (source_alpha > 0) & ~claimed
            if remaining.any() and owned_candidates:
                # Mutate the NumPy mask, not its immutable containing tuple.
                fallback_owned = owned_candidates[0][2]
                fallback_owned |= remaining
                claimed |= remaining
            for entry, _, owned in owned_candidates:
                mask = Image.fromarray(owned.astype(np.uint8) * 255)
                bounds = mask.getbbox()
                if bounds is None:
                    continue
                entry.update(status='Ready', image=None, mask=self.png(mask, 'masks'),
                    left=layer['left'] + bounds[0], top=layer['top'] + bounds[1],
                    width=bounds[2]-bounds[0], height=bounds[3]-bounds[1])
            remainder = (source_alpha > 0) & ~claimed
            source_pixels = int(np.count_nonzero(source_alpha))
            assigned_pixels = int(np.count_nonzero(claimed))
            unlabeled_pixels = int(np.count_nonzero(remainder))
            if assigned_pixels + unlabeled_pixels != source_pixels:
                raise RuntimeError('Output does not preserve every visible source pixel.')
            counts['sourcePixels'] += source_pixels
            counts['assignedPixels'] += assigned_pixels
            counts['unlabeledPixels'] += unlabeled_pixels
            if unlabeled_pixels:
                key = hashlib.sha256(json.dumps(['unlabeled-v1', layer['id'], layer['fingerprint']]).encode()).hexdigest()
                mask = Image.fromarray(remainder.astype(np.uint8) * 255)
                bounds = mask.getbbox()
                results.append(dict(id=key, cacheKey=key, isUnlabeled=True, layerId=layer['id'],
                    layerName=layer['name'], prompt='unlabeled', displayName='unlabeled',
                    status='Ready', confidence=1.0, visible=True, originalPixels=unlabeled_pixels,
                    removedPixels=0, image=None, mask=self.png(mask, 'masks'),
                    left=layer['left']+bounds[0], top=layer['top']+bounds[1],
                    width=bounds[2]-bounds[0], height=bounds[3]-bounds[1]))
            if self.region_progress:
                self.region_progress.advance()
                self.progress(f"Separating parts / {layer['name']}", len(entries), len(entries))
        return counts

    def remove_artifact_layers(self, results, threshold, counts, rejected_masks=None):
        """Filter entire final layers, after ownership and before edge expansion.

        Masks already intersect visible source alpha. Keep rejected evidence so
        reprocessing with a lower threshold restores it, even after save/load.
        """
        counts.update(artifactLayers=0, artifactPixels=0)
        if threshold == 0:
            return
        for entry in results:
            if entry['status'] != 'Ready':
                continue
            with Image.open(self.path(entry['mask'])) as mask:
                bounds = mask.getbbox()
                pixels = np.asarray(mask.crop(bounds)) > 0
            if largest_alpha_island(pixels) >= threshold:
                continue
            if rejected_masks is not None:
                with Image.open(self.path(entry['mask'])) as mask:
                    rejected_masks[entry['layerId']] |= np.asarray(mask) > 0
            area = int(np.count_nonzero(pixels))
            counts['artifactLayers'] += 1
            counts['artifactPixels'] += area
            counts['unlabeledPixels' if entry.get('isUnlabeled') else 'assignedPixels'] -= area
            entry.update(status='Artifact', image=None, mask=None, left=0, top=0, width=0, height=0)
            entry.pop('outlineData', None)
        if counts['sourcePixels'] != counts['assignedPixels'] + counts['unlabeledPixels'] + counts['artifactPixels']:
            raise RuntimeError('Artifact cleanup pixel accounting failed. Previous output was kept.')

    def render_cuts(self, layers, results, previous=()):
        """Materialize RGB once, only after final masks pass preservation checks."""
        prior = {r['id']: r for r in previous}
        for layer in layers:
            entries = [r for r in results if r['layerId'] == layer['id'] and r['status'] == 'Ready']
            if not entries:
                continue
            with Image.open(self.path(layer['image'])) as original:
                source = original.convert('RGBA')
            source_hash = hashlib.sha256(self.path(layer['image']).read_bytes()).hexdigest()
            for index, entry in enumerate(entries, 1):
                entry['renderHash'] = self.content_hash(dict(version=1, source=source_hash,
                    mask=hashlib.sha256(self.path(entry['mask']).read_bytes()).hexdigest(),
                    bounds=[entry[k] for k in ('left', 'top', 'width', 'height')],
                    offset=[layer['left'], layer['top']]))
                cached = prior.get(entry['id'])
                if (cached and cached.get('renderHash') == entry['renderHash'] and
                        all(cached.get(k) and self.path(cached[k]).is_file() for k in ('image', 'mask'))):
                    entry.update(image=cached['image'], mask=cached['mask'])
                    continue
                self.progress(f"Rendering final cuts / {layer['name']}", index, len(entries))
                x, y = entry['left']-layer['left'], entry['top']-layer['top']
                bounds = (x, y, x+entry['width'], y+entry['height'])
                cut = source.crop(bounds)
                with Image.open(self.path(entry['mask'])) as mask:
                    cut.putalpha(ImageChops.multiply(cut.getchannel('A'), mask.crop(bounds)))
                entry['image'] = self.png(cut, 'cuts')
            source.close()

    @staticmethod
    def merge_component_ids(entry):
        return list(entry.get('mergedIds') or [entry['id']])

    def replace_with_merged_output(self, doc, specification, entries, merged_ids):
        """Replace current cut entries with one union while retaining source evidence."""
        layer = next((item for item in doc['layers'] if item['id'] == specification['layerId']), None)
        if layer is None or not entries or any(item['layerId'] != layer['id'] for item in entries):
            raise ValueError('Merged layers must belong to one source layer.')
        size = (layer['width'], layer['height'])
        combined = Image.new('L', size)
        ownership = np.zeros((layer['height'], layer['width']), dtype=bool)
        for entry in entries:
            with Image.open(self.path(entry['mask'])) as opened:
                mask = opened.convert('L')
                if mask.size != size:
                    raise ValueError('Merged masks must match their source layer.')
                combined = ImageChops.lighter(combined, mask)
            ownership_path = entry.get('ownershipMask') or entry['mask']
            with Image.open(self.path(ownership_path)) as opened:
                if opened.size != size:
                    raise ValueError('Merged ownership masks must match their source layer.')
                ownership |= np.asarray(opened) > 0
        with Image.open(self.path(layer['image'])) as opened:
            source = opened.convert('RGBA')
        alpha = ImageChops.multiply(source.getchannel('A'), combined)
        bounds = alpha.getbbox()
        if bounds is None:
            raise ValueError('Merged layers contain no visible pixels.')
        mask_path = self.png(combined, 'masks')
        ownership_path = self.png(Image.fromarray(ownership.astype(np.uint8) * 255), 'masks')
        cut = source.crop(bounds)
        cut.putalpha(alpha.crop(bounds))
        image_path = self.png(cut, 'cuts')
        source.close()

        merged = copy.deepcopy(specification)
        named = next((item for item in entries if not item.get('isUnlabeled')), None)
        if merged.get('isUnlabeled') and named is not None:
            merged['prompt'] = named['prompt']
            merged['displayName'] = named.get('displayName')
        merged.update(mergedIds=list(merged_ids), status='Ready',
                      isUnlabeled=all(item.get('isUnlabeled', False) for item in entries),
                      image=image_path, mask=mask_path, ownershipMask=ownership_path,
                      left=layer['left'] + bounds[0], top=layer['top'] + bounds[1],
                      width=bounds[2] - bounds[0], height=bounds[3] - bounds[1],
                      originalPixels=sum(item.get('originalPixels', 0) for item in entries),
                      removedPixels=sum(item.get('removedPixels', 0) for item in entries),
                      confidence=max(item.get('confidence', 0) for item in entries),
                      mergedDetections=sum(item.get('mergedDetections', 0) for item in entries))
        merged.pop('outlineData', None)
        merged.pop('region', None)
        merged['renderHash'] = self.content_hash(dict(version=1,
            source=hashlib.sha256(self.path(layer['image']).read_bytes()).hexdigest(),
            mask=hashlib.sha256(self.path(mask_path).read_bytes()).hexdigest(),
            bounds=[merged[key] for key in ('left', 'top', 'width', 'height')]))

        current_ids = {entry['id'] for entry in entries}
        def replace(collection, replaced_ids):
            positions = [index for index, entry in enumerate(collection) if entry['id'] in replaced_ids]
            if not positions:
                raise ValueError('Merged layer is missing its selection result.')
            remaining = [entry for entry in collection if entry['id'] not in replaced_ids]
            remaining.insert(min(positions), copy.deepcopy(merged))
            return remaining
        # Recalculation can turn the retained identity into a Shared or Artifact
        # result while another merge component remains Ready. Replace that stale
        # result as well so the restored merged cut keeps one unique identity.
        doc['results'] = replace(doc['results'], current_ids | {merged['id']})
        doc['outputs'] = replace(doc['outputs'], current_ids)
        doc['maskAdjustments'] = [setting for setting in doc.get('maskAdjustments', [])
                                  if setting.get('cutId') not in merged_ids or setting.get('cutId') == merged['id']]
        return merged

    def restore_output_merges(self, updated, previous):
        specifications = [copy.deepcopy(entry) for entry in previous.get('outputs', [])
                          if len(entry.get('mergedIds') or []) >= 2]
        for specification in specifications:
            merged_ids = specification['mergedIds']
            entries = [entry for entry in updated['outputs']
                       if entry['layerId'] == specification['layerId'] and entry['id'] in merged_ids]
            if not entries:
                continue
            if len(entries) == 1 and entries[0].get('mergedIds') == merged_ids:
                continue
            self.replace_with_merged_output(updated, specification, entries, merged_ids)

    def merge_outputs(self, doc, options):
        self.validate(doc)
        if not doc.get('hasProcessed') or doc.get('outputStale'):
            raise ValueError('Process the current prompt graph before merging layers.')
        if not isinstance(options, dict) or not all(isinstance(options.get(key), str) for key in ('selectedId', 'belowId')):
            raise ValueError('Choose an output layer to merge down.')
        selected = next((entry for entry in doc['outputs'] if entry['id'] == options['selectedId']), None)
        if selected is None:
            raise ValueError('The selected output layer no longer exists.')
        siblings = [entry for entry in doc['outputs']
                    if entry['layerId'] == selected['layerId'] and entry.get('folderId') == selected.get('folderId')]
        index = next((index for index, entry in enumerate(siblings) if entry['id'] == selected['id']), -1)
        if index <= 0 or siblings[index - 1]['id'] != options['belowId']:
            raise ValueError('The selected layer has no layer below it in this folder.')
        below = siblings[index - 1]
        merged_ids = []
        for value in self.merge_component_ids(selected) + self.merge_component_ids(below):
            if value not in merged_ids:
                merged_ids.append(value)
        updated = copy.deepcopy(doc)
        specification = copy.deepcopy(selected)
        specification['mergedIds'] = merged_ids
        specification['visible'] = selected.get('visible', True) or below.get('visible', True)
        self.replace_with_merged_output(updated, specification,
                                        [next(entry for entry in updated['outputs'] if entry['id'] == selected['id']),
                                         next(entry for entry in updated['outputs'] if entry['id'] == below['id'])],
                                        merged_ids)
        updated.setdefault('metrics', {})['masks'] = len(updated['outputs'])
        self.validate(updated)
        return updated

    def vision_for(self, layer):
        """Keep just one source's GPU features; share them with draft previews."""
        key = (layer['fingerprint'], layer['image'])
        if key != self.vision_key or self.vision is None:
            self.vision = None
            self.vision_key = None
            with Image.open(self.path(layer['image'])) as source:
                image = source.convert('RGBA')
            rgb = Image.new('RGB', image.size, 'white')
            rgb.paste(image, mask=image.getchannel('A'))
            self.progress(f"Encoding source / {layer['name']}", 0, 0)
            with gpu_stage(f"Encoding source / {layer['name']}"):
                inputs = self.processor(images=rgb, return_tensors='pt').to('cuda', dtype=self.dtype)
                self.vision = self.model.get_vision_features(pixel_values=inputs.pixel_values)
            self.vision_key = key
        return self.vision

    def acquire_mask(self, layer, prompt, threshold, key, index=0, total=1):
        """Acquire immutable SAM evidence using the loaded model under GPU_LOCK and inference_mode."""
        import torch
        vision = self.vision_for(layer)
        tokens = self.processor(text=prompt, return_tensors='pt').to('cuda')
        self.progress(f"Finding mask / {layer['name']} / {prompt}", index, total)
        with gpu_stage(f"Finding mask / {layer['name']} / {prompt}"):
            prediction = self.model(vision_embeds=vision, **tokens)
        scores = prediction.pred_logits.sigmoid() * prediction.presence_logits.sigmoid()
        scores = scores[0].flatten()
        if not torch.isfinite(scores).all() or not torch.isfinite(prediction.pred_masks).all():
            raise RuntimeError('SAM 3 returned invalid numbers. Try restarting the application.')
        selected = scores >= threshold
        best = float(scores.max().item())
        entry = dict(status='No mask', confidence=best, cacheKey=key,
                     image=None, mask=None, left=0, top=0, width=0, height=0)
        if selected.any():
            # Merge all matching instances at model resolution before CPU resizing.
            # Never allocate a stack of full-resolution masks on the GPU.
            union = prediction.pred_masks[0, selected].float().sigmoid().amax(dim=0).cpu().numpy()
            mask = Image.fromarray((union * 255).astype(np.uint8)).resize((layer['width'], layer['height']), Image.Resampling.BILINEAR)
            mask = mask.point(lambda value: 255 if value >= 128 else 0)
            entry.update(status='Mask ready', rawMask=self.png(mask, 'masks'))
        return entry

    def sam_crop_preview(self, options):
        import torch
        x,y,w,h = (options[k] for k in ('x','y','w','h'))
        prompt = options['prompt'].strip()
        if not prompt or min(w,h)<1 or min(x,y)<0:
            raise ValueError('Choose a search rectangle and enter a prompt.')
        key = (options['image'], x, y, w, h)
        previous = getattr(self, 'sam_preview_crop', None)
        if previous is None or previous[0] != key:
            with Image.open(self.path(options['image'])) as opened:
                if x+w > opened.width or y+h > opened.height:
                    raise ValueError('Search rectangle extends beyond the artwork.')
                src = opened.crop((x, y, x+w, y+h)).convert('RGBA')
            crop = self.source_layer(src, 'preview', options['layerName'])
            self.sam_preview_crop = (key, crop, src.getchannel('A'))
        _, crop, alpha = self.sam_preview_crop
        self.load_model(options['resolution'])
        self.validate_prompt_lengths([prompt])
        with GPU_LOCK, torch.inference_mode():
            result = self.acquire_mask(crop,prompt,options['threshold'],'preview')
        if not result.get('rawMask'):
            return dict(image=None,confidence=result['confidence'])
        with Image.open(self.path(result['rawMask'])) as mask:
            tinted = Image.new('RGBA',mask.size,(255,255,255,255))
            from PIL import ImageChops
            tinted.putalpha(ImageChops.multiply(mask.convert('L'),alpha).point(lambda v:v//2))
        return dict(image=self.png(tinted,'renders'),rawMask=result['rawMask'],confidence=result['confidence'])

    def preview_prompt(self, doc, options):
        """One ephemeral 256px draft. Never publish it into final SAM caches.

        The installed SAM encoder uses its native fixed input size. Savings
        come from reusing evidence/features and skipping source-resolution
        masks, ownership, cut rendering, outlines, and project writes.
        """
        if not isinstance(options, dict) or not isinstance(options.get('prompt'), str):
            raise ValueError('Choose a connected prompt to preview.')
        prompt = ' '.join(options['prompt'].split())
        job = next((j for j in self.desired(doc) if j[0]['id'] == options.get('layerId') and
                    j[1].casefold() == prompt.casefold()), None)
        if job is None:
            raise ValueError('This prompt is not connected to a source marked for cutting.')
        layer, prompt, key = job
        preview_key = self.content_hash([key, doc.get('artifactThreshold', 0), doc.get('minIslandAlpha', 4)])
        if preview_key in self.preview_cache:
            self.preview_cache.move_to_end(preview_key)
            return copy.deepcopy(self.preview_cache[preview_key])
        started = time.monotonic()
        rgba, rejected, _, _ = self.clean_source(doc, layer)
        layer = self.filtered_layer(layer, rgba, rejected)
        alpha = rgba[:, :, 3].copy()
        alpha[rejected] = 0
        source_key = (layer['fingerprint'], layer['image'])
        if source_key != self.preview_source_key:
            with Image.open(self.path(layer['image'])) as source:
                thumbnail = source.convert('RGBA')
                thumbnail.thumbnail((256, 256), Image.Resampling.LANCZOS)
            self.preview_source, self.preview_source_key = thumbnail, source_key
        thumbnail = self.preview_source
        evidence = self.cache.get(key) or next((r for r in doc['results'] if r['cacheKey'] == key and not r.get('isUnlabeled')), None)
        reused = self.cache_valid(evidence)
        mask = Image.new('L', (layer['width'], layer['height']))
        if reused:
            confidence = evidence['confidence']
            raw = evidence.get('rawMask') or evidence.get('mask')
            if raw:
                with Image.open(self.path(raw)) as original:
                    mask = original.convert('L').resize(mask.size, Image.Resampling.BILINEAR)
        elif alpha.any():
            import torch
            self.load_model(self.sam_resolution(doc))
            self.validate_prompt_lengths([prompt])
            with GPU_LOCK, torch.inference_mode():
                vision = self.vision_for(layer)
                tokens = self.processor(text=prompt, return_tensors='pt').to('cuda')
                with gpu_stage(f"Preview / {layer['name']} / {prompt}"):
                    prediction = self.model(vision_embeds=vision, **tokens)
                scores = (prediction.pred_logits.sigmoid() * prediction.presence_logits.sigmoid())[0].flatten()
                if not torch.isfinite(scores).all() or not torch.isfinite(prediction.pred_masks).all():
                    raise RuntimeError('SAM returned invalid preview numbers.')
                confidence = float(scores.max().item())
                selected = scores >= doc['threshold']
                if selected.any():
                    union = prediction.pred_masks[0, selected].float().sigmoid().amax(dim=0).cpu().numpy()
                    mask = Image.fromarray((union * 255).astype(np.uint8)).resize(mask.size, Image.Resampling.BILINEAR)
        else:
            confidence = 0.
        raw_preview = mask.point(lambda value: 255 if value >= 128 else 0).resize(thumbnail.size, Image.Resampling.NEAREST)
        selected_pixels = (np.asarray(mask) >= 128) & (alpha > 0)
        kept, _, _ = remove_artifact_islands(selected_pixels, alpha,
            doc.get('artifactThreshold', 0), doc.get('minIslandAlpha', 4))
        rejected |= selected_pixels & ~kept
        mask = Image.fromarray(kept.astype(np.uint8)*255).resize(thumbnail.size, Image.Resampling.NEAREST)
        mask = mask.point(lambda value: 255 if value >= 128 else 0)
        visible = ImageChops.multiply(thumbnail.getchannel('A'), mask)
        found = visible.getbbox() is not None
        # Highlight the raw selection over a dim source, including context.
        background = Image.new('RGBA', thumbnail.size, '#1b2330')
        background.alpha_composite(thumbnail)
        dim = Image.blend(background, Image.new('RGBA', thumbnail.size, '#1b2330'), .65)
        tint = Image.new('RGBA', thumbnail.size, '#6ddbbc')
        overlay = Image.blend(background, tint, .4)
        preview = Image.composite(overlay, dim, visible)
        rejected_preview = Image.fromarray(rejected.astype(np.uint8)*255).resize(thumbnail.size, Image.Resampling.NEAREST)
        preview = Image.composite(Image.new('RGBA', thumbnail.size, '#ff4050'), preview, rejected_preview)
        result = dict(layerId=layer['id'], prompt=prompt, cacheKey=key, found=found,
            confidence=confidence, reused=reused, width=thumbnail.width, height=thumbnail.height,
            image=self.png(preview, 'node-previews'), mask=self.png(raw_preview, 'node-previews'),
            selectionMask=self.png(visible.point(lambda value: 255 if value > 0 else 0), 'node-previews'),
            seconds=round(time.monotonic()-started, 3))
        self.preview_cache[preview_key] = copy.deepcopy(result)
        while len(self.preview_cache) > 64:
            _, expired = self.preview_cache.popitem(last=False)
            self.discard_preview(expired)
        return result

    def discard_preview(self, entry):
        # These paths are generated solely for ephemeral previews. The UI
        # decodes them into memory before requesting another preview.
        for key in ('image', 'mask', 'selectionMask'):
            try:
                self.path(entry[key]).unlink(missing_ok=True)
            except OSError:
                pass  # Session cleanup also handles a briefly locked image.

    @staticmethod
    def content_hash(value):
        # Normalize numbers so a C# JSON round trip (1.0 -> 1) keeps the hash.
        def normalize(item):
            if isinstance(item, dict): return {k: normalize(v) for k, v in item.items()}
            if isinstance(item, (list, tuple)): return [normalize(v) for v in item]
            if type(item) in (int, float): return float(item)
            return item
        return hashlib.sha256(json.dumps(normalize(value), sort_keys=True, separators=(',', ':')).encode()).hexdigest()

    @staticmethod
    def region_signature(region):
        return dict(id=region.get('id'), cacheKey=region.get('cacheKey'), prompt=region.get('prompt', ''),
            edited=region.get('edited', False), deleted=region.get('deleted', False),
            isAlpha=region.get('isAlpha', False), isUnlabeled=region.get('isUnlabeled', False),
            partId=region.get('partId'), sourceRegionId=region.get('sourceRegionId'),
            collapseVersion=region.get('collapseVersion'),
            collapseEvidenceOwnership=region.get('collapseEvidenceOwnership', False),
            fillGroups=[c.get('fillGroup',0) for c in region.get('contours',[])],
            contours=[[{k: v.get(k, 0) for k in ('id', 'x', 'y', 'inX', 'inY', 'outX', 'outY', 'edgeKind', 'seamId', 'seamReverse', 'junctionId')}
                       for v in c['vertices']] for c in region.get('contours', [])])

    def layer_build_hash(self, doc, layer, region_outline=0):
        nodes = {n['id']: n for n in doc['promptLists']}
        prompts = clean_prompts('\n'.join(nodes[c['promptListId']]['text'] for c in doc['connections'] if c['layerId'] == layer['id']))
        return self.content_hash(dict(version=7, collapseVersion=COLLAPSE_VERSION,
            source=hashlib.sha256(self.path(layer['image']).read_bytes()).hexdigest(),
            bounds=[layer[k] for k in ('left', 'top', 'width', 'height')],
            prompts=prompts, threshold=doc['threshold'], samResolution=self.sam_resolution(doc),
            split=doc.get('splitIslands', True), regionOutline=region_outline,
            capHoles=doc.get('capHoles', False), collapse=collapse_settings(doc),
            cleanup=doc.get('artifactThreshold', 0), minIslandAlpha=doc.get('minIslandAlpha', 4),
            fitting=self.curve_options(doc),
            regions=[self.region_signature(r) for r in doc.get('sourceRegions', []) if r['layerId'] == layer['id']],
            parts=[self.region_signature(r) for r in doc.get('partRegions', []) if r['layerId'] == layer['id']]))

    def process(self, doc, regions_only=False, region_outline=0, saved_regions_only=False):
        validate_region_outline(region_outline)
        if regions_only:
            try:
                self.progress('Counting region work', 0, 0)
                return self.process_all(doc, regions_only, region_outline)
            finally:
                self.region_progress = None
        def report_cuts(message, completed, total):
            self.output_progress = (completed, total)
            self.progress(message, completed, total)
        queue = CutJobQueue(self.directory, report_cuts)
        try:
            self.cut_jobs = queue
            self.output_progress = (0, 0)
            self.progress('Preparing output layers', 0, 0)
            return self.process_output(doc, region_outline, saved_regions_only)
        finally:
            # A failed/cancelled conversion must not leak counters into the next request.
            self.output_progress = None
            self.cut_jobs = None
            queue.close()

    def process_output(self, doc, region_outline=0, saved_regions_only=False):
        self.validate(doc)
        updated = copy.deepcopy(doc)
        updated.update(results=[], outputs=[], outputBuilds={})
        metrics = dict(generated=0, reused=0, requested=0, masks=0, shared=0, removedPixels=0,
                       sourcePixels=0, assignedPixels=0, unlabeledPixels=0, artifactLayers=0,
                       artifactPixels=0, rejectedPixels=0, preOutlineArtifactIslands=0, preOutlineArtifactPixels=0,
                       parentChildCollapses=0, parentChildReassignedPixels=0,
                       peakReservedMiB=0, rebuiltLayers=0, reusedLayers=0)
        for layer in doc['layers']:
            if not layer['cut'] or not layer['hasPixels']: continue
            layer_started = time.monotonic()
            self.progress(f"Preparing output / {layer['name']}", 0, 0)
            previous = doc.get('outputBuilds', {}).get(layer['id'])
            entries = [r for r in doc['results'] if r['layerId'] == layer['id']]
            assets = [r[k] for r in entries for k in ('image', 'mask', 'rawMask', 'ownershipMask') if r.get(k)]
            reusable = (not saved_regions_only and doc.get('hasProcessed') and previous and previous.get('hash') == self.layer_build_hash(doc, layer, region_outline)
                        and all(self.path(a).is_file() for a in assets))
            if reusable:
                result = doc
                counts = copy.deepcopy(previous['metrics'])
                counts.update(generated=0, reused=counts['requested'])
                metrics['reusedLayers'] += 1
            else:
                request = dict(doc)
                for field in ('results', 'outputs', 'sourceRegions', 'partRegions'):
                    request[field] = [r for r in doc.get(field, []) if r['layerId']==layer['id']]
                request = copy.deepcopy(request)
                # Keep the graph and folder references valid, but run pixel work
                # for this source only. Ownership never crosses source layers.
                for source in request['layers']: source['cut'] = source['id'] == layer['id']
                result = (self.output_from_saved_regions(request, region_outline) if saved_regions_only else
                          self.process_all(request, region_outline=region_outline))
                counts = result['metrics']
                for field in ('sourceRegions', 'partRegions'):
                    updated[field] = [r for r in updated.get(field, []) if r['layerId'] != layer['id']]
                    updated[field].extend(copy.deepcopy(r) for r in result.get(field, []) if r['layerId'] == layer['id'])
                metrics['rebuiltLayers'] += 1
            for field in ('results', 'outputs'):
                updated[field].extend(copy.deepcopy(r) for r in result[field] if r['layerId'] == layer['id'])
            if reusable:
                self.queue_cuts(doc, layer, [r for r in entries if r['status']=='Ready'], [], outline_only=True)
            for key in metrics:
                if key in ('rebuiltLayers', 'reusedLayers'): continue
                if key == 'peakReservedMiB': metrics[key] = max(metrics[key], counts.get(key, 0))
                else: metrics[key] += counts.get(key, 0)
            updated['outputBuilds'][layer['id']] = dict(hash=self.layer_build_hash(updated, layer, region_outline), metrics=counts)
            print(f"[output preparation] {layer['name']}: {time.monotonic()-layer_started:.2f}s; "
                  f"reused={bool(reusable)}", file=sys.stderr)
        finished = self.cut_jobs.finish()
        for field in ('results', 'outputs'):
            updated[field] = [dict(copy.deepcopy(finished[r['id']]), visible=r.get('visible', True))
                              if r['id'] in finished else r for r in updated[field]]
        updated['outputs'] = [r for r in updated['outputs'] if r['status']=='Ready']
        for layer_id, build in updated['outputBuilds'].items():
            build['metrics']['masks'] = sum(r['layerId']==layer_id for r in updated['outputs'])
            build['metrics']['shared'] = sum(r['layerId']==layer_id and r['status']=='Shared' for r in updated['results'])
        self.cache.update({r['cacheKey']: copy.deepcopy(r) for r in updated['results'] if not r.get('isUnlabeled')})
        # Names and UI organization are not pixel inputs.
        names = {l['id']: l['name'] for l in doc['layers']}
        for entry in updated['results'] + updated['outputs']:
            entry['layerName'] = names[entry['layerId']]
            if 'layerFolders' in doc: entry.setdefault('folderId', None)
        self.restore_output_merges(updated, doc)
        metrics['masks'] = len(updated['outputs'])
        metrics['shared'] = sum(r['status']=='Shared' for r in updated['results'])
        metrics['coverageVerified'] = metrics['artifactPixels'] == 0
        updated.update(hasProcessed=True, outputStale=False, metrics=metrics)
        self.progress('Output updated', len(updated['outputs']), len(updated['outputs']))
        return updated

    def process_all(self, doc, regions_only=False, region_outline=0):
        import torch
        jobs = self.desired(doc)
        original_layers = doc['layers']
        doc = copy.deepcopy(doc)
        cleanup = {}
        for index, layer in enumerate(doc['layers']):
            if not layer['cut'] or not layer['hasPixels']:
                continue
            rgba, rejected, count, area = self.clean_source(doc, layer)
            cleanup[layer['id']] = (rgba, rejected)
            doc['layers'][index] = self.filtered_layer(layer, rgba, rejected)
            if count:
                self.progress(f"Removing source artifacts / {layer['name']}", 0, 0)
                print(f"[artifact cleanup] {layer['name']}: excluded {count} source islands / {area} pixels before SAM", file=sys.stderr)
        working_layers = {layer['id']: layer for layer in doc['layers']}
        jobs = [(working_layers[layer['id']], prompt, key) for layer, prompt, key in jobs]
        fitting = self.curve_options(doc)
        old_regions = doc.get('sourceRegions', [])
        def matching_regions(layer, prompt, key):
            candidates = [r for r in old_regions if r['layerId'] == layer['id'] and not r.get('isAlpha')
                          and r['prompt'].casefold() == prompt.casefold()]
            if not regions_only:
                return candidates
            if candidates and all(r.get('deleted') and r.get('sourceFingerprint') == layer['fingerprint'] for r in candidates):
                return candidates
            return [r for r in candidates if
                         (r['cacheKey'] == key or r['cacheKey'] == 'manual:'+layer['fingerprint'] or
                          r.get('deleted') and not r.get('islandKey') and r.get('sourceFingerprint') == layer['fingerprint'])]
        def matching_region(layer, prompt, key):
            candidates = matching_regions(layer, prompt, key)
            return next((r for r in candidates if not r.get('deleted')), next(iter(candidates), None))
        # Output consumes the saved calculation until the user explicitly asks
        # for new regions. Keep its original cache key: old masks must never be
        # cached as evidence for a different threshold/resolution/source.
        if not regions_only:
            jobs = [(layer, prompt, previous['cacheKey'] if
                     (previous := matching_region(layer, prompt, key)) and
                     not previous['cacheKey'].startswith('manual:') else key)
                    for layer, prompt, key in jobs]
        # Normal output respects deletion tombstones. An explicit region
        # calculation is a replacement operation, so deleted regions must not
        # suppress the freshly requested SAM result.
        if not regions_only:
            jobs = [(layer, prompt, key) for layer, prompt, key in jobs
                    if not ((group := matching_regions(layer, prompt, key)) and all(r.get('deleted') for r in group))]
        manual_keys = {key for layer, prompt, key in jobs
                       if (r := matching_region(layer, prompt, key)) and
                       (r['cacheKey'].startswith('manual:') or not regions_only and
                        (not r.get('rawMask') or not self.path(r['rawMask']).is_file()))}
        for layer, prompt, key in jobs:
            region = matching_region(layer, prompt, key)
            if not self.cache_valid(self.cache.get(key)) and region and region.get('rawMask') and self.path(region['rawMask']).is_file():
                self.cache[key] = dict(status='Mask ready', rawMask=region['rawMask'], cacheKey=key,
                    confidence=region.get('confidence', 1.0), image=None, mask=None, left=0, top=0, width=0, height=0)
        # A cancelled job restarts the worker. Finished results in the current
        # document remain usable, without requiring the model to regenerate them.
        for result in doc['results']:
            if not result.get('isUnlabeled') and result.get('cacheKey') and result['cacheKey'] not in self.cache:
                self.cache[result['cacheKey']] = copy.deepcopy(result)
        generated, reused = 0, 0
        output, results = [], []
        prior_visibility = {(r['layerId'], r['prompt'].casefold()): r.get('visible', True)
                            for r in doc['results'] + doc['outputs']}
        prior_folders = {(r['layerId'], r['prompt'].casefold()): r.get('folderId') for r in doc['results']}
        missing = {key for _, _, key in jobs if key not in manual_keys and not self.cache_valid(self.cache.get(key))}
        # An entirely rejected source never needs an encoder or a prediction.
        for layer, _, key in jobs:
            rgba, rejected = cleanup[layer['id']]
            if key in missing and not ((rgba[:, :, 3] > 0) & ~rejected).any():
                self.cache[key] = dict(status='No mask', confidence=0., cacheKey=key,
                    image=None, mask=None, left=0, top=0, width=0, height=0)
                missing.discard(key)
        if regions_only:
            layers = [l for l in doc['layers'] if l['cut'] and l['hasPixels']]
            collapse_enabled = collapse_settings(doc)['collapseSharedSpaces']
            self.region_progress = RegionProgress(jobs, layers, missing,
                regions_only == 'editable' or collapse_enabled, finalize_regions=collapse_enabled)
            self.progress('Region work planned', 0, 0)
        if missing:
            if self.region_progress: self.region_progress.begin(('model',))
            self.load_model(self.sam_resolution(doc))
            self.validate_prompt_lengths(prompt for _, prompt, key in jobs if key not in manual_keys and not self.cache_valid(self.cache.get(key)))
        if missing and self.region_progress: self.region_progress.advance()
        if torch.cuda.is_available():
            torch.cuda.reset_peak_memory_stats()
        with GPU_LOCK, torch.inference_mode():
            for index, (layer, prompt, key) in enumerate(jobs):
                if self.region_progress: self.region_progress.begin(('mask', layer['id'], key))
                self.progress(f"{layer['name']} / {prompt}", index, len(jobs))
                cached = self.cache.get(key)
                if key in manual_keys:
                    entry = dict(status='Mask ready', confidence=1.0, cacheKey=key,
                                 rawMask=self.png(rasterize(matching_region(layer, prompt, key), (layer['width'], layer['height'])), 'masks'),
                                 image=None, mask=None, left=0, top=0, width=0, height=0)
                    reused += 1
                elif self.cache_valid(cached):
                    entry = copy.deepcopy(cached)
                    for field in ('islandKey', 'islandIndex', 'islandCount', 'displayName', 'mergedDetections', 'mergedIds', 'outlineData', 'region', 'ownershipMask'):
                        entry.pop(field, None)
                    reused += 1
                else:
                    entry = self.acquire_mask(layer, prompt, doc['threshold'], key, index, len(jobs))
                    self.cache[key] = copy.deepcopy(entry)
                    generated += 1
                entry.update(id=key, layerId=layer['id'], layerName=layer['name'], prompt=prompt,
                             visible=prior_visibility.get((layer['id'], prompt.casefold()), True))
                if 'layerFolders' in doc:
                    entry['folderId'] = prior_folders.get((layer['id'], prompt.casefold()))
                results.append(entry)
                if self.region_progress:
                    self.region_progress.advance()
                    self.progress(f"{layer['name']} / {prompt}", index + 1, len(jobs))
                print(f"[mask] {layer['name']} / {prompt}: {entry['status']}; "
                      f"confidence={entry['confidence']:.4f}; generated={generated}; reused={reused}", file=sys.stderr)
        active_layers = {l['id'] for l in doc['layers'] if l['cut'] and l['hasPixels']}
        active_prompts = {(layer['id'], prompt.casefold()) for layer, prompt, _ in jobs}
        source_regions = [copy.deepcopy(r) for r in old_regions if r['layerId'] not in active_layers or
                          not regions_only and (r.get('deleted') or not r.get('isAlpha') and
                                                (r['layerId'], r['prompt'].casefold()) not in active_prompts)]
        named_outlines = {}
        for layer in doc['layers']:
            if layer['id'] not in active_layers: continue
            if self.region_progress: self.region_progress.begin(('alpha', layer['id']))
            with Image.open(self.path(layer['image'])) as image:
                alpha = np.asarray(image.getchannel('A'))
            prior_alpha = next((r for r in old_regions if not regions_only and r['layerId'] == layer['id'] and
                r.get('isAlpha') and not r.get('isRejected') and (r.get('cleanAlphaHash') or (r['cacheKey'] == layer['fingerprint'] and
                r.get('artifactThreshold', 0) == doc.get('artifactThreshold', 0) and
                r.get('minIslandAlpha', 4) == doc.get('minIslandAlpha', 4)))), None)
            self.progress(f"Fitting alpha boundary / {layer['name']}", 0, 0)
            source_regions.append(copy.deepcopy(prior_alpha) if prior_alpha else dict(
                trace_region(alpha > 0, alpha, layer['id'], cache_key=layer['fingerprint'], is_alpha=True, **fitting),
                artifactThreshold=doc.get('artifactThreshold', 0), minIslandAlpha=doc.get('minIslandAlpha', 4)))
            layer_results = [r for r in results if r['layerId'] == layer['id']]
            if self.region_progress: self.region_progress.advance()
            for index, entry in enumerate(layer_results):
                if self.region_progress: self.region_progress.begin(('source', layer['id'], entry['cacheKey']))
                self.progress(f"Fitting source regions / {layer['name']} / {entry['prompt']}", index, len(layer_results))
                if not entry.get('rawMask') and entry.get('mask'): entry['rawMask'] = entry['mask']
                previous = matching_regions(layer, entry['prompt'], entry['cacheKey'])
                group, exact = self.source_prompt_regions(doc, layer, entry, alpha, previous,
                                                          outline=region_outline, preserve_previous=not regions_only)
                rejected_selection = entry.pop('_rejectedPixels', None)
                if rejected_selection is not None:
                    cleanup[layer['id']][1][:] |= rejected_selection
                combined = np.zeros(alpha.shape, dtype=np.uint8) if group and (regions_only is not True or collapse_settings(doc)['collapseSharedSpaces']) else None
                for region_index, region in enumerate(group):
                    if region.get('deleted'): continue
                    # Transient expansion evidence for the log below; never
                    # part of the response document.
                    evidence_bounds = region.pop('_evidenceBounds', None)
                    outline_bounds = region.pop('_outlineBounds', None)
                    expansion_stats = region.pop('_expansionStats', None)
                    region.pop('_grownMask', None)
                    if regions_only or not previous or all(region['id'] != r['id'] for r in previous):
                        region.update(sourceFingerprint=layer['fingerprint'], threshold=doc['threshold'],
                                      samResolution=self.sam_resolution(doc),
                                      rawMask=entry.get('rawMask'), confidence=entry['confidence'])
                    source_regions.append(copy.deepcopy(region))
                    bounds = region_bounds(region)
                    grown = ''
                    if outline_bounds is not None:
                        grown = '; grown=' + bounds_text(outline_bounds)
                    growth = ''
                    if evidence_bounds is not None and bounds is not None:
                        growth = ('; growth=' + bounds_text((evidence_bounds[0]-bounds[0], evidence_bounds[1]-bounds[1],
                                                              bounds[2]-evidence_bounds[2], bounds[3]-evidence_bounds[3])))
                    expansion = ''.join(f'; {key}={value}' for key, value in (expansion_stats or {}).items())
                    print(f"[region] {layer['name']} / {entry['prompt']}: "
                          f"contours={len(region['contours'])}; vertices={sum(len(c['vertices']) for c in region['contours'])}; "
                          f"edited={region.get('edited', False)}; outline={region.get('outlineRadius', 0)}; "
                          f"evidence={bounds_text(evidence_bounds)}{grown}; bounds={bounds_text(bounds)}{growth}{expansion}", file=sys.stderr)
                    # SAM evidence stays untouched in rawMask for resets and cache reuse.
                    # Raw evidence establishes stable named and island ownership.
                    # Finished Bezier coverage is applied in separation afterward,
                    # taking pixels only from what would otherwise be unlabeled.
                    if regions_only is not True or collapse_settings(doc)['collapseSharedSpaces']:
                        exact_pixels = exact[region_index] if exact is not None else None
                        if exact_pixels is not None:
                            combined[exact_pixels] = 255
                        else:
                            np.maximum(combined, np.asarray(rasterize(region, (layer['width'], layer['height']))), out=combined)
                if combined is not None:
                    entry['_regionMask'] = self.png(Image.fromarray(combined), 'masks')
                if self.region_progress:
                    self.region_progress.advance()
                    self.progress(f"Fitting source regions / {layer['name']} / {entry['prompt']}", index + 1, len(layer_results))
        # All selections see the same pre-SAM source. Apply their rejection union
        # only after every selection was checked, so prompt order cannot matter.
        for index, layer in enumerate(doc['layers']):
            if layer['id'] not in cleanup:
                continue
            rgba, rejected = cleanup[layer['id']]
            original = next(l for l in original_layers if l['id'] == layer['id'])
            doc['layers'][index] = self.filtered_layer(original, rgba, rejected)
            if rejected.any():
                source_regions.append(self.rejection_region(original, rgba, rejected))
        pre_outline_cleanup = dict(
            preOutlineArtifactIslands=sum(entry.pop('_preOutlineArtifactIslands', 0) for entry in results),
            preOutlineArtifactPixels=sum(entry.pop('_preOutlineArtifactPixels', 0) for entry in results))
        if regions_only is True and not collapse_settings(doc)['collapseSharedSpaces']:
            source_regions = self.finalize_cleaned_regions(doc, source_regions, [], cleanup, original_layers)
            self.progress('Region work complete', 0, 0)
            return source_regions
        for layer in doc['layers']:
            if layer['id'] not in active_layers:
                continue
            active_prompt_keys = {entry['prompt'].casefold() for entry in results
                                  if entry['layerId'] == layer['id'] and
                                  not entry.get('isUnlabeled')}
            union = np.zeros((layer['height'], layer['width']), dtype=np.uint8)
            for region in source_regions:
                if (region['layerId'] == layer['id'] and not region.get('isAlpha')
                        and not region.get('deleted') and
                        region['prompt'].casefold() in active_prompt_keys):
                    np.maximum(union, np.asarray(rasterize(
                        region, (layer['width'], layer['height']))), out=union)
            named_outlines[layer['id']] = union >= 128
            for entry in results:
                if entry['layerId'] != layer['id'] or entry.get('isUnlabeled'):
                    continue
                entry['_outlinedRegionMasks'] = []
                for region in source_regions:
                    if (region['layerId'] == layer['id'] and not region.get('isAlpha')
                            and not region.get('deleted') and
                            region['prompt'].casefold() == entry['prompt'].casefold()):
                        region_mask = rasterize(region, (layer['width'], layer['height']))
                        entry['_outlinedRegionMasks'].append(dict(
                            islandKey=region.get('islandKey'), mask=self.png(region_mask, 'masks')))
        separation_counts = self.separate(doc['layers'], results, doc.get('splitIslands', True))
        part_regions, coverage = self.editable_parts(doc, results, preserve_previous=not regions_only, outline=region_outline,
                                                     named_outlines=named_outlines)
        for field in ('parentChildCollapses', 'parentChildReassignedPixels'):
            coverage[field] = separation_counts[field]
        self.remove_artifact_layers(results, doc.get('artifactThreshold', 0), coverage,
                                    {key: value[1] for key, value in cleanup.items()})
        if coverage['artifactLayers']:
            source_regions = [r for r in source_regions if not (r['layerId'] in cleanup and r.get('isRejected'))]
            for index, layer in enumerate(doc['layers']):
                if layer['id'] not in cleanup:
                    continue
                rgba, rejected = cleanup[layer['id']]
                original = next(l for l in original_layers if l['id'] == layer['id'])
                doc['layers'][index] = self.filtered_layer(original, rgba, rejected)
                if rejected.any():
                    source_regions.append(self.rejection_region(original, rgba, rejected))
        coverage['rejectedPixels'] = sum(int(rejected.sum()) for _, rejected in cleanup.values())
        if (regions_only or not old_regions) and not collapse_settings(doc)['collapseSharedSpaces']:
            source_regions = self.finalize_cleaned_regions(
                doc, source_regions, part_regions, cleanup, original_layers)
        if (regions_only or not old_regions) and collapse_settings(doc)['collapseSharedSpaces']:
            movable = None
            if regions_only is True:
                movable = {r['id'] for r in source_regions if not r.get('isAlpha')}
                present = {(r['layerId'], r['prompt'].casefold()) for r in source_regions if not r.get('isAlpha')}
                source_regions.extend(copy.deepcopy(r) for r in old_regions if r['layerId'] in active_layers and
                    not r.get('isAlpha') and (r['layerId'], r['prompt'].casefold()) not in present)
                for layer in original_layers:
                    if layer['id'] in cleanup:
                        cleanup[layer['id']] = self.finish_refit_cleanup(doc, layer, source_regions, cleanup[layer['id']][1])
                        rgba, rejected = cleanup[layer['id']]
                        source_regions = [r for r in source_regions if not (r['layerId'] == layer['id'] and r.get('isRejected'))]
                        if rejected.any():
                            source_regions.append(self.rejection_region(layer, rgba, rejected))
            source_regions = self.finalize_cleaned_regions(doc, source_regions, part_regions, cleanup, original_layers, movable)
        if regions_only is True:
            self.progress('Region work complete', 0, 0)
            return source_regions
        if regions_only == 'editable':
            updated = copy.deepcopy(doc)
            updated.update(layers=copy.deepcopy(original_layers), sourceRegions=source_regions, partRegions=part_regions, outputStale=True)
            self.progress('Region work complete', 0, 0)
            return updated
        # A prompt may now yield several cuts. Restore each cut's own state,
        # falling back to its old unsplit prompt only on the first split.
        prior = {r['id']: r for r in doc['results'] + doc['outputs']}
        for entry in results:
            previous = prior.get(entry['id']) or prior.get(entry['cacheKey'])
            if previous:
                entry['visible'] = previous.get('visible', True)
                if previous.get('outlineData') and entry['status'] == 'Ready':
                    entry['outlineData'] = copy.deepcopy(previous['outlineData'])
                if 'layerFolders' in doc:
                    entry['folderId'] = previous.get('folderId')
        for layer in doc['layers']:
            ready = [r for r in results if r['layerId']==layer['id'] and r['status']=='Ready']
            if ready: self.queue_cuts(doc, layer, ready, source_regions, part_regions=part_regions)
        for entry in results:
            entry.pop('_regionMask', None)
            entry.pop('_outlinedRegionMasks', None)
        output = [copy.deepcopy(entry) for entry in results if entry['status'] == 'Ready']
        # Commit the new result only after every requested prompt succeeds.
        updated = copy.deepcopy(doc)
        updated.update(layers=copy.deepcopy(original_layers), outputs=output, results=results, sourceRegions=source_regions, partRegions=part_regions, outputStale=False, hasProcessed=True)
        updated['metrics'] = dict(generated=generated, reused=reused, requested=len(jobs),
            masks=len(output), shared=sum(r['status'] == 'Shared' for r in results),
            removedPixels=sum(r.get('removedPixels', 0) for r in results),
            **coverage, **pre_outline_cleanup, coverageVerified=coverage['artifactPixels'] == 0,
            peakReservedMiB=round(torch.cuda.max_memory_reserved() / 2**20, 1)
                if torch.cuda.is_available() else 0)
        if self.cut_jobs is None:
            self.cache.update({r['cacheKey']: copy.deepcopy(r) for r in results if not r.get('isUnlabeled')})
        for preview in self.preview_cache.values():
            self.discard_preview(preview)
        self.preview_cache.clear()
        if self.cut_jobs is None:
            self.progress('Output updated', len(jobs), len(jobs))
        return updated

    def queue_cuts(self, doc, layer, entries, source_regions, outline_only=False, part_regions=()):
        layer = self.output_layer(layer, source_regions if source_regions else doc.get('sourceRegions', []))
        active_prompts = {entry['prompt'].casefold() for entry in entries if not entry.get('isUnlabeled')}
        candidates = [r for r in source_regions if r['layerId']==layer['id'] and not r.get('isAlpha')
                      and not r.get('deleted') and r['prompt'].casefold() in active_prompts]
        parts = {r['partId']: r for r in part_regions if r.get('partId') and not r.get('deleted')}
        for entry in entries:
            part = parts.get(entry['id'])
            if part and part.get('isUnlabeled') and not part['contours']:
                entry.update(status='Shared', image=None, mask=None)
        entries = [entry for entry in entries if entry['status'] == 'Ready']
        shared_geometry = []
        shared_output_regions = {}
        shared_enabled = any(r.get('collapseVersion') and any(v.get('seamId') for c in r['contours'] for v in c['vertices']) for r in candidates)
        if shared_enabled:
            for cut in entries:
                part = parts.get(cut['id'])
                if part and (part.get('edited') or part.get('isUnlabeled')):
                    shared_output_regions[cut['id']] = copy.deepcopy(part)
                    continue
                matches = [r for r in candidates if r['prompt'].casefold() == cut['prompt'].casefold()]
                island = next((r for r in matches if cut.get('islandKey') and r.get('islandKey') == cut['islandKey']), None)
                if island:
                    matches = [island]
                if len(matches) > 1:
                    with Image.open(self.path(cut['mask'])) as owned:
                        overlap = [(np.count_nonzero((np.asarray(rasterize(r, owned.size)) >= 128) & (np.asarray(owned) > 0)), r) for r in matches]
                    matches = [max(overlap, key=lambda p:p[0])[1]] if cut.get('islandKey') else [r for area,r in overlap if area]
                if matches:
                    region = copy.deepcopy(matches[0])
                    if len(matches) > 1:
                        region['contours'] = [dict(copy.deepcopy(c), fillGroup=i) for i,r in enumerate(matches) for c in r['contours']]
                    shared_output_regions[cut['id']] = region
                else:
                    with Image.open(self.path(cut['mask'])) as owned, Image.open(self.path(layer['image'])) as source:
                        shared_output_regions[cut['id']] = trace_region(np.asarray(owned)>0, np.asarray(source.getchannel('A')), layer['id'],cut['prompt'],cut['cacheKey'],**self.curve_options(doc))
            for cut_id, region in shared_output_regions.items():
                region['id'] = 'render:'+cut_id
                shared_geometry.append(dict(id=region['id'], prompt=region['prompt'], islandKey=region.get('islandKey'), isUnlabeled=region.get('isUnlabeled',False), contours=region['contours']))
        regions_path = self.cut_jobs.regions_file(layer['id'], candidates) if self.cut_jobs and candidates else None
        previous = {r['id']: r for r in doc['results'] + doc['outputs']}
        for entry in entries:
            outline, feather = settings_for(doc, entry)
            stamp = entry.get('outlineData')
            if outline_only and self.cut_jobs and stamp and stamp.get('hash') and all(
                    stamp.get(k)==v for k, v in dict(baseImage=entry['image'], baseMask=entry['mask'],
                        sourceImage=layer.get('_originalImage', layer['image']), sourceLeft=layer['left'], sourceTop=layer['top'],
                        outline=outline, feather=feather).items()) and all(
                            self.path(stamp[k]).is_file() for k in ('image', 'mask')):
                # The source build hash already matched, and session assets are
                # immutable. Unchanged cuts need no worker or pixel decoding.
                self.cut_jobs.reuse(entry)
                continue
            old = previous.get(entry['id']) or previous.get(entry['cacheKey'])
            settings = dict(maskOutline=outline, maskFeather=feather, maskAdjustments=[],
                curveTolerance=doc.get('curveTolerance', 1), curveMaxSpan=doc.get('curveMaxSpan', 64),
                previous=[{k: old[k] for k in ('id', 'renderHash', 'image', 'mask') if k in old}] if old else [])
            if shared_enabled:
                settings['sharedCoverageRegions'] = shared_geometry
            job_entry = copy.deepcopy(entry)
            job_entry.pop('_regionMask', None)
            if not outline_only:
                job_entry.pop('region', None)
                part = parts.get(entry['id'])
                # Explicit part edits take precedence over the source selection.
                # The remainder has its own saved Bezier outline as well.
                if part and (part.get('edited') or part.get('isUnlabeled')):
                    job_entry['region'] = copy.deepcopy(part)
                if shared_enabled:
                    job_entry['region'] = shared_output_regions[entry['id']]
            if self.cut_jobs:
                self.cut_jobs.submit(dict(directory=str(self.directory), layer=layer, entry=job_entry,
                    settings=settings, regions=regions_path, outlineOnly=outline_only))
            else:
                entry.update(self.finish_cut(settings, layer, job_entry, candidates, outline_only))

    def finish_cut(self, doc, layer, entry, source_regions, outline_only=False, defer_outline=False):
        if not outline_only:
            fitting = self.curve_options(doc)
            with Image.open(self.path(layer['image'])) as source:
                source_alpha = source.getchannel('A').copy()
                alpha = np.asarray(source_alpha)
            with Image.open(self.path(entry['mask'])) as mask:
                owned = np.asarray(mask) > 0
                originals = [r for r in source_regions if r['layerId'] == layer['id'] and not r.get('isAlpha') and not r.get('deleted') and r['contours'] and r['prompt'].casefold() == entry['prompt'].casefold()]
                # Expanded islands can overlap more than their own evidence.
                # Keep the evidence identity when it survives separation.
                matching_island = next((r for r in originals if entry.get('islandKey') and
                                        r.get('islandKey') == entry['islandKey']), None)
                if matching_island is not None:
                    originals = [matching_island]
                combined_sources = []
                if len(originals) > 1:
                    # Edited geometry can change an island's evidence identity.
                    # Fall back to its overlap with this cut's owned pixels.
                    best_area, original = -1, None
                    for candidate in originals:
                        pixels = np.asarray(rasterize(candidate, mask.size)) >= 128
                        area = np.count_nonzero(pixels & owned)
                        if area and not entry.get('islandKey'):
                            combined_sources.append(candidate)
                        if area > best_area:
                            best_area, original = area, candidate
                else:
                    original = next(iter(originals), None)
                # Ownership is only the exclusive accounting baseline. It must
                # not replace the visible source curves with a new fit, erase
                # their outline, or cut holes where another named region overlaps.
                part_override = bool(entry.get('region'))
                if not part_override:
                    entry['region'] = (copy.deepcopy(original) if original is not None else
                        trace_region(owned, alpha, layer['id'], entry['prompt'], entry['cacheKey'], **fitting))
                    if len(combined_sources) > 1:
                        entry['region']['contours'] = [dict(copy.deepcopy(contour), fillGroup=index)
                            for index, candidate in enumerate(combined_sources) for contour in candidate['contours']]
                if original is not None:
                    entry['region']['sourceRegionId'] = original['id']
                # Keep ownership-boundary provenance separate from the visible
                # contours, which can overlap neighboring named regions.
                entry['region']['transferredSpans'] = [span
                    for candidate in source_regions if candidate['layerId'] == layer['id'] and not candidate.get('isAlpha') and not candidate.get('deleted')
                    for span in transfer_spans(candidate, mask, alpha)]
                # Ownership remains an immutable binary baseline on the matching
                # partRegion. The visible output mask is a separate raster of the
                # final Bezier geometry, including its subpixel edge coverage.
                if doc.get('sharedCoverageRegions'):
                    curve_mask = shared_coverage(entry['region'], doc['sharedCoverageRegions'], source_alpha)
                else:
                    curve_mask = antialias_owned(mask, source_alpha, entry['region'],
                                                 preserve_ownership=original is None or part_override)
                if entry.get('isUnlabeled') and source_regions:
                    # Curve fitting can move a few edge pixels. The remainder
                    # must still yield to every finished named Bezier region.
                    blocked = np.zeros(owned.shape, dtype=bool)
                    for candidate in source_regions:
                        blocked |= np.asarray(rasterize(candidate, mask.size)) >= 128
                    visible = np.asarray(curve_mask).copy()
                    visible[blocked] = 0
                    curve_mask = Image.fromarray(visible, mode='L')
            visible_alpha = ImageChops.multiply(source_alpha, curve_mask)
            bounds = visible_alpha.getbbox()
            if bounds is None:
                if doc.get('sharedCoverageRegions') and np.any((np.asarray(rasterize(entry['region'],source_alpha.size))>0) & (alpha>0)):
                    # Joint 8-bit allocation can give an entire very faint part
                    # to another participant. Keep its ownership/evidence for
                    # future edits, but do not export an empty image.
                    entry.update(status='Shared',ownershipMask=entry['mask'],image=None,mask=None)
                    entry.pop('outlineData',None)
                    return entry
                raise ValueError(f"Bezier region leaves no visible pixels for {entry['prompt']}.")
            entry.update(ownershipMask=entry['mask'], mask=self.png(curve_mask, 'masks'), image=None,
                         left=layer['left'] + bounds[0], top=layer['top'] + bounds[1],
                         width=bounds[2] - bounds[0], height=bounds[3] - bounds[1])
            self.render_cuts([layer], [entry], doc.get('previous', []))
        if defer_outline: return entry
        outline_doc = dict(doc, layers=[layer], results=[entry], outputs=[entry])
        outlined = self.outlined_entries(outline_doc)[0]
        if outlined.get('outlineData'): entry['outlineData'] = outlined['outlineData']
        return entry

    def save(self, doc, filename, temp_token=None):
        self.progress('Preparing project archive', 0, 0)
        self.validate(doc)
        doc = copy.deepcopy(doc)
        normalize_layer_names(doc)
        filename = Path(filename).resolve()
        filename.parent.mkdir(parents=True, exist_ok=True)
        assets = set()
        for layer in doc['layers']:
            assets.update(paint['image'] for paint in paint_assets(layer))
            assets.update(patch['image'] for patch in layer.get('reconstructions', []))
            if layer.get('effectSourceImage'):
                assets.add(layer['effectSourceImage'])
            if layer.get('baseArtOriginal'):
                assets.add(layer['baseArtOriginal'])
            if vector := layer.get('vectorSource'):
                assets.add(vector['image'])
                layer.pop('image')
                layer.pop('thumbnail')
            else:
                assets.update([layer['image'], layer['thumbnail']])
            if layer.get('backing'):
                assets.add(layer['backing']['image'])
        assets.update(r['rawMask'] for r in doc.get('sourceRegions', []) if r.get('rawMask'))
        assets.update(r['rawMask'] for r in doc.get('partRegions', []) if r.get('rawMask'))
        for result in doc['results']:
            assets.update(result[k] for k in ('image', 'mask', 'rawMask', 'ownershipMask') if result.get(k))
            if result.get('outlineData'):
                assets.update(result['outlineData'][k] for k in ('image', 'mask'))
        assets.update(doc[k] for k in ('sourcePsd', 'sourcePreview') if doc.get(k))
        active_cache = {r['cacheKey']: r for r in doc['results'] if not r.get('isUnlabeled')}
        # Detailed editable curves can exceed the old 128 MiB read limit.
        # Use the same limits on both paths so a successful save can reopen.
        manifest = json.dumps(doc, ensure_ascii=False, separators=(',', ':')).encode('utf-8')
        if len(manifest) > MAX_PROJECT_MANIFEST_BYTES:
            raise ValueError('Project manifest exceeds the 512 MB limit.')
        temp = self.temporary_output(filename, temp_token)
        try:
            with zipfile.ZipFile(temp, 'w', compression=zipfile.ZIP_STORED) as archive:
                archive.writestr('project.json', manifest)
                del manifest
                archive.writestr('cache.json', json.dumps(active_cache, ensure_ascii=False, separators=(',', ':')))
                self.progress('Saving project images', 0, len(assets))
                for i, asset in enumerate(sorted(assets), 1):
                    archive.write(self.path(asset), asset)
                    self.progress('Saving project images', i, len(assets))
                if sum(item.file_size for item in archive.infolist()) > MAX_PROJECT_ARCHIVE_BYTES:
                    raise ValueError('Project archive exceeds the 8 GB import limit.')
                self.progress('Finalizing project archive', 0, 0)
            os.replace(temp, filename)
        finally:
            temp.unlink(missing_ok=True)
        return dict(path=str(filename))

    def load(self, filename):
        self.progress('Reading project manifest', 0, 0)
        # Stage and verify everything before publishing assets. Never overwrite
        # files referenced by the open document or its undo history.
        with zipfile.ZipFile(filename) as archive, tempfile.TemporaryDirectory(prefix='staging-', dir=self.directory) as staging:
            if sum(item.file_size for item in archive.infolist()) > MAX_PROJECT_ARCHIVE_BYTES:
                raise ValueError('Project archive exceeds the 8 GB import limit.')
            names = {}
            for item in archive.infolist():
                if item.is_dir():
                    self.path(item.filename.rstrip('/'))
                    continue
                self.path(item.filename)
                normalized = item.filename.casefold()
                if normalized in names:
                    raise ValueError('Project contains duplicate asset names.')
                names[normalized] = item.filename
            if archive.getinfo('project.json').file_size > MAX_PROJECT_MANIFEST_BYTES:
                raise ValueError('Project manifest exceeds the 512 MB limit.')
            doc = json.loads(archive.read('project.json'))
            # Export settings were added without changing the project format.
            # Materialize legacy defaults so a loaded project saves them back.
            doc.setdefault('exportWithMask', True)
            doc.setdefault('maskRing', 100)
            if type(doc['maskRing']) is int and doc['maskRing'] < 100:
                doc['maskRing'] = 100
            # Older projects allowed several prompt nodes. Preserve their union
            # in one new node per affected layer, leaving shared lists intact.
            for layer in doc.get('layers', []):
                links = [c for c in doc.get('connections', []) if c['layerId'] == layer['id']]
                if len(links) <= 1: continue
                nodes = {p['id']: p for p in doc['promptLists']}
                if any(c['promptListId'] not in nodes for c in links): continue
                texts = '\n'.join(nodes[c['promptListId']]['text'] for c in links)
                node = dict(id=uuid.uuid4().hex, name=layer['name']+' prompts', text='\n'.join(clean_prompts(texts)), x=layer['x']-340, y=layer['y'], expanded=True)
                doc['promptLists'].append(node)
                doc['connections'] = [c for c in doc['connections'] if c['layerId'] != layer['id']]
                doc['connections'].append(dict(id=uuid.uuid4().hex, layerId=layer['id'], promptListId=node['id']))
            self.validate(doc, allow_unrendered=True)
            assets = {}
            if doc.get('sourcePsd'):
                assets[doc['sourcePsd']] = 'psd'
                assets[doc['sourcePreview']] = (doc['width'], doc['height'])
            for layer in doc['layers']:
                for paint in paint_assets(layer):
                    assets[paint['image']] = (paint['width'], paint['height'])
                for patch in layer.get('reconstructions', []):
                    assets[patch['image']] = (patch.get('pixelWidth') or patch['width'], patch.get('pixelHeight') or patch['height'])
                if 'image' in layer:
                    assets[layer['image']] = (layer['width'], layer['height'])
                    if layer.get('effectSourceImage'):
                        assets[layer['effectSourceImage']] = (layer['width'], layer['height'])
                    if layer.get('baseArtOriginal'):
                        assets[layer['baseArtOriginal']] = (layer['width'], layer['height'])
                    assets[layer['thumbnail']] = None
                if backing := layer.get('backing'):
                    assets[backing['image']] = (backing['width'], backing['height'])
                if vector := layer.get('vectorSource'):
                    assets[vector['image']] = (vector.get('pixelWidth') or vector['width'], vector.get('pixelHeight') or vector['height'])
            for region in doc.get('sourceRegions', []) + doc.get('partRegions', []):
                if region.get('rawMask'):
                    source = next(l for l in doc['layers'] if l['id'] == region['layerId'])
                    assets[region['rawMask']] = (source['width'], source['height'])
            for result in doc['results']:
                source = next(l for l in doc['layers'] if l['id'] == result['layerId'])
                if result.get('rawMask'):
                    assets[result['rawMask']] = (source['width'], source['height'])
                if result.get('image'):
                    assets[result['image']] = (result['width'], result['height'])
                    assets[result['mask']] = (source['width'], source['height'])
                    if result.get('ownershipMask'):
                        assets[result['ownershipMask']] = (source['width'], source['height'])
                if result.get('outlineData'):
                    outline = result['outlineData']
                    assets[outline['image']] = (outline['width'], outline['height'])
                    assets[outline['mask']] = (source['width'], source['height'])
            staged, remap = {}, {}
            self.progress('Verifying project images', 0, len(assets))
            for i, (asset, dimensions) in enumerate(assets.items()):
                if asset not in names.values():
                    raise ValueError(f'Project is missing an image: {asset}')
                path = Path(staging) / f'{i}.png'
                with archive.open(asset) as source, path.open('wb') as destination:
                    shutil.copyfileobj(source, destination)
                if dimensions == 'psd':
                    original = PSDImage.open(path)
                    psd_layer_count = sum(not layer.get('isImportedImage') for layer in doc['layers'])
                    if original.size != (doc['width'], doc['height']) or len(list(original.descendants())) != psd_layer_count:
                        raise ValueError('Embedded PSD does not match the project.')
                else:
                    with Image.open(path) as pixels:
                        if pixels.format != 'PNG' or (dimensions and pixels.size != dimensions):
                            raise ValueError(f'Invalid project image dimensions: {asset}')
                        pixels.load()
                staged[asset] = path
                existing = self.path(asset)
                if existing.exists() and (not existing.is_file() or hashlib.sha256(existing.read_bytes()).digest() != hashlib.sha256(path.read_bytes()).digest()):
                    remap[asset] = f'loaded/{uuid.uuid4().hex}{Path(asset).suffix}'
                self.progress('Verifying project images', i+1, len(assets))
            self.progress('Restoring project assets', 0, len(staged))
            for layer in doc['layers']:
                if 'image' in layer and hashlib.sha256(staged[layer['image']].read_bytes()).hexdigest() != layer['fingerprint']:
                    raise ValueError('Project source image fingerprint does not match its pixels.')
            # Only verified files with unused paths are copied. A cancellation
            # can leave unreferenced files, but cannot change existing pixels.
            for i, (asset, staged_path) in enumerate(staged.items(), 1):
                destination = self.path(remap.get(asset, asset))
                if not destination.exists():
                    destination.parent.mkdir(parents=True, exist_ok=True)
                    temporary = destination.with_suffix('.' + uuid.uuid4().hex + '.tmp')
                    try:
                        shutil.copyfile(staged_path, temporary)
                        os.replace(temporary, destination)
                    finally:
                        temporary.unlink(missing_ok=True)
                self.progress('Restoring project assets', i, len(staged))
            for entry in doc['layers'] + doc['results'] + doc['outputs'] + doc.get('sourceRegions', []) + doc.get('partRegions', []):
                for paint in paint_assets(entry):
                    paint['image'] = remap.get(paint['image'],paint['image'])
                for patch in entry.get('reconstructions', []):
                    patch['image'] = remap.get(patch['image'], patch['image'])
                for key in ('image', 'thumbnail', 'mask', 'rawMask', 'ownershipMask', 'effectSourceImage', 'baseArtOriginal'):
                    if entry.get(key) in remap:
                        entry[key] = remap[entry[key]]
                if entry.get('region') and entry['region'].get('rawMask') in remap:
                    entry['region']['rawMask'] = remap[entry['region']['rawMask']]
                if entry.get('backing') and entry['backing']['image'] in remap:
                    entry['backing']['image'] = remap[entry['backing']['image']]
                if entry.get('vectorSource') and entry['vectorSource']['image'] in remap:
                    entry['vectorSource']['image'] = remap[entry['vectorSource']['image']]
                if entry.get('outlineData'):
                    for key in ('image', 'mask', 'baseImage', 'baseMask', 'sourceImage'):
                        if entry['outlineData'].get(key) in remap:
                            entry['outlineData'][key] = remap[entry['outlineData'][key]]
            for key in ('sourcePsd', 'sourcePreview'):
                if doc.get(key) in remap:
                    doc[key] = remap[doc[key]]
            # Rebuild from verified active results; optional legacy cache.json
            # must never introduce references to unverified files.
            normalize_layer_names(doc)
            self.cache = {r['cacheKey']: copy.deepcopy(r) for r in doc['results'] if not r.get('isUnlabeled')}
        from merge_dependencies import recover
        recover(doc['layers'])
        self.render_workspace_dependencies(doc, report_restore=True)
        if 'partRegions' not in doc and any(r.get('region') and r.get('mask') for r in doc['outputs']):
            doc['partRegions'] = []
            for entry in doc['outputs']:
                if not entry.get('region') or not entry.get('mask'): continue
                layer = next(l for l in doc['layers'] if l['id'] == entry['layerId'])
                region = copy.deepcopy(entry['region'])
                region.update(id='part:'+entry['id'], partId=entry['id'], rawMask=entry['mask'],
                              edited=False, sourceFingerprint=layer['fingerprint'], threshold=doc['threshold'],
                              isUnlabeled=entry.get('isUnlabeled', False), displayName=entry.get('displayName') or entry['prompt'])
                doc['partRegions'].append(region)
        return doc

    def outlined_document(self, doc):
        self.validate(doc)
        if not doc['hasProcessed'] or doc['outputStale']:
            raise ValueError('Process the current prompt graph before creating outlined cuts.')
        updated = copy.deepcopy(doc)
        updated['results'] = self.outlined_entries(updated)
        by_id = {r['id']: r for r in updated['results']}
        updated['outputs'] = []
        for original in doc['outputs']:
            entry = copy.deepcopy(by_id[original['id']])
            entry['visible'] = original.get('visible', True)
            updated['outputs'].append(entry)
        return updated

    def prepare_outline(self, doc, layer, entry, source, source_hash):
        outline, feather = settings_for(doc, entry)
        stamp = dict(baseImage=entry['image'], baseMask=entry['mask'], sourceImage=layer.get('_originalImage', layer['image']),
                     sourceLeft=layer['left'], sourceTop=layer['top'], outline=outline, feather=feather)
        stamp['hash'] = self.content_hash(dict(version=1, source=source_hash,
            mask=hashlib.sha256(self.path(entry['mask']).read_bytes()).hexdigest(),
            region=[[{k: v[k] for k in ('x', 'y', 'inX', 'inY', 'outX', 'outY', 'edgeKind')}
                     for v in c['vertices']] for c in entry['region']['contours']] if entry.get('region') else None,
            left=layer['left'], top=layer['top'], outline=outline, feather=feather))
        cached = entry.get('outlineData')
        if (cached and cached.get('hash') == stamp['hash'] and
                all(self.path(cached[k]).is_file() for k in ('image', 'mask'))):
            cached.update(stamp)
            entry.update({k: cached[k] for k in ('image', 'mask', 'left', 'top', 'width', 'height')})
            return None
        if outline == 0 and feather == 0:
            entry['outlineData'] = dict(**stamp, **{k: entry[k] for k in ('image', 'mask', 'left', 'top', 'width', 'height')})
            return None
        with Image.open(self.path(entry['mask'])) as separated:
            if separated.size != source.size:
                raise ValueError('Separated mask dimensions do not match the original source layer.')
            # Normal output masks are already rasterized from final Bezier
            # regions. Outline and feather build directly on that same shape.
            base = separated.copy()
        return base, stamp

    def apply_outline(self, layer, entry, source, mask, alpha, stamp):
        bounds = alpha.getbbox()
        if bounds is None:
            raise ValueError(f"Feather leaves no visible pixels for {entry['prompt']}. Reduce the feather radius.")
        cut = source.crop(bounds)
        cut.putalpha(alpha.crop(bounds))
        entry.update(image=self.png(cut, 'outlined-cuts'), mask=self.png(mask, 'outlined-masks'),
                     left=layer['left'] + bounds[0], top=layer['top'] + bounds[1],
                     width=cut.width, height=cut.height)
        entry['outlineData'] = dict(**stamp, **{k: entry[k] for k in ('image', 'mask', 'left', 'top', 'width', 'height')})

    def outlined_entries(self, doc):
        results = [dict(entry, **({'outlineData': copy.deepcopy(entry['outlineData'])} if 'outlineData' in entry else {}))
                   for entry in doc['results']]
        completed = 0
        for layer in doc['layers']:
            entries = [r for r in results if r['layerId'] == layer['id'] and r['status'] == 'Ready']
            if not entries: continue
            layer = self.output_layer(layer, doc.get('sourceRegions', []))
            with Image.open(self.path(layer['image'])) as original:
                source = original.convert('RGBA')
            source_hash = hashlib.sha256(self.path(layer['image']).read_bytes()).hexdigest()
            for entry in entries:
                self.progress(f"Building outlined parts / {layer['name']} / {entry['prompt']}", completed, len(doc['outputs']))
                prepared = self.prepare_outline(doc, layer, entry, source, source_hash)
                if prepared is not None:
                    base, stamp = prepared
                    mask = adjusted_mask(base, stamp['outline'], stamp['feather']) if stamp['outline'] or stamp['feather'] else base
                    alpha = ImageChops.multiply(source.getchannel('A'), mask)
                    self.apply_outline(layer, entry, source, mask, alpha, stamp)
                completed += 1
            source.close()
        return results

    def export_outlined(self, doc, filename, temp_token=None):
        # Export exactly what the outlined preview prepares, at the chosen path.
        if doc.get('layerWorkspace'):
            return self.export(doc, filename, temp_token=temp_token)
        return self.export(self.outlined_document(doc), filename, outlined=True, temp_token=temp_token)

    def export(self, doc, filename, outlined=False, temp_token=None):
        masked, ring = export_settings(doc)
        if doc.get('layerWorkspace'):
            self.validate(doc)
            psd = ExportPSD.new('RGBA', (doc['width'], doc['height']))
            verification = self.export_workspace_layers(doc, psd, masked, ring)
            if not verification:
                raise ValueError('There are no pixel layers to export.')
            return self.write_export(doc, filename, temp_token, masked, psd, verification)
        # The lower-level operation also honors masked export. Build the same
        # final outlined coverage when its caller did not already do so.
        if masked and not outlined:
            doc = self.outlined_document(doc)
        self.validate(doc)
        if not doc['hasProcessed'] or doc['outputStale']:
            raise ValueError('Process the current prompt graph before exporting.')
        if not doc['outputs']:
            raise ValueError('There are no cut layers to export. Review the prompts or confidence threshold.')
        self.progress('Creating layered Photoshop document', 0, len(doc['outputs']))
        psd = ExportPSD.new('RGBA', (doc['width'], doc['height']))
        count = 0
        verification = []
        for layer in doc['layers']:
            entries = [r for r in doc['outputs'] if r['layerId'] == layer['id']]
            if not entries:
                continue
            group = Group.new(psd, name=ascii_layer_name(layer['name']))
            group.visible = layer.get('outputVisible', True)
            subfolders = {}
            for folder in doc.get('layerFolders', []):
                if folder['scope'] == 'Output' and folder['sourceLayerId'] == layer['id']:
                    subfolders[folder['id']] = Group.new(group, name=ascii_layer_name(folder['name']))
                    subfolders[folder['id']].visible = folder['visible']
            if masked:
                with Image.open(self.path(layer['image'])) as original:
                    source = original.convert('RGBA')
                rejected = rejection_mask(self, doc, layer, source.size)
            for entry in entries:
                self.progress(f"Exporting {layer['name']} / {entry['prompt']}", count, len(doc['outputs']))
                parent = subfolders.get(entry.get('folderId'), group)
                name = ascii_layer_name(entry.get('displayName') or entry['prompt'])
                if masked:
                    with Image.open(self.path(entry['mask'])) as mask_image:
                        prepared = prepare_masked_layer(source, mask_image, rejected, layer, entry, ring)
                    exported = PixelLayer.frompil(prepared.pixels, parent, name=name,
                                                  left=prepared.left, top=prepared.top)
                    exported.create_mask(prepared.mask, left=prepared.left, top=prepared.top)
                    verification.append(dict(left=prepared.left, top=prepared.top,
                        width=prepared.pixels.width, height=prepared.pixels.height,
                        pixels=hashlib.sha256(prepared.pixels.tobytes()).digest(),
                        mask=hashlib.sha256(prepared.mask.tobytes()).digest()))
                    prepared.pixels.close();prepared.mask.close()
                else:
                    with Image.open(self.path(entry['image'])) as pixels:
                        rgba = pixels.convert('RGBA')
                        exported = PixelLayer.frompil(rgba, parent, name=name,
                                                     left=entry['left'], top=entry['top'])
                        verification.append(dict(left=entry['left'], top=entry['top'],
                            width=rgba.width, height=rgba.height))
                        rgba.close()
                exported.visible = entry.get('visible', True)
                count += 1
            if masked:
                source.close();rejected.close()
        return self.write_export(doc, filename, temp_token, masked, psd, verification)

    @staticmethod
    def temporary_output(filename, temp_token):
        if temp_token is None:
            temp_token = uuid.uuid4().hex
        if (not isinstance(temp_token, str) or len(temp_token) != 32 or
                any(character not in '0123456789abcdef' for character in temp_token)):
            raise ValueError('Invalid output temporary token.')
        return filename.with_name(filename.name + '.' + temp_token + '.tmp')

    def write_export(self, doc, filename, temp_token, masked, psd, verification):
        count = len(verification)
        filename = Path(filename).resolve()
        filename.parent.mkdir(parents=True, exist_ok=True)
        temp = self.temporary_output(filename, temp_token)
        try:
            self.progress('Writing Photoshop layers and composite', 0, 0)
            psd.save(temp)
            # Reopen the actual file to verify the serialized structure.
            self.progress('Verifying exported Photoshop document', 0, 0)
            reopened = PSDImage.open(temp)
            layers = [layer for layer in reopened.descendants() if not layer.is_group()]
            if reopened.size != (doc['width'], doc['height']) or len(layers) != count:
                raise RuntimeError('PSD verification failed; the destination was not replaced.')
            for saved, expected in zip(layers, verification):
                if 'visible' in expected and saved.visible != expected['visible']:
                    raise RuntimeError('PSD layer visibility verification failed.')
                if 'renderedDigest' in expected and hashlib.sha256(saved.topil().convert('RGBA').tobytes()).digest() != expected['renderedDigest']:
                    raise RuntimeError('PSD reconstruction color or alpha verification failed.')
                if ((saved.left, saved.top, saved.width, saved.height) !=
                        (expected['left'], expected['top'], expected['width'], expected['height'])):
                    raise RuntimeError('PSD layer bounds verification failed; the destination was not replaced.')
                if masked:
                    mask = saved.mask
                    flags = mask.flags if mask is not None else None
                    pixels = saved.topil()
                    mask_pixels = mask.topil() if mask is not None else None
                    valid = (mask is not None and mask.bbox == (saved.left, saved.top, saved.right, saved.bottom)
                             and mask.background_color == 0 and not flags.mask_disabled and not flags.invert_mask
                             and mask.parameters is None
                             and pixels is not None and mask_pixels is not None
                             and hashlib.sha256(pixels.convert('RGBA').tobytes()).digest() == expected['pixels']
                             and hashlib.sha256(mask_pixels.convert('L').tobytes()).digest() == expected['mask'])
                    if not valid:
                        raise RuntimeError('PSD layer mask verification failed; the destination was not replaced.')
            os.replace(temp, filename)
        finally:
            temp.unlink(missing_ok=True)
        return dict(path=str(filename), layers=count)


def serve():
    directory = sys.argv[1] if len(sys.argv) > 1 else tempfile.mkdtemp(prefix='cuttr-')
    request_id = None
    protocol_output = sys.stdout
    # Libraries may print diagnostics during model loading. Only emit() writes
    # to the JSON protocol; all ordinary output belongs in the terminal log.
    sys.stdout = sys.stderr
    emit_lock = threading.Lock()
    incoming = queue.Queue()
    control = FitControl()
    cancelled_previews = deque(maxlen=32)

    def emit(value):
        with emit_lock:
            print(json.dumps(value, ensure_ascii=False), file=protocol_output, flush=True)

    def progress(message, current, total):
        value = dict(id=request_id, event='progress', message=message, current=current, total=total)
        if engine.region_progress is not None:
            value['regionWork'] = engine.region_progress.snapshot()
        if engine.output_progress is not None:
            value['completedLayers'], value['totalLayers'] = engine.output_progress
        emit(value)

    def reader():
        for line in sys.stdin:
            try:
                request = json.loads(line)
            except json.JSONDecodeError:
                continue
            if request.get('op') == 'cancel_preview':
                cancelled_previews.append(request['options']['requestId'])
                continue
            if request.get('op') == 'fit_control':
                command = (request.get('options') or {}).get('command')
                session = (request.get('options') or {}).get('sessionId')
                accepted = control.apply(command) if session == control.session_id or control.session_id is None else False
                emit(dict(id=request.get('id'), event='fitControl', sessionId=session,
                          command=command, accepted=accepted))
                continue
            incoming.put(request)
        incoming.put(None)

    engine = Engine(directory, progress)
    threading.Thread(target=reader, daemon=True).start()
    while True:
        request = incoming.get()
        if request is None:
            break
        try:
            request_id = request['id']
            op = request['op']
            engine.filler_stream = None
            preview = (request.get('options') or {}).get('fillerPreview')
            if preview and op in ('edit_layer_outline','recalculate_fill','render_reconstructions','preview_filler_drag'):
                engine.filler_stream = (preview['owner'],preview.get('focus'),
                    lambda packet: emit(dict(id=request_id,event='fillerFrame',**packet)))
            if op == 'import': result = engine.import_psd(request['path'])
            elif op == 'import_workspace': result = engine.open_layer_workspace(engine.import_psd(request['path']))
            elif op == 'import_image': result = engine.import_image(request['path'], request['options']['name'])
            elif op == 'reload_source':
                from source_reload import reload_source
                opts = request['options']
                result = reload_source(engine,request['document'],opts['layerId'],request['path'],opts.get('resize',False))
            elif op == 'reconstruction_source_preview':
                _, patch, pixels = engine.reconstruction_source(request['document'], request['options'])
                pixels.thumbnail((2048,2048))
                result = {k: patch[k] for k in ('left','top','width','height')}
                result['image'] = engine.png(pixels,'previews')
            elif op == 'extract_from_reconstruction':
                result, options = request['document'], request['options']
                path, bounds = request.get('path'), None
                if saved_mask := options.get('recipeMask'):
                    from layer_recipe import registered_mask
                    owner = next(l for l in result['layers'] if l['id']==options['source']['layerId'])
                    patch = next(p for p in owner['reconstructions'] if p['id']==options['source']['attachmentId'])
                    path, bounds = registered_mask(engine,patch,saved_mask)
                engine.extract_from_reconstruction(result, options['source'], path, options['name'],bounds=bounds)
            elif op == 'command_help':
                from eye_division import command_reference
                result = command_reference()
            elif op == 'divide_eyes':
                from eye_division import divide_eyes, replay_eye_map
                doc, options = request['document'], request['options']
                path = request.get('path')
                if saved := options.get('recipeMask'):
                    path = replay_eye_map(engine, engine.workspace_split_target(doc,options['layerId']), saved)
                result = divide_eyes(engine, doc, options['layerId'], path,
                                     split_remainder=options.get('splitRemainder', True),
                                     require_eyelids=options.get('requireEyelids', False))
                result['document'] = doc
            elif op == 'fill_shape_primitive':
                from fill_primitives import edit_primitive
                doc, opts = request['document'], request['options']
                anchor = edit_primitive(engine, doc, opts['layerId'], opts['kind'], opts['bounds'])
                result = dict(document=doc, anchor=anchor)
            elif op in ('rig_figure', 'rig_head', 'rig_hair', 'rig_plan'):
                from pydantic import TypeAdapter
                from rig_extraction import BodyPlan, HairPlan, HeadPlan, extract_figure, extract_head, body_infographic, hair_stage, finish_forks
                doc, opts = request['document'], request['options']
                plan = json.loads(Path(request['path']).read_text(encoding='utf-8-sig'))
                if op in ('rig_figure', 'rig_plan'):
                    plan['body'] = TypeAdapter(BodyPlan).validate_python(plan['body'])
                if op in ('rig_hair','rig_head') or op=='rig_figure' and opts['detailedHead']:
                    plan['head'] = TypeAdapter(HairPlan if op == 'rig_hair' else HeadPlan).validate_python(plan['head'])
                if op == 'rig_plan':
                    result = engine.png(body_infographic(engine,doc,opts['layerId'],plan['body'],plan.get('head_mask')),'renders')
                elif op == 'rig_figure':
                    plan['body']['articulate_digits'] = opts['digits']
                    data = extract_figure(engine,doc,opts['layerId'],plan['head_mask'],plan.get('head'),plan['body'],
                                          detailed_head=opts['detailedHead'])
                    result = dict(document=doc,id=data['face']['parts']['base'] if data['detailed_head'] else data['head_id'])
                elif op == 'rig_hair':
                    head, _, hair = hair_stage(engine,doc,opts['layerId'],plan['head'])
                    finish_forks(engine,doc,hair,plan['head']['hair'])
                    result = dict(document=doc,id=head)
                else:
                    data = extract_head(engine,doc,opts['layerId'],plan['head'])
                    result = dict(document=doc,id=data['face']['parts']['base'])
            elif op == 'detailed_mouth_extraction':
                from mouth_extraction import divide_mouth
                doc = request['document']
                result_parts = divide_mouth(engine,doc,request['options']['layerId'],dict(path=request['path']))
                result = dict(document=doc,id=next(iter(result_parts['parts'].values())))
            elif op == 'hair_package_cut':
                from extraction_packages import hair_cut
                from hair_strands import strand_name
                doc, opts = request['document'], request['options']
                index = opts.get('index')
                name = strand_name(index) if index else opts['name']
                part, retained, count = hair_cut(engine, doc, opts['layerId'], name, opts['remainderName'],
                                               opts['mask'], opts.get('extension'),opts.get('separate',True))
                result = dict(document=doc, part=part, remainder=retained[0], elements=retained, count=count)
            elif op == 'extract_brows':
                from extraction_packages import extract_brows
                result, opts = request['document'], request['options']
                extract_brows(engine, result, opts['brows'], opts['folderId'])
            elif op == 'face_extract':
                from face_extract import extract_face
                result, options = request['document'], request['options']
                extract_face(engine, result, options['layerId'], options['masks'],bundle_eyes=options.get('bundleEyes',False),
                             brows=options.get('brows'),brow_skin_mask=options.get('browSkinMask'),cut_settings=recorded_options(options) if 'outlineExpansionPx' in options else None)
            elif op == 'divide_model':
                from multi_division import divide_model
                result, options = request['document'], request['options']
                _, count = divide_model(engine,result,options['layerId'],options['masks'],options['remainderName'],
                    remainder_fill=options.get('remainderFill'), remainder_joint_fills=options.get('remainderJointFills'),
                    island_area_percent=options.get('islandAreaPercent',0),
                    min_loop_area=options.get('minLoopArea',1),hair_cut=options.get('hairCut',False),
                    split_remainder=options.get('splitRemainder',True),**recorded_options(options,multi=True))
                result = dict(document=result,remainderIslandCount=count)
            elif op == 'divide_layer':
                result, options = request['document'], request['options']
                counts = []
                path, bounds = request.get('path'), None
                if saved_mask := options.get('recipeMask'):
                    from layer_recipe import registered_mask
                    source = engine.workspace_split_target(result, options['layerId'])
                    path, bounds = registered_mask(engine, source, saved_mask)
                engine.divide_workspace_layer(result, options['layerId'], options['firstName'], options['remainderName'],
                    filename=path, bounds=bounds, region_id=options.get('regionId'),
                    island_area_percent=options.get('islandAreaPercent', 5), min_loop_area=options.get('minLoopArea',16),
                    split_remainder=options.get('splitRemainder', True), island_counts=counts,
                    first_on_top=options.get('firstOnTop', False),**recorded_options(options))
                if options.get('reportIslands'):
                    result = dict(document=result, remainderIslandCount=counts[1])
            elif op == 'extrude_common_edge':
                from common_area import extrude
                options = request['options']
                result = extrude(engine, request['document'], options['layerId'], options['seamId'], options['distance'])
            elif op == 'set_anchor_common_area':
                from common_area import configure
                options = request['options']
                result = configure(engine,request['document'],options['layerId'],options['anchorIds'],
                                   options['sameLimbSeams'],options['range'],options['feather'])
            elif op == 'recalculate_divide_curves':
                result = engine.recalculate_divide_curves(request['document'], request['options'])
            elif op == 'simplify_layer_shape':
                from outline_simplify import simplify_outline
                options = request['options']
                layer = engine.workspace_split_target(request['document'], options['layerId'])
                if layer.get('isInitialImage'):
                    raise ValueError('Initial images are read-only.')
                result = layer['fillerOutline' if options.get('filler') else 'layerOutline']
                if simplify_outline(result, include_edited=True):
                    result['edited'] = True
            elif op == 'prepare_reconstruction_preview':
                from reconstruction_preview import prepare
                result = prepare(engine,request['document'],request['options'])
            elif op == 'reconstruction_preview':
                from reconstruction_preview import render
                def check_preview():
                    if request_id in cancelled_previews:
                        raise ValueError('Preview superseded.')
                result = render(engine, request['options'], check_preview)
            elif op == 'new_reconstruction_effect':
                from reconstruction import reconstruction_effect
                doc, options = request['document'], request['options']
                engine.validate(doc)
                layer = next(l for l in doc['layers'] if l['id']==options['layerId'])
                patch = next(p for p in layer['reconstructions'] if p['id']==options['attachmentId'])
                if saved_mask := options.get('recipeMask'):
                    from layer_recipe import registered_mask
                    path, bounds = registered_mask(engine,patch,saved_mask)
                    coverage, _ = engine.read_workspace_mask(doc,patch,path,'Reconstruction','auto',bounds,trace=False)
                elif options.get('recipeReplay') and not layer.get('fillerOutline'):
                    with Image.open(engine.path(patch['image'])) as opened:
                        coverage = opened.convert('RGBA').getchannel('A').resize((patch['width'],patch['height']))
                else:
                    _, coverage = engine.render_workspace_piece(doc, layer, stages=True)
                    x, y = patch['left'] - layer['left'], patch['top'] - layer['top']
                    coverage = coverage.crop((x,y,x+patch['width'],y+patch['height']))
                result = reconstruction_effect(layer['id'],coverage,options['outline'],options['feather'],**engine.curve_options(doc))
            elif op == 'folder_composites':
                from folder_effects import folder_composites
                engine.validate(request['document'])
                result = folder_composites(engine, request['document'])
            elif op == 'compare_reconstruction':
                from folder_effects import folder_composites
                doc, options = request['document'], request['options']
                layer = next(l for l in doc['layers'] if l['id'] == options['layerId'])
                patch = next(p for p in layer['reconstructions'] if p['id'] == options['patchId'])
                effect = next(e for e in patch['effects'] if e['id'] == options['effectId'])
                effect['visible'] = False
                engine.render_workspace_dependencies(doc, {layer['id']})
                result = dict(layers={l['id']: l['image'] for l in doc['layers'] if l.get('image')},
                              folders=folder_composites(engine, doc))
            elif op == 'preview_filler_drag':
                doc, options = request['document'], request['options']
                target = next(l for l in doc['layers'] if l['id']==options['targetId'])
                original = tuple(target[k] for k in ('left','top','width','height'))
                engine.edit_workspace_outline(doc, options['layerId'])
                with Image.open(engine.path(target['image'])) as opened:
                    x,y=original[0]-target['left'],original[1]-target['top']
                    preview=opened.crop((x,y,x+original[2],y+original[3]))
                preview.thumbnail((1536,1536))
                result=engine.png(preview,'previews')
            elif op == 'edit_base_art':
                from base_art import edit_base_art
                result = edit_base_art(engine, request['document'], request['options'])
            elif op == 'edit_layer_paint':
                from layer_paint import edit_paint
                result = edit_paint(engine, request['document'], request['options'])
            elif op == 'render_reconstructions':
                result = request['document']
                engine.update_workspace_cuts(result,set(request['options']['layerIds']))
            elif op == 'edit_layer_effects':
                result = engine.edit_workspace_effects(request['document'], request['options']['layerId'])
            elif op == 'recipe_render_effects':
                result = request['document']
                owner = request['options'].get('layerId')
                if owner is None:
                    engine.validate(result)
                else:
                    result = engine.edit_workspace_effects(result, owner)
            elif op == 'recipe_split':
                from layer_recipe import replay_split
                result = replay_split(engine, request['document'], request['options'])
            elif op == 'recipe_attach':
                from layer_recipe import attach_replacement
                result = attach_replacement(engine,request['document'],request['options']['layerId'],request['path'])
            elif op == 'recipe_working_copy':
                from layer_recipe import working_copy
                result = working_copy(engine,request['document'],request['options']['layerId'])
            elif op == 'recipe_find_mask':
                from layer_recipe import find_recipe_mask
                result = find_recipe_mask(engine,request['document'],request['options']['layerId'],request['options']['prompt'])
            elif op == 'recipe_merge':
                result, options = request['document'], request['options']
                inputs = options['inputs']
                if options['islands']:
                    engine.merge_workspace_islands(result,inputs,options['name'])
                else:
                    engine.merge_workspace_layers(result,dict(selectedId=inputs[1],belowId=inputs[0]),replay=True)
            elif op == 'edit_layer_outline':
                options = request['options']
                result = engine.edit_workspace_outline(request['document'], options.get('layerIds') or options['layerId'], options.get('previous'))
            elif op == 'recalculate_fill':
                options = request['options']
                result = engine.edit_workspace_outline(request['document'], options.get('editedLayerIds', []),
                    full_fill_ids=options['fullFillIds'], retry_owners=options.get('retryOwners', []))
            elif op == 'link_layer_edges': result = engine.link_workspace_edge(request['document'], request['options'])
            elif op == 'process': result = engine.process(request['document'], region_outline=region_outline_option(request))
            elif op == 'rebuild_outputs': result = engine.process(request['document'], region_outline=region_outline_option(request), saved_regions_only=True)
            elif op == 'save': result = engine.save(request['document'], request['path'], request.get('tempToken'))
            elif op == 'load': result = engine.load(request['path'])
            elif op == 'load_workspace': result = engine.open_layer_workspace(engine.load(request['path']))
            elif op == 'export':
                result = engine.export(request['document'], request['path'], temp_token=request.get('tempToken'))
            elif op == 'export_outlined': result = engine.export_outlined(request['document'], request['path'], temp_token=request.get('tempToken'))
            elif op == 'outline_preview': result = engine.outlined_document(request['document'])
            elif op == 'merge_outputs': result = engine.merge_outputs(request['document'], request.get('options'))
            elif op == 'sam_crop_preview': result = engine.sam_crop_preview(request['options'])
            elif op == 'prompt_preview': result = engine.preview_prompt(request['document'], request.get('options'))
            elif op == 'create_regions': result = engine.process(request['document'], regions_only=True, region_outline=region_outline_option(request))
            elif op == 'create_editable_regions': result = engine.process(request['document'], regions_only='editable', region_outline=region_outline_option(request))
            elif op == 'refit_regions': result = engine.refit_regions(request['document'], request.get('options'))
            elif op == 'fit_regions':
                options = request.get('options') or {}
                control.command = None
                control.paused = False
                control.session_id = options.get('sessionId')
                frames = []
                def emit_frame(frame):
                    emit(dict(id=request_id, event='fitFrame', **frame))
                    frames.append(frame.get('sequence'))
                try:
                    document = engine.fit_cached_regions(request['document'], options, emit_frame, control)
                    cancelled = control.command == 'cancel'
                    result = dict(sessionId=control.session_id, geometryRevision=options.get('geometryRevision', 0),
                                  cancelled=cancelled, noop=False, document=document if not cancelled else request['document'])
                    alpha = next((r for r in result['document'].get('sourceRegions', []) if r.get('isAlpha') and not r.get('isRejected') and r.get('layerId')==options.get('layerId')), None)
                    if alpha and alpha.get('collapseReport'):
                        result['report'] = alpha['collapseReport']
                        result['noop'] = alpha['collapseReport'].get('changedRegions', 0) == 0
                except InterruptedError:
                    result = dict(sessionId=control.session_id, geometryRevision=options.get('geometryRevision', 0),
                                  cancelled=True, noop=True, document=request['document'])
                finally:
                    control.session_id = None
                    control.command = None
                    control.paused = False
            elif op == 'preview': result = engine.preview(request['document'])
            elif op == 'ping': result = dict(status='ready', directory=str(engine.directory))
            else: raise ValueError(f'Unknown operation: {op}')
            if request.get('documentResultFile'):
                # Large editable manifests otherwise require several full copies
                # in both processes just to decode one stdout protocol line.
                name = 'document-result-' + uuid.UUID(request_id).hex + '.json'
                manifest = engine.directory / name
                try:
                    with manifest.open('w', encoding='utf-8') as stream:
                        json.dump(result, stream, ensure_ascii=False, separators=(',', ':'))
                    emit(dict(id=request_id, event='result', documentResultFile=True))
                except Exception:
                    manifest.unlink(missing_ok=True)
                    raise
            else:
                emit(dict(id=request_id, event='result', data=result))
        except Exception as error:
            traceback.print_exc(file=sys.stderr)
            # Most large allocations are guarded by gpu_stage(), but keep the
            # protocol recoverable if CUDA raises from an incidental allocation
            # outside one of those stages. The next request can then retry at a
            # lower SAM resolution without restarting Cuttr.
            try:
                import torch
                if isinstance(error, torch.cuda.OutOfMemoryError):
                    torch.cuda.empty_cache()
                    error = RuntimeError(
                        'Not enough GPU memory for this operation. Try a lower SAM 3 resolution '
                        'or close other GPU-heavy apps and retry. Your project has not been replaced.')
            except Exception as cleanup_error:
                print(f'[gpu] Failed to clear the CUDA cache after an error: {cleanup_error}', file=sys.stderr)
            emit(dict(id=request_id, event='error', message=str(error)))


if __name__ == '__main__':
    serve()
