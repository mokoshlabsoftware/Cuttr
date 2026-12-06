"""Editable layers whose pixels and Bézier bounds have independent lifetimes."""
import hashlib
import copy
import math
import uuid
from collections import OrderedDict
from functools import cached_property

import numpy as np
from layer_paint import paint_assets, paint_over, read_paint
from PIL import Image, ImageChops, ImageFilter
from psd_tools.api.layers import Group, PixelLayer
from cast_shadow import measured_alpha, remove_shadow, shadow_paint

from psd_export import prepare_masked_layer
from regions import rasterize_coverage, region_bounds, trace_region
from separation import carve_islands, combine_carve_islands, name_carve_islands
from workspace_edges import (edges, is_contact_junction, link_outline_edges, register_divide_contacts,
                             restore_stitched_guides, synchronize_outline_edges, unlink_outline_edge)
from reconstruction import fill_buckets, fill_color_buckets, fill_coverage, reconstruction_effect, patch_image, resolve_effect
from filler_preview import FillerPreview, coarse_fill
from layer_effects import apply_effects, correct_reconstruction
from folder_effects import folder_composites
from layer_stack import insert_after, render_tree, stack_ids
from shape_offset import offset_coverage, expanded_bounds
from region_expand import outline_region
from extraction_settings import fill_defaults
from surface_fill import surrounding_tiles
import merge_dependencies
import layer_recipe


DEFAULT_FILLER_SETTINGS = dict(samplingRadius=21, donorInset=9, distanceBlur=20, crossBlur=0)


class LayerWorkspace:
    @cached_property
    def _render_images(self):
        self._render_bytes = 0
        return OrderedDict()

    def _cached_image(self, key, build):
        cache = self._render_images
        if key in cache:
            cache.move_to_end(key)
            return cache[key][0]
        image = build()
        size = image.width * image.height * len(image.getbands())
        budget = 128 * 1024**2
        if 0 < size <= budget:
            while self._render_bytes + size > budget:
                self._render_bytes -= cache.popitem(last=False)[1][1]
            cache[key] = image, size
            self._render_bytes += size
        return image

    def organize_initial_images(self, doc):
        folders = doc.setdefault('layerFolders', [])
        if any(f.get('isInitialImages') for f in folders):
            return
        used = {row['id'] for row in [*doc['layers'], *folders]}
        identity = 'cuttr-initial-images'
        while identity in used:
            identity += '-source'
        folder = dict(id=identity, name='Initial images', scope='Source',
                      visible=True, isInitialImages=True)
        folders.insert(0, folder)
        layers = {layer['id']: layer for layer in doc['layers']}
        roots = {}
        for layer in layers.values():
            root = layer
            while root.get('parentId'):
                root = layers[root['parentId']]
            if layer['kind'] != 'group':
                roots.setdefault(root['id'], []).append(layer)
        for root_id, members in roots.items():
            originals = [l for l in members if not l.get('vectorSource') and not l.get('backing')
                         and not (l.get('layerOutline') or {}).get('edited')]
            if len(originals) == len(members):
                layers[root_id]['folderId'] = folder['id']
                for member in originals:
                    member['isInitialImage'] = True
            else:
                for member in originals:
                    member.update(isInitialImage=True, parentId=None, folderId=folder['id'])
        # Older split projects can carry shared backing art without a source row.
        assets = {(l['image'], l['left'], l['top']) for l in layers.values() if l.get('isInitialImage')}
        for layer in layers.values():
            backing = layer.get('vectorSource') or layer.get('backing')
            if not backing and layer['kind'] != 'group' and not layer.get('isInitialImage'):
                backing = layer
            if not backing:
                continue
            key = backing['image'], backing['left'], backing['top']
            if key in assets:
                continue
            with Image.open(self.path(backing['image'])) as opened:
                source = self.source_layer(opened.convert('RGBA'), 'layer-'+uuid.uuid4().hex, layer['name'],
                                           left=backing['left'], top=backing['top'], visible=False)
            source.update(image=backing['image'], isInitialImage=True, folderId=folder['id'])
            doc['layers'].insert(0, source)
            assets.add(key)

    def create_workspace_folder(self, doc, name, layer_ids=(), parent_folder_id=None):
        self.validate(doc)
        name = name.strip()
        if not doc.get('layerWorkspace') or not name:
            raise ValueError('Enter a folder name in an editable layer project.')
        if len(set(layer_ids)) != len(layer_ids):
            raise ValueError('Use each layer ID only once.')
        selected = [layer for layer in doc['layers'] if layer['id'] in layer_ids and not layer.get('parentId')]
        if any(l.get('isInitialImage') for l in selected) or any(
                f.get('isInitialImages') and (f['id'] == parent_folder_id or
                any(l.get('folderId') == f['id'] for l in selected)) for f in doc.get('layerFolders', [])):
            raise ValueError('Initial images stay in their source folder.')
        if len(selected) != len(layer_ids):
            raise ValueError('Choose layers at the top level of the project or a custom folder.')
        if parent_folder_id is not None and not any(
                f['id'] == parent_folder_id and f['scope'] == 'Source' for f in doc.get('layerFolders', [])):
            raise ValueError('Choose an existing layer folder as the parent.')
        folder = dict(id='folder-' + uuid.uuid4().hex, name=name, scope='Source', visible=True,
                      parentFolderId=parent_folder_id)
        doc.setdefault('layerFolders', []).append(folder)
        for layer in selected:
            layer['folderId'] = folder['id']
        self.validate(doc)
        return folder

    def layer_outline(self, layer, doc, geometry=None, offset=(0, 0), image=None):
        layer_id = layer['id']
        outline = dict(id='outline:' + layer_id, layerId=layer_id, prompt='',
                       cacheKey=layer['fingerprint'], isAlpha=True,
                       edited=bool(geometry and geometry.get('edited')), contours=[])
        if geometry is not None and 'contours' in geometry:
            outline['contours'] = copy.deepcopy(geometry['contours'])
            for contour in outline['contours']:
                for vertex in contour['vertices']:
                    for x, y in (('x', 'y'), ('inX', 'inY'), ('outX', 'outY')):
                        vertex[x] -= offset[0]
                        vertex[y] -= offset[1]
                    # The piece owns its curves and can freely move every handle.
                    for key in ('seamId', 'junctionId', 'seamReverse'):
                        vertex.pop(key, None)
            return outline
        if layer['hasPixels']:
            if image is None:
                with Image.open(self.path(layer['image'])) as source:
                    alpha = np.asarray(source.getchannel('A'))
            else:
                alpha = np.asarray(image.getchannel('A'))
            outline['contours'] = trace_region(alpha > 0, alpha, layer_id, is_alpha=True, compact=True, synthesize=not layer.get('isInitialImage', False),
                                               **self.curve_options(doc))['contours']
        return outline

    def open_layer_workspace(self, doc):
        """Upgrade legacy projects in memory and fill in missing outline data."""
        self.validate(doc)
        if not doc.get('layerWorkspace'):
            converted = False
            # A completed legacy stack already describes the author's pieces.
            # For pending edits, keep the editable selections on the old layer.
            if doc.get('hasProcessed') and not doc.get('outputStale'):
                for layer in list(doc['layers']):
                    outputs = [e for e in doc['outputs'] if e['layerId'] == layer['id'] and e.get('image')]
                    if not outputs:
                        continue
                    pieces = []
                    groups = {}
                    for folder in doc.get('layerFolders', []):
                        if folder['scope'] != 'Output' or folder.get('sourceLayerId') != layer['id']:
                            continue
                        group = self.source_layer(Image.new('RGBA', (1, 1)), folder['id'], folder['name'],
                                                  kind='group', parent_id=layer.get('parentId'),
                                                  visible=layer.get('outputVisible', True) and folder['visible'])
                        group['folderId'] = layer.get('folderId')
                        groups[folder['id']] = group
                        pieces.append(group)
                    for output in outputs:
                        with Image.open(self.path(output['image'])) as pixels:
                            image = pixels.convert('RGBA')
                        offset = output['left'] - layer['left'], output['top'] - layer['top']
                        identity = uuid.uuid5(uuid.NAMESPACE_URL, f"cuttr:{layer['id']}:{output['id']}").hex
                        piece = self.workspace_piece(doc, layer, image, offset,
                                                     output.get('displayName') or output['prompt'],
                                                     output.get('region'), len(pieces), identity)
                        folder = groups.get(output.get('folderId'))
                        if folder:
                            piece.update(parentId=folder['id'], folderId=None)
                        piece['visible'] = bool(output.get('visible', True) and (folder or layer.get('outputVisible', True)))
                        pieces.append(piece)
                    self.replace_workspace_layer(doc, layer, pieces)
                    converted = True
            doc.update(layerWorkspace=True, sourcePsd=None, sourcePreview=None,
                       mode='Nodes' if doc.get('mode') == 'Nodes' and not converted else 'Source',
                       outputs=[], results=[], outputBuilds={}, maskAdjustments=[],
                       hasProcessed=False, outputStale=False, metrics=None)
            doc['layerFolders'] = [f for f in doc.get('layerFolders', []) if f['scope'] == 'Source']
        self.organize_initial_images(doc)
        # Older Divide wrote complementary ownership regions in a common branch
        # before there was a persisted latent flag. A copied child alone is
        # insufficient evidence: visible parents can also own hair and shadows.
        children = {}
        for piece in doc['layers']:
            children.setdefault(piece.get('vectorParentId'), []).append(piece)
        for source in doc['layers']:
            if 'isLatent' in source or source.get('visible'):
                continue
            derived = children.get(source['id'], [])
            by_folder = {}
            for child in derived:
                if child.get('vectorOwnership') and child.get('vectorOwnershipReference'):
                    folder = child.get('folderId')
                    by_folder[folder] = by_folder.get(folder, 0) + 1
            if any(count >= 2 for count in by_folder.values()) or (source.get('isInitialImage') and
                    len(derived) >= 2 and any(child.get('vectorExclusion') for child in derived)):
                source['isLatent'] = True
        refresh_masks = set()
        for layer in doc['layers']:
            for index, patch in enumerate(layer.get('reconstructions', [])):
                if 'effects' not in patch:
                    with Image.open(self.path(patch['image'])) as opened:
                        legacy = reconstruction_effect(layer['id'], opened.convert('RGBA').getchannel('A'), 0, 0)
                    legacy['legacyBaked'] = True
                    identity = uuid.uuid5(uuid.NAMESPACE_URL, f"cuttr:{layer['id']}:patch:{index}").hex
                    legacy['id'] = 'effect:' + identity
                    legacy['shape']['id'] = 'reconstruction:' + identity
                    for loop_index, contour in enumerate(legacy['shape']['contours']):
                        for vertex_index, vertex in enumerate(contour['vertices']):
                            vertex['id'] = f'{identity}-{loop_index}-{vertex_index}'
                    patch.update(id=identity, effects=[legacy], visible=True)
                for effect in patch['effects']:
                    if effect['kind'] == 'reconstruction' and effect.get('maskRenderVersion', 1) < 2:
                        if patch.get('visible', True) and effect.get('visible', True) and (effect['outlinePx'] or effect['featherPx']):
                            refresh_masks.add(layer['id'])
                        effect['maskRenderVersion'] = 2
            if layer['kind'] != 'group' and layer.get('layerOutline') is None:
                self.progress(f"Tracing layer outline / {layer['name']}", 0, 0)
                layer['layerOutline'] = self.layer_outline(layer, doc)
        layer_recipe.ensure_recipe(doc)
        register_divide_contacts(doc['layers'])
        repaired=restore_stitched_guides(doc['layers'])
        if repaired:
            self.update_workspace_cuts(doc,repaired | refresh_masks)
        else:
            if refresh_masks:
                self.render_workspace_dependencies(doc, refresh_masks)
            self.validate(doc)
        return doc

    def export_workspace_layers(self, doc, psd, masked, ring):
        layers = doc['layers']
        verification = []
        composites = folder_composites(self, doc)

        by_id = {l['id']: l for l in layers}
        def has_pixel_edits(layer):
            while layer:
                if layer.get('commonEdgeWidths') or layer.get('commonAreas') or layer.get('paint') or layer.get('mergeInputs') or layer.get('fillerOutline') or layer.get('reconstructions') or any(f.get('visible',True) for f in layer.get('effects', [])):
                    return True
                layer = by_id.get(layer.get('vectorParentId'))
            return False

        def append_composite(owner, group):
            if owner['id'] not in composites:
                return False
            if composite := composites[owner['id']]:
                append_layer(dict(composite, id='', name=owner['name'], visible=True, kind='pixel', hasPixels=True), group)
            return True

        def append_layer(layer, parent, ancestors_visible=True, rendered=None):
            if layer.get('isLatent'):
                return
            if not layer['hasPixels']:
                return
            self.progress(f"Exporting {layer['name']}", len(verification), len(layers))
            pixels = rendered
            if pixels is None:
                with Image.open(self.path(layer['image'])) as opened:
                    pixels = opened.convert('RGBA')
            left, top = layer['left'], layer['top']
            mask = None
            if masked:
                backing = layer.get('backing')
                if backing and not has_pixel_edits(layer):
                    with Image.open(self.path(backing['image'])) as opened:
                        original = opened.convert('RGBA')
                    coverage = Image.new('L', original.size)
                    coverage.paste(pixels.getchannel('A').point(lambda alpha: 255 if alpha else 0),
                                   (left - backing['left'], top - backing['top']))
                    prepared = prepare_masked_layer(original, coverage, Image.new('L', original.size),
                                                    backing, dict(prompt=layer['name']), ring)
                    pixels, mask, left, top = prepared.pixels, prepared.mask, prepared.left, prepared.top
                else:
                    mask = Image.new('L', pixels.size, 255)
            exported = PixelLayer.frompil(pixels, parent, name=layer['name'], left=left, top=top)
            exported.name=layer['name']
            exported.visible = layer['visible'] and ancestors_visible
            item = dict(left=left, top=top, width=pixels.width, height=pixels.height, visible=exported.visible)
            if rendered is not None and not masked:
                item['renderedDigest'] = hashlib.sha256(pixels.tobytes()).digest()
            if mask is not None:
                exported.create_mask(mask, left=left, top=top)
                item.update(pixels=hashlib.sha256(pixels.tobytes()).digest(),
                            mask=hashlib.sha256(mask.tobytes()).digest())
            verification.append(item)
        owners = by_id | {f['id']: f for f in doc.get('layerFolders', [])}

        def append_nodes(nodes, parent):
            for key, children, skipped in nodes:
                owner = owners[key]
                visible = all(owners[f]['visible'] for f in skipped)
                if children is None:
                    append_layer(owner, parent, visible)
                else:
                    group = Group.new(parent, name=owner['name'])
                    group.name = owner['name']
                    group.visible = owner['visible'] and visible
                    if not append_composite(owner, group):
                        append_nodes(children, group)

        append_nodes(render_tree(doc), psd)
        # Render the full attachment stack even when its owner or attachment is hidden.
        for owner in layers:
            if not owner.get('reconstructions'):
                continue
            silhouette = None
            if any(p.get('effects') is None or any(f.get('legacyBaked') for f in p['effects'])
                   for p in owner['reconstructions']):
                if owner.get('vectorSource') and not owner.get('castShadow'):
                    base, _ = self.render_workspace_piece(doc,owner,stages=True)
                    silhouette = base.getchannel('A')
                else:
                    with Image.open(self.path(owner['image'])) as opened:
                        silhouette = opened.getchannel('A')
            for index, (pixels,(dx,dy)) in enumerate(self.reconstruction_patches(
                    owner,silhouette,include_hidden=True),1):
                suffix = f" - Reconstruction {index}"
                tile = dict(id='', name=owner['name'][:255-len(suffix)]+suffix,hasPixels=True,
                            left=owner['left']+dx,top=owner['top']+dy,
                            visible=False, kind='pixel')
                append_layer(tile,psd,rendered=pixels)
        return verification

    def workspace_piece(self, doc, layer, image, offset, name, geometry, index, identity=None):
        piece = self.source_layer(image, 'layer-' + (identity or uuid.uuid4().hex), name,
                                  left=layer['left'] + offset[0], top=layer['top'] + offset[1],
                                  visible=layer['visible'], parent_id=layer.get('parentId'))
        piece['name'] = name
        if layer.get('isInitialImage'):
            piece['parentId'] = None
        piece.update(folderId=None if layer.get('isInitialImage') else layer.get('folderId'),
                     x=layer['x'], y=layer['y'] + index * 170)
        piece['layerOutline'] = self.layer_outline(piece, doc, geometry, offset, image)
        return piece

    @staticmethod
    def replace_workspace_layer(doc, layer, pieces):
        if pieces:
            insert_after(doc, layer['id'], (part['id'] for part in pieces))
        layer.update(visible=False, isLatent=True)
        position = doc['layers'].index(layer) + 1
        doc['layers'][position:position] = pieces

    def split_workspace_layer(self, doc, options, outline):
        layer = self.workspace_split_target(doc, options.get('layerId'))
        layer_id = layer['id']

        # Use the same evidence, saved curves and exclusive ownership as the cut
        # pipeline. The parent stays intact until a real split has completed.
        request = dict(doc, layers=[dict(layer, cut=True, parentId=None, folderId=None)],
                       layerFolders=[], outputs=[], results=[], outputBuilds={}, maskAdjustments=[],
                       connections=[link for link in doc['connections'] if link['layerId'] == layer_id],
                       maskOutline=0, maskFeather=0, artifactThreshold=0, minIslandAlpha=0)
        for field in ('sourceRegions', 'partRegions'):
            request[field] = [r for r in doc.get(field, []) if r['layerId'] == layer_id]
        prepared = self.output_from_saved_regions(request, outline=outline)
        entries = [e for e in prepared['outputs'] if not e.get('isUnlabeled') and e.get('ownershipMask')]
        matching = next((entry for entry in prepared['outputs'] if entry.get('isUnlabeled')), {})
        return self.split_workspace_pixels(doc, layer, entries, matching)

    def workspace_split_target(self, doc, layer_id):
        self.validate(doc)
        layer = next((item for item in doc['layers'] if item['id'] == layer_id and item['hasPixels']
                      and item['kind'] != 'group'), None)
        if not doc.get('layerWorkspace') or layer is None:
            raise ValueError('Select a pixel layer to split.')
        return layer

    def divide_workspace_layer(self, doc, layer_id, first_name, remainder_name, *, filename=None,
                               region_id=None, space='auto', bounds=None, island_area_percent=5, min_loop_area=16,
                               split_remainder=True, island_counts=None, first_on_top=False, alpha_magnet_px=0,
                               outline_expansion_px=0, fill_settings=None):
        source = self.workspace_split_target(doc, layer_id)
        names = [name.strip() for name in (first_name, remainder_name)]
        if not all(names) or names[0].casefold() == names[1].casefold():
            raise ValueError('Give the two parts distinct names.')
        if (filename is None) == (region_id is None):
            raise ValueError('Choose one mask for the first part.')
        registered = None
        if filename is not None:
            mask, registered = self.read_workspace_mask(doc, source, filename, names[0], space, bounds, trace=False)
        else:
            region = next((r for r in doc.get('sourceRegions', []) if r['id'] == region_id and
                           r['layerId'] == layer_id and not r.get('deleted') and not r.get('isAlpha')), None)
            if region is None:
                raise ValueError('Choose a first-part region on the selected layer.')
            mask = rasterize_coverage(region, (source['width'], source['height']))
            if extent := region_bounds(region):
                l,t,r,b=extent
                l=max(-source['left'],math.floor(l))
                t=max(-source['top'],math.floor(t))
                r=min(doc['width']-source['left'],math.ceil(r))
                b=min(doc['height']-source['top'],math.ceil(b))
                if r>l and b>t and (l<0 or t<0 or r>source['width'] or b>source['height']):
                    registered=(self.workspace_curve_mask(region,(0,0),(l,t,r-l,b-t)),(l,t))
        with Image.open(self.path(source['image'])) as opened:
            image = opened.convert('RGBA')
        visible = np.asarray(image.getchannel('A')) > 0
        evidence, offset = registered if registered is not None else (mask,(0,0))
        if type(alpha_magnet_px) is not int or not 0 <= alpha_magnet_px <= 64:
            raise ValueError('Alpha magnet distance must be 0 to 64 source pixels.')
        magnet = None
        if alpha_magnet_px and (source.get('layerOutline') or {}).get('contours') and mask.getbbox():
            from alpha_magnet import AlphaMagnet
            magnet = AlphaMagnet(source['layerOutline'],alpha_magnet_px)
            magnet_box=mask.getbbox()
            mask = magnet.expand(mask,visible,self.curve_options(doc)['tolerance'])
        first = outline_region(np.asarray(mask) >= 128, outline_expansion_px)
        from divide_topology import DivideFitter, bridge_seam_fringes, extend_named_mask, remove_corner_specks, repair_seam_pinholes, trace_owner
        from outline_artifacts import clean_divide_outline
        labels = np.zeros(visible.shape, dtype=np.int32)
        soft = np.zeros(visible.shape, dtype=bool)
        pieces, boxes = [], []
        for name, side in zip(names, (first, ~first)):
            islands = carve_islands(visible & side, island_area_percent)
            if not islands:
                raise ValueError('Both named parts must contain visible pixels.')
            if island_counts is not None:
                island_counts.append(len(islands))
            outputs = (name_carve_islands(islands, name) if name == names[1] and split_remainder
                       else [(name, combine_carve_islands(islands))])
            for label, (box, pixels) in outputs:
                rgba = Image.new('RGBA', (box[2]-box[0], box[3]-box[1]))
                rgba.paste(image.crop(box), (0, 0), Image.fromarray(pixels))
                owner = len(pieces)+1
                piece = self.build_workspace_piece(doc, source, label, rgba, box, {'contours':[]}, owner)
                piece['vectorOwnership'] = trace_region(pixels, pixels, piece['id'], tolerance=.1)
                x,y,r,b = box
                labels[y:b,x:r][pixels] = owner
                alpha = np.asarray(rgba.getchannel('A'))
                soft[y:b,x:r] |= pixels & (alpha < max(1, round(float(alpha.max())*.125)))
                boxes.append(box)
                piece['visible'] = True
                pieces.append(piece)
        # Trim soft silhouette noise, retaining every edge with two actual owners.
        for axis in (labels, labels.T):
            shared = (axis[1:] != 0) & (axis[:-1] != 0) & (axis[1:] != axis[:-1])
            trim = soft if axis is labels else soft.T
            trim[1:] &= ~shared
            trim[:-1] &= ~shared
        labels[soft] = 0
        repair_seam_pinholes(labels, first, min_loop_area, boxes)
        remove_corner_specks(labels, min_loop_area)
        bridge_seam_fringes(labels)
        origin=(source['left'],source['top'])
        if registered is not None:
            labels,boxes,origin=extend_named_mask(labels,boxes,registered,origin)
        tolerance = self.curve_options(doc)['tolerance']
        fitter = DivideFitter(tolerance)
        for owner,(piece,box) in enumerate(zip(pieces,boxes),1):
            rings = trace_owner(labels,box,owner,origin)
            piece['divideTrace'] = dict(tolerance=tolerance,rings=rings)
            outline = piece['layerOutline']
            outline['contours'] = fitter.contours(rings,(piece['left'],piece['top']),tolerance)
            if magnet:
                magnet.fit_piece(piece,source,visible,magnet_box)
            clean_divide_outline(outline,min_loop_area,island_area_percent,protect_seams=True)
            piece['vectorOwnershipReference'] = copy.deepcopy(outline)
            if owner > 1:
                # Each remainder, including a separated island, owns an independent fill.
                self.initialize_remainder_fill(piece, doc)
                if fill_settings is not None:
                    piece['fillerSettings'] = dict(fill_settings)
        fitter.validate_pairs()
        branch = dict(id='folder-'+uuid.uuid4().hex, scope='Source', visible=True, name=source['name'],
                      parentFolderId=None if source.get('isInitialImage') else source.get('folderId'))
        for piece in pieces:
            if not piece.get('parentId'):
                piece['folderId'] = branch['id']
        updated = dict(doc, layers=list(doc['layers']), layerFolders=[*doc['layerFolders'], branch])
        ordered = [*pieces[1:], pieces[0]] if first_on_top else pieces
        insert_after(updated, source['id'], (part['id'] for part in ordered))
        index = updated['layers'].index(source)
        updated['layers'][index:index+1] = [dict(source, visible=False, isLatent=True), *pieces]
        self.validate(updated)
        step = layer_recipe.division(source, pieces, names[1],
            branch=branch['id'], island_area_percent=island_area_percent, min_loop_area=min_loop_area,
            split_remainder=split_remainder)
        if first_on_top:
            step['firstOnTop'] = True
        if alpha_magnet_px:
            step['alphaMagnetPx'] = alpha_magnet_px
        if outline_expansion_px:
            step['outlineExpansionPx'] = outline_expansion_px
        if fill_settings is not None:
            step['fillDefaults'] = dict(fill_settings)
        step['mask'] = layer_recipe.pack_mask(source, evidence, offset)
        layer_recipe.ensure_recipe(doc).append(step)
        doc['layers'] = updated['layers']
        doc['layerFolders'] = updated['layerFolders']
        doc['stackOrder'] = updated['stackOrder']
        return pieces

    def split_workspace_with_mask(self, doc, filename, layer_id, name, space='auto', bounds=None):
        layer = self.workspace_split_target(doc, layer_id)
        mask, geometry = self.read_workspace_mask(doc, layer, filename, name, space, bounds)
        entry = dict(ownershipMask=self.png(mask, 'masks'), region=geometry, prompt=name)
        return self.split_workspace_pixels(doc, layer, [entry], {})

    def copy_workspace_pixels(self, doc, filename, layer_id, name, space='auto', bounds=None):
        layer = self.workspace_split_target(doc, layer_id)
        mask, geometry = self.read_workspace_mask(doc, layer, filename, name, space, bounds)
        return self.add_workspace_piece(doc, layer, name, mask, geometry)

    def reconstruction_source(self, doc, source):
        owner, patch, index = resolve_effect({l['id']: l for l in doc['layers']}, source)
        stack = patch['effects'][:index+1]
        unmasked = None if source.get('useEffectMask') else stack[-1]['id']
        clip = None
        if any(f['kind'] == 'reconstruction' and f.get('visible', True) and f.get('legacyBaked')
               and f['id'] != unmasked for f in stack):
            base, _ = self.render_workspace_piece(doc, owner, stages=True)
            clip = self.attachment_clip(owner, patch, base.getchannel('A'))
        return owner, patch, self.render_attachment_stack(patch, stack, clip, unmasked)

    def extract_from_reconstruction(self, doc, source, filename, name, space='auto', bounds=None):
        self.validate(doc)
        name = name.strip()
        if not doc.get('layerWorkspace') or not name:
            raise ValueError('Enter a layer name in an editable layer project.')
        owner, patch, pixels = self.reconstruction_source(doc, source)
        # Mask coordinates belong to the registered attachment, even if the owner
        # has since grown its frame or the embedded image is a different size.
        frame = dict(owner, **{k: patch[k] for k in ('left','top','width','height')}, visible=True)
        mask, _ = self.read_workspace_mask(doc, frame, filename, name, space, bounds, trace=False)
        box = mask.getbbox()
        if box is None or not ImageChops.multiply(mask, pixels.getchannel('A')).getbbox():
            raise ValueError('The mask selects no pixels from this reconstruction effect.')
        raw = pixels.crop(box)
        local_mask = mask.crop(box)
        evidence = np.asarray(local_mask) > 0
        selected = self.mask_source_pixels(raw, local_mask)
        piece = self.workspace_piece(doc, frame, selected, box[:2], name, {'contours': []}, 1)
        geometry = trace_region(evidence, evidence, piece['id'], is_alpha=True, compact=True, synthesize=True,
                                **self.curve_options(doc))
        piece['layerOutline'] = self.layer_outline(piece, doc, geometry)
        piece['vectorOwnership'] = trace_region(evidence, evidence, piece['id'], tolerance=.1)
        piece['vectorOwnershipReference'] = copy.deepcopy(piece['layerOutline'])
        piece['reconstructionSource'] = dict(source)
        piece['vectorSource'] = {k: patch[k] for k in ('left','top','width','height','image','pixelWidth','pixelHeight') if k in patch}
        local_frame = tuple(piece[k] for k in ('left','top','width','height'))
        coverage = self.cut_coverage(piece, local_frame, raw, True)
        self.store_workspace_render(piece, self.mask_source_pixels(raw, coverage))
        steps = layer_recipe.ensure_recipe(doc)
        insert_after(doc, owner['id'], [piece['id']])
        doc['layers'].insert(doc['layers'].index(owner) + 1, piece)
        self.validate(doc)
        steps.append(layer_recipe.extraction(owner,patch,source,piece,layer_recipe.pack_mask(frame,mask,(0,0))))
        return piece

    def carve_workspace_layer(self, doc, layer_id, name, filename=None, subtract_layer_id=None,
                              space='auto', bounds=None, island_area_percent=5):
        layer = self.workspace_split_target(doc, layer_id)
        if (filename is None) == (subtract_layer_id is None):
            raise ValueError('Choose a PNG mask or a layer outline to subtract.')
        if filename is not None:
            _, geometry = self.read_workspace_mask(doc, layer, filename, name, space, bounds)
        else:
            subtract = next((candidate for candidate in doc['layers'] if candidate['id'] == subtract_layer_id), None)
            if subtract is None or subtract is layer or not (outline := subtract.get('layerOutline')):
                raise ValueError('Choose another layer with an outline to subtract.')
            offset = layer['left'] - subtract['left'], layer['top'] - subtract['top']
            geometry = self.layer_outline(layer, doc, outline, offset)
        frame = tuple(layer[k] for k in ('left', 'top', 'width', 'height'))
        mask = self.workspace_curve_mask(geometry, frame[:2], frame)
        with Image.open(self.path(layer['image'])) as opened:
            source = opened.convert('RGBA')
        visible = np.asarray(source.getchannel('A')) > 0
        excluded = np.asarray(mask) >= 128
        if not (visible & excluded).any():
            raise ValueError('The subtraction mask does not cover any visible pixels on this layer.')
        islands = carve_islands(visible & ~excluded, island_area_percent)
        if not islands:
            raise ValueError('The subtraction leaves no visible pixels on this layer.')
        pieces = []
        for piece_name, (box, island) in name_carve_islands(islands, name):
            image = Image.new('RGBA', (box[2] - box[0], box[3] - box[1]))
            image.paste(source.crop(box), (0, 0), Image.fromarray(island))
            piece = self.build_workspace_piece(doc, layer, piece_name, image, box, None, len(pieces)+1)
            exclusion = self.layer_outline(piece, doc, geometry, box[:2])
            # A source-coordinate seed identifies this exact component even if the
            # bounding boxes of two islands overlap. Holes keep their source alpha.
            y = int(island.sum(axis=1).argmax())
            xs = np.flatnonzero(island[y])
            x = xs[len(xs)//2]
            exclusion['islandSeed'] = [int(x) + piece['left'], int(y) + piece['top']]
            exclusion['islandAreaPercent'] = island_area_percent
            piece['vectorExclusion'] = exclusion
            self.render_workspace_piece(doc, piece)
            pieces.append(piece)
        position = doc['layers'].index(layer) + 1
        doc['layers'][position:position] = pieces
        self.validate(doc)
        return pieces

    def add_workspace_piece(self, doc, layer, name, mask, geometry):
        with Image.open(self.path(layer['image'])) as opened:
            source = opened.convert('RGBA')
        visible = ImageChops.multiply(source.getchannel('A'), mask)
        crop = visible.getbbox()
        if crop is None:
            raise ValueError('The mask does not select any visible pixels on this layer.')
        pixels = Image.new('RGBA', (crop[2] - crop[0], crop[3] - crop[1]))
        pixels.paste(source.crop(crop), (0, 0), mask.crop(crop))
        copied = self.build_workspace_piece(doc, layer, name, pixels, crop, geometry, 1)
        self.render_workspace_piece(doc, copied)
        doc['layers'].insert(doc['layers'].index(layer) + 1, copied)
        self.validate(doc)
        return copied

    def fill_shape_from_outline(self, piece, doc):
        # The editable cut has already passed through shape synthesis. Ownership
        # carries every raster edge and is only suitable for sampling pixels.
        shape = self.layer_outline(piece, doc, piece['layerOutline'])
        shape['id'] = 'filler:' + piece['id']
        for contour in shape['contours']:
            for vertex in contour['vertices']:
                vertex['id'] = uuid.uuid4().hex
        return shape

    def initialize_remainder_fill(self, piece, doc):
        piece.update(fillerOutline=self.fill_shape_from_outline(piece, doc), fillShapeFromCut=True)

    @staticmethod
    def unchanged_remainder_fill(layer):
        if not layer.get('fillShapeFromCut') or layer.get('fillOccluderId') or layer.get('fillerIsSilhouette'):
            return False
        fill = layer.get('fillerOutline')
        owned = layer.get('vectorOwnership')
        if fill and any(c.get('alphaBoxBlur',0) for c in fill['contours']):
            return False
        if not fill or not owned or fill.get('edited') or fill.get('pushPull'):
            return False
        def curves(shape):
            return [(c.get('fillGroup', 0), [tuple(v[k] for k in ('x','y','inX','inY','outX','outY'))
                                            for v in c['vertices']]) for c in shape['contours']]
        baseline = layer.get('vectorOwnershipReference') or layer.get('layerOutline')
        current = curves(fill)
        return (baseline is not None and current == curves(baseline)) or current == curves(owned)

    def build_workspace_piece(self, doc, layer, name, pixels, crop, geometry, index):
        copied = self.workspace_piece(doc, layer, pixels, crop[:2], name, geometry, index)
        vector_source = layer.get('vectorSource')
        copied['vectorSource'] = copy.deepcopy(vector_source or {
            key: layer[key] for key in ('image', 'left', 'top', 'width', 'height')})
        copied['vectorParentId'] = layer['id']
        if vector_source:
            copied['vectorClips'] = copy.deepcopy(layer.get('vectorClips', []))
            copied['vectorClips'].append(dict(left=layer['left'], top=layer['top'], region=layer['layerOutline']))
        return copied

    def set_workspace_filler(self, doc, layer_id, filename=None, bounds=None, occluder_id=None, enabled=True,
                             curve_tolerance=None, curve_max_span=None, full_silhouette=None):
        layer = self.workspace_split_target(doc, layer_id)
        if layer.get('isInitialImage'):
            raise ValueError('Initial images are read-only.')
        if not enabled:
            if not layer.get('fillerOutline'):
                return layer
            layer.update(fillerOutline=None, fillOccluderId=None, fillerIsSilhouette=False)
            layer.pop('fillerSettings', None)
        else:
            if layer.get('castShadow') and (occluder_id is not None or full_silhouette):
                raise ValueError('A shadow extension uses the covering layer assigned to its receiver.')
            if occluder_id is not None and not any(candidate['id'] == occluder_id and not candidate.get('castShadow') and
                    candidate.get('vectorParentId') == layer_id for candidate in doc['layers']):
                raise ValueError('Choose a direct dependent layer as the occluder.')
            if not layer.get('vectorSource'):
                layer['vectorSource'] = {key: layer[key] for key in ('image', 'left', 'top', 'width', 'height')}
            if filename is not None:
                fitting = dict(doc)
                if curve_tolerance is not None:
                    fitting['curveTolerance'] = curve_tolerance
                if curve_max_span is not None:
                    fitting['curveMaxSpan'] = curve_max_span
                _, geometry = self.read_workspace_mask(fitting, layer, filename, 'Filler', 'auto', bounds)
                if not geometry['contours']:
                    raise ValueError('The fill shape mask is empty.')
                shape = self.layer_outline(layer, doc, geometry)
            else:
                shape = copy.deepcopy(layer.get('fillerOutline') or layer['layerOutline'])
            for contour in shape['contours']:
                for vertex in contour['vertices']:
                    for key in ('seamId', 'junctionId', 'seamReverse'):
                        vertex.pop(key, None)
            shape['id'] = 'filler:' + layer_id
            if not layer.get('fillerOutline') or self.unchanged_remainder_fill(layer):
                layer['fillerSettings'] = fill_defaults() | (layer.get('fillerSettings') or {})
                if full_silhouette is None:
                    full_silhouette = not layer.get('castShadow')
            layer.update(fillerOutline=shape, fillOccluderId=occluder_id)
            if full_silhouette is not None:
                layer['fillerIsSilhouette'] = full_silhouette
        layer.pop('fillShapeFromCut', None)
        self.edit_workspace_outline(doc, layer_id)
        return layer

    def workspace_fill_mask(self, geometry, origin, frame):
        if not any(c.get('alphaBoxBlur',0) for c in geometry['contours']):
            return self.workspace_curve_mask(geometry,origin,frame)
        groups={}
        for contour in geometry['contours']:
            groups.setdefault(contour.get('fillGroup',0),[]).append(contour)
        x,y,w,h=frame
        combined=Image.new('L',(w,h))
        for contours in groups.values():
            group=dict(geometry,contours=contours)
            radius=contours[0].get('alphaBoxBlur',0)
            if type(radius) is not int or not 0<=radius<=128:
                raise ValueError('Fill shape alpha blur must be 0 to 128 pixels.')
            if radius:
                # Scale the entire group, including holes, about one fixed
                # layer-local center. Its editable control points stay intact.
                l,t,r,b = region_bounds(group)
                cx,cy = (l+r)/2,(t+b)/2
                scale = contours[0].get('blurScalePercent',90) / 100
                scaled = []
                for contour in contours:
                    vertices = []
                    for v in contour['vertices']:
                        point = dict(v)
                        for k in ('x','inX','outX'):
                            point[k] = cx + scale*(v[k]-cx)
                        for k in ('y','inY','outY'):
                            point[k] = cy + scale*(v[k]-cy)
                        vertices.append(point)
                    scaled.append(dict(contour,vertices=vertices))
                group = dict(group,contours=scaled)
            l,t,r,b=expanded_bounds(group,region_bounds(group))
            left=max(x,origin[0]+math.floor(l)-radius-1)
            top=max(y,origin[1]+math.floor(t)-radius-1)
            right=min(x+w,origin[0]+math.ceil(r)+radius+1)
            bottom=min(y+h,origin[1]+math.ceil(b)+radius+1)
            if right<=left or bottom<=top:continue
            # The extra halo makes cropped previews agree with the full layer.
            tile=(left-radius,top-radius,right-left+2*radius,bottom-top+2*radius)
            mask=self.workspace_curve_mask(group,origin,tile)
            if radius:
                edge=mask.filter(ImageFilter.BoxBlur(radius)).point(lambda v:min(255,2*v))
                mask=ImageChops.lighter(mask,edge).crop((radius,radius,mask.width-radius,mask.height-radius))
            box=(left-x,top-y,right-x,bottom-y)
            combined.paste(ImageChops.lighter(combined.crop(box),mask),box[:2])
        return combined

    def set_fill_group_blur(self,doc,layer_id,group,radius):
        if type(group) is not int or type(radius) is not int or not 0<=radius<=128:
            raise ValueError('Choose a Fill shape group and a blur radius from 0 to 128 pixels.')
        layer=self.workspace_split_target(doc,layer_id)
        contours=[c for c in (layer.get('fillerOutline') or {}).get('contours',[]) if c.get('fillGroup',0)==group]
        if not contours or layer.get('isInitialImage'):
            raise ValueError('Choose an existing editable Fill shape group.')
        for c in contours:c['alphaBoxBlur']=radius
        self.update_workspace_cuts(doc,{layer_id})

    def workspace_curve_mask(self, geometry, origin, frame, *, push_pull=None):
        x, y, width, height = frame
        amount = geometry.get('pushPull', 0) if push_pull is None else push_pull
        pad = abs(amount)
        dx, dy = x - origin[0], y - origin[1]
        digest = hashlib.sha256()
        fields = ('x', 'y', 'inX', 'inY', 'outX', 'outY')
        for contour in geometry['contours']:
            vertices = contour['vertices']
            digest.update(np.asarray((len(vertices), contour.get('fillGroup', 0)), dtype='int64').tobytes())
            digest.update(np.asarray([[v[k] for k in fields] for v in vertices], dtype='float64').tobytes())

        def render():
            shifted = geometry
            if dx != pad or dy != pad:
                shifted = copy.deepcopy(geometry)
                for contour in shifted['contours']:
                    for v in contour['vertices']:
                        for k in fields[::2]:
                            v[k] -= dx - pad
                        for k in fields[1::2]:
                            v[k] -= dy - pad
            coverage = rasterize_coverage(shifted, (width+2*pad, height+2*pad), tile=width<=256 and height<=256)
            return offset_coverage(coverage, amount) if amount else coverage

        return self._cached_image(('coverage', digest.digest(), dx, dy, width, height, amount), render)

    def separate_workspace_shadow(self, doc, receiver_id, name, filename, bounds, settings):
        receiver = self.workspace_split_target(doc, receiver_id)
        if not receiver.get('fillOccluderId') or not receiver.get('fillerOutline'):
            raise ValueError('Choose a receiving layer with a fill shape and its covering layer assigned.')
        name = name.strip()
        if not name:
            raise ValueError('Name the shadow layer.')
        shadow_paint(settings)
        mask, shape = self.read_workspace_mask(doc, receiver, filename, name, 'auto', bounds)
        if not mask.getbbox() or not shape['contours']:
            raise ValueError('The shadow mask is empty.')
        with Image.open(self.path(receiver['image'])) as opened:
            pixels = self.mask_source_pixels(opened.convert('RGBA'), mask)
        if not pixels.getbbox():
            raise ValueError('The shadow mask misses the receiving layer.')
        frame = tuple(receiver[k] for k in ('left', 'top', 'width', 'height'))
        caster = next(item for item in doc['layers'] if item['id'] == receiver['fillOccluderId'])
        exposure = ImageChops.subtract(pixels.getchannel('A'), self.projected_outline(caster, 'layerOutline', frame))
        paint, _, _ = measured_alpha(pixels, np.asarray(exposure), settings)
        if not paint.any():
            raise ValueError('Select visible shaded pixels on the receiving layer.')
        piece = self.build_workspace_piece(doc, receiver, name, pixels, (0, 0, *pixels.size), shape, 1)
        piece['castShadow'] = settings
        piece['vectorOwnershipReference'] = copy.deepcopy(piece['layerOutline'])
        filler = self.layer_outline(piece, doc, receiver['fillerOutline'])
        filler['id'] = 'filler:' + piece['id']
        piece.update(fillerOutline=filler, visible=True)
        insert_after(doc, receiver['id'], [piece['id']])
        doc['layers'].insert(doc['layers'].index(receiver) + 1, piece)
        self.update_workspace_cuts(doc, {receiver_id, piece['id']})
        return piece

    def projected_outline(self, layer, field, frame):
        render=self.workspace_fill_mask if field=='fillerOutline' else self.workspace_curve_mask
        return render(layer[field], (layer['left'], layer['top']), frame)

    def render_cast_shadow(self, doc, layer, frame, receiver_pixels):
        parent = next(item for item in doc['layers'] if item['id'] == layer['vectorParentId'])
        original, _ = self.workspace_source_pixels(doc, parent, frame)
        caster = next((item for item in doc['layers'] if item['id'] == parent.get('fillOccluderId')), None)
        outline = np.asarray(self.projected_outline(layer, 'layerOutline', frame))
        reference = np.asarray(self.projected_outline(layer, 'vectorOwnershipReference', frame))
        alpha, opacity, tint = measured_alpha(original, np.minimum(outline, reference), layer['castShadow'])
        # An edited outline can add shadow beyond the sampled paint.
        visible = alpha + opacity * (outline - np.minimum(outline, reference))
        if caster is not None:
            cover = np.asarray(self.projected_outline(caster, 'layerOutline', frame)) / np.float32(255)
            extension = (np.asarray(self.projected_outline(layer, 'fillerOutline', frame))
                         if layer.get('fillerOutline') else 0)
            visible = visible * (1 - cover) + opacity * extension * cover
        result = Image.new('RGBA', original.size, (*map(int, tint), 255))
        coverage = Image.fromarray(np.rint(visible).clip(0, 255).astype(np.uint8))
        return self.mask_source_pixels(result, ImageChops.multiply(coverage, receiver_pixels.getchannel('A')))

    @staticmethod
    def mask_source_pixels(source, coverage):
        # PNG stores straight RGB. Apply coverage only to alpha, keeping
        # partly covered pixels the same color as the source artwork.
        alpha = (np.asarray(source.getchannel('A'), dtype=np.uint16) * np.asarray(coverage) + 127) // 255
        result = source.copy()
        result.putalpha(Image.fromarray(alpha.astype(np.uint8)))
        result.paste((0, 0, 0, 0), mask=result.getchannel('A').point(lambda a: 0 if a else 255))
        return result

    def workspace_source_pixels(self, doc, layer, frame):
        left, top, width, height = frame
        if source := layer.get('reconstructionSource'):
            _, patch, pixels = self.reconstruction_source(doc, source)
            x, y = left - patch['left'], top - patch['top']
            return pixels.crop((x,y,x+width,y+height)), True
        parent = next((candidate for candidate in doc['layers'] if candidate['id'] == layer.get('vectorParentId')), None)
        if parent is not None and parent.get('fillOccluderId') == layer['id']:
            # The occluder continues to sample the artwork below the underpaint.
            raw, _ = self.workspace_source_pixels(doc, parent, frame)
            mask = self.workspace_curve_mask(parent['layerOutline'], (parent['left'], parent['top']), frame)
            return self.mask_source_pixels(raw, mask), True
        source = parent or layer['vectorSource']
        path = self.path(source['image'])
        x, y = left - source['left'], top - source['top']
        box = (x, y, x + width, y + height)

        def read_crop():
            if width <= 256 and height <= 256 and source['width']*source['height']*4 <= 96*1024**2:
                def decode():
                    with Image.open(path) as opened:
                        return opened.convert('RGBA')
                original = self._cached_image(('decoded-source',path,stat.st_mtime_ns,stat.st_size),decode)
                return original.crop(box)
            with Image.open(path) as opened:
                return opened.crop(box).convert('RGBA')

        stat = path.stat()
        pixels = self._cached_image(('source', path, stat.st_mtime_ns, stat.st_size, box), read_crop)
        return pixels.copy(), parent is not None

    def workspace_outline_edge(self, layer, frame):
        from scipy.ndimage import binary_erosion
        x, y, width, height = frame
        # A curve may cross the crop. Look one pixel past it so a crop boundary
        # through solid artwork cannot become a sampling edge.
        coverage = np.asarray(self.projected_outline(layer, 'layerOutline', (x-1, y-1, width+2, height+2)))
        core = coverage >= 128
        edge = (coverage > 0) & ((coverage < 255) | ~binary_erosion(core))
        return edge[1:-1, 1:-1]

    def strand_donor_tiles(self, filler, frame, rendered, occluder, doc=None):
        """Extend each strand's local paint bands across its own attachment."""
        from scipy.ndimage import distance_transform_edt
        groups = {}
        for contour in filler['contours']:
            if contour.get('sampleStrandColor') or contour.get('surfaceDonorId'):
                groups.setdefault(contour.get('fillGroup',0), []).append(contour)
        if not groups:
            return
        source = np.asarray(rendered)
        for contours in groups.values():
            shape = dict(filler, contours=contours)
            l,t,r,b = expanded_bounds(shape,region_bounds(shape))
            pad = max(c.get('alphaBoxBlur',0) for c in contours) + 3
            donor_id=contours[0].get('surfaceDonorId')
            if donor_id:
                # Sample the original cut of the reviewed material, including
                # the sides that subsequently became separate moving strands.
                reach=20
                left,top=frame[0]+math.floor(l)-reach,frame[1]+math.floor(t)-reach
                width,height=math.ceil(r-l)+2*reach+2, math.ceil(b-t)+2*reach+2
                tile=(left,top,width,height)
                donor=self.workspace_split_target(doc,donor_id)
                raw,has_parent=self.workspace_source_pixels(doc,donor,tile)
                evidence=np.asarray(self.mask_source_pixels(raw,self.cut_coverage(donor,tile,raw,has_parent)))
                footprint=np.asarray(self.workspace_fill_mask(shape,frame[:2],tile))>0
                support=evidence[:,:,3]>=128
                for dx,dy,coverage,colors in surrounding_tiles(evidence,footprint & ~support,support,reach):
                    yield left-frame[0]+dx,top-frame[1]+dy,np.asarray(coverage),colors
                continue
            x,y = max(0,math.floor(l)-pad), max(0,math.floor(t)-pad)
            right,bottom = min(frame[2],math.ceil(r)+pad),min(frame[3],math.ceil(b)+pad)
            if right <= x or bottom <= y:
                continue
            tile = (frame[0]+x,frame[1]+y,right-x,bottom-y)
            footprint = np.asarray(self.workspace_fill_mask(shape,frame[:2],tile))
            pixels = source[y:bottom,x:right]
            weight = np.minimum(pixels[:,:,3],footprint)
            if occluder is not None:
                weight = np.where(occluder[y:bottom,x:right] == 0,weight,0)
            if not weight.any():
                continue
            # Use the nearest solid strand sample inside this socket. Averaging
            # a broad neighborhood across the cut collapses adjacent paint bands.
            donors = weight >= min(240,int(weight.max()))
            sy,sx = distance_transform_edt(~donors,return_distances=False,return_indices=True)
            yield x,y,footprint,pixels[sy,sx,:3]

    @staticmethod
    def apply_workspace_fill(rendered, fill, occluder, full_silhouette=False, settings=None, preview=None, *, outline_edge, strand_tiles=()):
        from scipy.ndimage import binary_dilation, distance_transform_edt
        source = np.asarray(rendered)
        pixels = source.copy()
        alpha = pixels[:, :, 3]
        if full_silhouette:
            alpha[:] = np.minimum(alpha, fill)
            pixels[alpha == 0] = 0
        transparent_only = occluder is None
        if transparent_only:
            occluder = np.zeros_like(fill)
        covered = occluder > 0
        # Read the cut before clipping it to the optional filler silhouette.
        support = outline_edge & (source[:, :, 3] > 0) & ~covered
        settings = DEFAULT_FILLER_SETTINGS | (settings or {})
        clearance = settings['donorInset']
        replacement = occluder
        if clearance and covered.any():
            support &= distance_transform_edt(~covered) > clearance
        elif settings.get('sampleInterior') and transparent_only:
            # Eye whites and irises often have dark antialiased rims. Sample
            # inside the visible paint without replacing any of that paint.
            solid = source[:, :, 3] >= 128
            inside = np.pad(solid, 1)
            donors = distance_transform_edt(inside)[1:-1, 1:-1] > clearance
            if donors.any():
                support = donors
        elif clearance and full_silhouette and transparent_only:
            # With no named cover, the gap inside the silhouette marks the
            # former occluder. Its cut edge may still contain foreground ink.
            gaps = (fill >= 128) & (source[:, :, 3] == 0)
            if gaps.any() and outline_edge.any():
                # The retained pixel mask and its fitted Bézier curve can be
                # several pixels apart at the pointed end of a hair strand.
                rim = (alpha > 0) & binary_dilation(gaps, structure=np.ones((3, 3), dtype=bool))
                exposed = rim & (distance_transform_edt(~outline_edge) <= clearance + 1)
            else:
                exposed = np.zeros_like(gaps)
            if exposed.any():
                distance = distance_transform_edt(~exposed)
                fringe = distance <= clearance
                inset = (distance > clearance) & (distance <= clearance + 1.5)
                donors = (support | inset) & ~fringe & (alpha > 0)
                if donors.any():
                    support = donors
                    replacement = np.where(fringe, 255, 0).astype(np.uint8)
        missing = (fill > alpha) | ((fill > 0) & (replacement > 0))
        if strand_tiles and not support.any():
            support = (source[:,:,3] > 0) & ~covered
        # Hair remains on its own layer. Only the inferred scalp footprint
        # receives new color where Hair covered the parent.
        if missing.any() and support.any():
            radius, blur = settings['samplingRadius'], settings['distanceBlur']
            cross_blur = settings['crossBlur']
            if settings.get('sampleAllSides'):
                surrounding = [(x,y,np.asarray(coverage),colors) for x,y,coverage,colors in
                    surrounding_tiles(source,missing,support,max(4,min(radius+clearance,64)))]
                strand_tiles = [*surrounding,*strand_tiles]
            def paint(dest,y,x,colors):
                if strand_tiles:
                    colors = colors.astype(np.float32,copy=True)
                    for left,top,footprint,donors in strand_tiles:
                        h,w = footprint.shape
                        i = np.flatnonzero((x>=left) & (x<left+w) & (y>=top) & (y<top+h))
                        i = i[footprint[y[i]-top,x[i]-left] > 0]
                        strength = np.minimum(1,footprint[y[i]-top,x[i]-left] / fill[y[i],x[i]])[:,None]
                        colors[i] += strength * (donors[y[i]-top,x[i]-left] - colors[i])
                old = pixels[y,x]
                available = old[:,3].astype(np.float32)
                footprint = fill[y,x]
                replaced = np.minimum(available,footprint) * (replacement[y,x]/255)
                kept = available - replaced
                combined = np.maximum(available,footprint)
                added = combined - kept
                dest[y,x,:3] = np.rint((old[:,:3]*kept[:,None]+colors*added[:,None])/combined[:,None])
                dest[y,x,3] = np.rint(combined)
            boxes = fill_buckets(missing,preview.focus if preview else None)
            if preview:
                rough = coarse_fill(source,support,radius,blur,cross_blur)
                draft = pixels.copy()
                y,x = np.nonzero(missing)
                paint(draft,y,x,rough[y,x])
                preview.begin(Image.fromarray(draft))
                del draft,rough,y,x
            # A partially covered source pixel can be both a donor and a target.
            # Keep its original evidence stable across the entire bucket pass.
            for box,y,x,colors in fill_color_buckets(source,support,missing,radius,blur,boxes,cross_blur):
                paint(pixels,y,x,colors)
                if preview and not preview.nonlocal_effects:
                    left,top,right,bottom = box
                    preview.tile(box,Image.fromarray(pixels[top:bottom,left:right]))
        elif full_silhouette:
            alpha[:] = np.rint(alpha * (1 - occluder / 255))
            pixels[alpha == 0] = 0
        return Image.fromarray(pixels)

    def cut_coverage(self, layer, frame, pixels, has_parent):
        outline = layer['layerOutline']
        amount = outline.get('pushPull', 0)
        ownership = layer.get('vectorOwnership')
        origin = layer['left'], layer['top']
        if outline.get('edited') and not outline['contours']:
            return Image.new('L', frame[2:])
        if ownership and not outline.get('edited'):
            mask = self.workspace_curve_mask(ownership, origin, frame, push_pull=amount)
        elif ownership:
            # Apply the offset once to the complete hand-edited cut. Offsetting
            # ownership and the edit delta separately can leave slivers at holes.
            x, y, w, h = frame
            pad = abs(amount)
            padded = (x-pad, y-pad, w+2*pad, h+2*pad)
            mask = self.workspace_curve_mask(outline, origin, padded, push_pull=0)
            owned = self.workspace_curve_mask(ownership, origin, padded)
            if reference := layer.get('vectorOwnershipReference'):
                original = self.workspace_curve_mask(reference, origin, padded, push_pull=0)
                removed = ImageChops.subtract(original, mask)
                added = ImageChops.subtract(mask, original)
                mask = ImageChops.add(ImageChops.subtract(owned, removed), added)
            else:
                mask = ImageChops.multiply(mask, owned)
            if amount:
                mask = offset_coverage(mask, amount)
        elif (exclusion := layer.get('vectorExclusion')) and not outline.get('edited'):
            mask = ImageChops.invert(self.workspace_curve_mask(exclusion, origin, frame, push_pull=-amount))
            if seed := exclusion.get('islandSeed'):
                from scipy.ndimage import label
                visible = np.asarray(pixels.getchannel('A')) > 0
                labels, _ = label(visible & (np.asarray(mask) > 0), structure=np.ones((3, 3), dtype=bool))
                x, y = seed[0] - frame[0], seed[1] - frame[1]
                component = labels[y, x] if 0 <= y < labels.shape[0] and 0 <= x < labels.shape[1] else 0
                if not component:
                    guide = self.projected_outline(layer, 'layerOutline', frame)
                    votes = np.bincount(labels[np.asarray(guide) > 0], minlength=1)
                    component = votes[1:].argmax() + 1 if votes[1:].any() else 0
                mask = Image.fromarray(np.where((labels == component) & (labels != 0), np.asarray(mask), 0))
        else:
            mask = self.projected_outline(layer, 'layerOutline', frame)
        if exclusion:=layer.get('browCutout'):
            mask=ImageChops.subtract(mask,self.workspace_curve_mask(exclusion,origin,frame))
        if not has_parent:
            for clip in layer.get('vectorClips', []):
                coverage = self.workspace_curve_mask(clip['region'], (clip['left'], clip['top']), frame)
                mask = ImageChops.multiply(mask, coverage)
        return mask

    def render_edited_tiles(self, doc, layer, previous):
        from curve_tiles import changed_tiles
        if not previous or previous['layerId'] != layer['id'] or previous['image'] != layer['image']:
            return False
        if layer['layerOutline'].get('pushPull') or previous['outline'].get('pushPull'):
            return False
        if not layer['layerOutline']['contours'] or not previous['outline']['contours']:
            return False
        frame = tuple(layer[k] for k in ('left','top','width','height'))
        if tuple(previous['frame']) != frame or any(layer.get(k) for k in
                ('fillerOutline','browCutout','castShadow','effects','reconstructions','reconstructionSource','mergeInputs','paint','commonAreas','commonEdgeWidths')):
            return False
        if any(l.get('castShadow') and l.get('vectorParentId') == layer['id'] for l in doc['layers']):
            return False
        # These legacy modes switch mask sources on the first hand edit.
        if (layer.get('vectorExclusion') or layer.get('vectorOwnership')) and not previous['outline'].get('edited'):
            return False
        tiles = changed_tiles(previous['outline'], layer['layerOutline'], frame[2:])
        if not tiles:
            return True
        if sum(w*h for _,_,w,h in tiles) >= frame[2]*frame[3]*.65:
            return False
        with Image.open(self.path(layer['image'])) as opened:
            rendered = opened.convert('RGBA')
        for x,y,w,h in tiles:
            tile = (frame[0]+x,frame[1]+y,w,h)
            source, has_parent = self.workspace_source_pixels(doc,layer,tile)
            coverage = self.cut_coverage(layer,tile,source,has_parent)
            rendered.paste(self.mask_source_pixels(source,coverage),(x,y))
        self.store_workspace_render(layer,rendered)
        return True

    def render_workspace_piece(self, doc, layer, *, stages=False):
        frame = tuple(layer[k] for k in ('left', 'top', 'width', 'height'))
        pixels, has_parent = self.workspace_source_pixels(doc, layer, frame)
        if layer.get('castShadow'):
            if stages:
                raise ValueError('Choose an artwork layer with a fill shape.')
            self.store_workspace_render(layer, paint_over(self,layer,apply_effects(self.render_cast_shadow(doc, layer, frame, pixels),layer.get('effects', []))))
            return
        mask = self.cut_coverage(layer, frame, pixels, has_parent)
        if layer.get('mergeInputs'):
            rendered = self.render_merge_inputs(doc, layer, frame, pixels, mask)
        else:
            rendered = self.mask_source_pixels(pixels, mask)
        if layer.get('commonEdgeWidths') or layer.get('commonAreas'):
            from common_area import render
            rendered = render(self, doc, layer, frame, rendered)
        shadows = [piece for piece in doc['layers'] if piece.get('castShadow') and
                   piece.get('vectorParentId') == layer['id']]
        for piece in reversed(shadows):
            reference = np.asarray(self.projected_outline(piece, 'vectorOwnershipReference', frame))
            rendered = remove_shadow(rendered, reference, piece['castShadow'])
        missing = preview = shadow_mask = patches = None
        effects = layer.get('effects',[])
        def finish_pixels(image,offset=(0,0)):
            nonlocal patches
            x,y = offset
            if shadow_mask is not None:
                base = Image.new('RGBA',image.size,tuple(shadows[0]['castShadow']['litRgb'])+(255,))
                base.putalpha(image.getchannel('A'))
                mask = shadow_mask.crop((x,y,x+image.width,y+image.height))
                image = Image.composite(base,image,mask)
            image = apply_effects(image,effects)
            if not stages:
                if patches is None:
                    patches = list(self.reconstruction_patches(layer,image.getchannel('A')))
                    if layer.get('paint'):
                        patches.append(read_paint(self,layer,layer))
                for patch,(px,py) in patches:
                    dx,dy = px-x,py-y
                    if dx<image.width and dy<image.height and dx+patch.width>0 and dy+patch.height>0:
                        image.alpha_composite(patch,(dx,dy))
            return image
        # An untouched fill occupying only the cut has no missing material. Preserve
        # the source antialiasing and let a shared outline edit move its visible edge.
        if (filler := layer.get('fillerOutline')) and not self.unchanged_remainder_fill(layer):
            fill = np.asarray(self.workspace_fill_mask(filler, frame[:2], frame))
            child = next((candidate for candidate in doc['layers'] if candidate['id'] == layer.get('fillOccluderId')), None)
            occluder = None
            if child is not None:
                occluder = np.asarray(self.workspace_curve_mask(
                    child['layerOutline'], (child['left'], child['top']), frame))
            if stages:
                missing = fill_coverage(fill, occluder if child is not None else np.zeros_like(fill), rendered.getchannel('A'))
            if shadows and child is not None:
                shadow_mask = ImageChops.multiply(Image.fromarray(fill),Image.fromarray(occluder))
            stream = getattr(self,'filler_stream',None)
            if not stages and stream and stream[0]==layer['id']:
                preview = FillerPreview(layer,stream[1],stream[2],finish_pixels,any(f.get('visible',True) for f in effects))
            strand_tiles = list(self.strand_donor_tiles(filler,frame,rendered,occluder,doc))
            rendered = self.apply_workspace_fill(rendered, fill, occluder, layer.get('fillerIsSilhouette', False),
                layer.get('fillerSettings'),preview,outline_edge=self.workspace_outline_edge(layer,frame),strand_tiles=strand_tiles)
        if preview and preview.nonlocal_effects:
            patches=None  # A color-dependent layer effect may also change alpha.
        rendered = finish_pixels(rendered)
        if stages:
            return rendered, missing
        if preview:
            preview.finish(rendered)
        self.store_workspace_render(layer, rendered)

    def render_merge_inputs(self, doc, layer, frame, raw, target_mask):
        merged = Image.new('RGBA',raw.size)
        baseline = Image.new('L',raw.size)
        sources = {p['id']:p for p in doc['layers']}
        for key in layer['mergeInputs']:
            part = sources[key]
            with Image.open(self.path(part['image'])) as opened:
                merged.alpha_composite(opened.convert('RGBA'),(part['left']-frame[0],part['top']-frame[1]))
            # The composite already contains the member's modifier. Compare the
            # merged outline to its constituent base curves when applying its edits.
            base_part = part
            if part['layerOutline'].get('pushPull'):
                base_part = dict(part, layerOutline=dict(part['layerOutline'], pushPull=0))
            owned = self.cut_coverage(base_part,frame,raw,True)
            baseline = ImageChops.lighter(baseline,owned)
        # Source pixels include the members' live effects and underpaint. Apply only
        # the additional coverage authored directly on the merged outline.
        delta = np.asarray(target_mask,dtype=np.int16) - np.asarray(baseline,dtype=np.int16)
        if delta.any():
            rgba = np.array(merged)
            source = np.asarray(raw)
            added = np.rint(delta * (source[:,:,3] / 255.0)).astype(np.int16)
            empty = (rgba[:,:,3] == 0) & (added > 0)
            rgba[empty,:3] = source[empty,:3]
            rgba[:,:,3] = np.clip(rgba[:,:,3].astype(np.int16) + added,0,255)
            rgba[rgba[:,:,3] == 0] = 0
            merged = Image.fromarray(rgba)
        return merged

    @staticmethod
    def attachment_clip(layer, attachment, silhouette):
        x, y = attachment['left'] - layer['left'], attachment['top'] - layer['top']
        return silhouette.crop((x, y, x + attachment['width'], y + attachment['height']))

    def render_attachment_stack(self, attachment, stack, clip, unmasked_effect=None):
        size = attachment['width'], attachment['height']
        with Image.open(self.path(attachment['image'])) as opened:
            patch = opened.convert('RGBA')
        if patch.size != size:
            patch = patch.resize(size, Image.Resampling.LANCZOS)

        def reconstruct(image, effect):
            image = correct_reconstruction(image, effect)
            if unmasked_effect is not None and effect['id'] == unmasked_effect:
                return image
            if effect.get('legacyBaked') and not effect['shape'].get('edited') and not (effect['outlinePx'] or effect['featherPx']):
                image.putalpha(ImageChops.darker(image.getchannel('A'), clip))
                return image
            coverage = self.workspace_curve_mask(effect['shape'], (0,0), (0,0,*size))
            return patch_image(image, coverage, effect['outlinePx'], effect['featherPx'])

        if stack is not None:
            return apply_effects(patch, stack, reconstruct)
        patch.putalpha(ImageChops.darker(patch.getchannel('A'), clip))
        return patch

    def reconstruction_patches(self, layer, silhouette, *, include_hidden=False):
        for attachment in layer.get('reconstructions', []):
            if not include_hidden and not attachment.get('visible', True):
                continue
            left = attachment['left'] - layer['left']
            top = attachment['top'] - layer['top']
            clip = self.attachment_clip(layer, attachment, silhouette) if silhouette is not None else None
            patch = self.render_attachment_stack(attachment, attachment.get('effects'), clip)
            if attachment.get('paint'):
                paint, (x, y) = read_paint(self,attachment,layer)
                x0,y0 = min(x,left),min(y,top)
                combined = Image.new('RGBA',(max(x+paint.width,left+patch.width)-x0,max(y+paint.height,top+patch.height)-y0))
                combined.alpha_composite(patch,(left-x0,top-y0))
                combined.alpha_composite(paint,(x-x0,y-y0))
                patch,left,top = combined,x0,y0
            yield patch, (left, top)

    def store_workspace_render(self, layer, rendered):
        image = self.png(rendered, 'renders')
        fingerprint = hashlib.sha256(self.path(image).read_bytes()).hexdigest()
        has_pixels = rendered.getbbox() is not None
        rendered.thumbnail((160, 160))
        layer.update(image=image, thumbnail=self.png(rendered, 'thumbs'), fingerprint=fingerprint,
                     hasPixels=has_pixels)
        layer['layerOutline']['cacheKey'] = fingerprint

    def render_workspace_dependencies(self, doc, affected=None, previous=None, *, report_restore=False):
        layers = {layer['id']: layer for layer in doc['layers']}
        # Reconcile geometry before choosing dirty layers so a member edit also
        # invalidates stitched neighbours of its merged output.
        processed, visiting = set(), set()
        def sync(layer):
            key = layer['id']
            if key in processed:
                return set()
            if key in visiting:
                raise ValueError('Circular merge dependency.')
            visiting.add(key)
            touched = set()
            for source_id,state in (layer.get('mergeInputs') or {}).items():
                member = layers[source_id]
                touched.update(sync(member))
                if merge_dependencies.reconcile(layer, member, state):
                    touched.add(key)
            if key in touched:
                self.grow_workspace_frame(doc,layer)
                touched.update(synchronize_outline_edges(doc,layer))
            visiting.remove(key);processed.add(key)
            return touched
        for layer in layers.values():
            touched = sync(layer)
            if affected is not None:
                affected.update(touched)
        if affected is not None:
            # A receiver uses its covering child's geometry to choose its donors.
            from common_area import active_edges
            neighbors = {l['id']:{peer['id'] for _,_,peer,_ in active_edges(doc,l)}
                         for l in layers.values() if l.get('commonEdgeWidths') or l.get('commonAreas')}
            while True:
                descendants = {layer['id'] for layer in layers.values() if layer.get('vectorParentId') in affected
                               or (layer.get('reconstructionSource') or {}).get('layerId') in affected
                               or layer.get('fillOccluderId') in affected
                               or affected.intersection(layer.get('mergeInputs') or ())}
                descendants.update(owner for owner,peers in neighbors.items() if affected.intersection(peers))
                if descendants <= affected:
                    break
                affected |= descendants
        done = set()
        restoring = sum(1 for layer in layers.values() if layer.get('vectorSource') and
                        ('image' not in layer or affected is not None and layer['id'] in affected)) if report_restore else 0
        restored = 0

        def render(layer):
            nonlocal restored
            if layer['id'] in done:
                return
            source_id = (layer.get('reconstructionSource') or {}).get('layerId') or layer.get('vectorParentId')
            parent = layers.get(source_id)
            if parent:
                render(parent)
            for source_id in layer.get('mergeInputs') or ():
                render(layers[source_id])
            if layer.get('vectorSource') and ('image' not in layer or affected is not None and layer['id'] in affected):
                if report_restore:
                    self.progress(f"Rebuilding layer / {layer['name']}", restored, restoring)
                if layer.get('mergeInputs') or layer.get('fillerOutline') or layer.get('commonAreas') or layer.get('commonEdgeWidths'):
                    self.grow_workspace_frame(doc,layer)
                # When a pixel parent was rebuilt, even tiles far from this
                # child's own edited anchors can contain newly inherited art.
                inherited = affected is not None and (source_id in affected or
                            bool(affected.intersection(layer.get('mergeInputs') or ())))
                baseline = None if inherited else (previous or {}).get(layer['id'])
                if not self.render_edited_tiles(doc, layer, baseline):
                    self.render_workspace_piece(doc, layer)
                restored += 1
            done.add(layer['id'])

        for layer in layers.values():
            render(layer)

    def edit_workspace_outline(self, doc, layer_id, previous=None, full_fill_ids=(), retry_owners=()):
        self.validate(doc)
        layers = {layer['id']: layer for layer in doc['layers']}
        affected = set()
        for owner in layer_id if isinstance(layer_id, list) else [layer_id]:
            layer = layers.get(owner)
            if layer is None or layer.get('isInitialImage') or not layer.get('vectorSource'):
                raise ValueError('This layer does not have a curve-driven cut.')
            affected.update(synchronize_outline_edges(doc, layer))
        from outline_artifacts import remove_edited_overlaps
        from workspace_edges import detach_removed_links
        for owner in affected:
            layer = layers[owner]
            outline = layer['layerOutline']
            if outline.get('edited'):
                detach_removed_links(doc, remove_edited_overlaps(outline))
            shapes = [layer.get('fillerOutline')]
            shapes.extend(effect.get('shape') for patch in layer.get('reconstructions', [])
                          for effect in patch.get('effects', []))
            for shape in shapes:
                if shape and shape.get('edited'):
                    remove_edited_overlaps(shape)
        # A descendant sampling a changed ancestor can change anywhere, even
        # when its own edited boundary moved by only one pixel.
        eligible = {}
        indirect_parents = {layer['id'] for layer in layers.values() if layer.get('fillOccluderId') in affected}
        for baseline in previous if isinstance(previous, list) else ([previous] if previous else []):
            owner = baseline['layerId']
            if owner not in affected:
                continue
            parent = layers[owner].get('vectorParentId')
            while parent and parent not in affected:
                if parent in indirect_parents and layers[parent].get('fillOccluderId') != owner:
                    break
                parent = layers[parent].get('vectorParentId')
            if not parent:
                eligible[owner] = baseline
        render_sources = set()
        if full_fill_ids:
            # A forced rebuild starts at the authoritative sources. A derived
            # parent's last rendered image could itself be stale.
            self._render_images.clear()
            self._render_bytes = 0
            seen = set()
            def upstream(key):
                if key in seen:
                    return
                seen.add(key)
                source = layers[key]
                if source.get('vectorSource'):
                    render_sources.add(key)
                    if parent := source.get('vectorParentId'):
                        upstream(parent)
                    for member in source.get('mergeInputs') or ():
                        upstream(member)
            for key in full_fill_ids:
                if not layers[key].get('fillerOutline'):
                    raise ValueError('Choose a layer with a procedural fill shape.')
                upstream(key)
            affected.update(full_fill_ids)
            render_sources.update(key for key in retry_owners if layers[key].get('vectorSource'))
            eligible.clear()
        self.update_workspace_cuts(doc, affected, eligible, render_sources)
        return doc

    def recalculate_divide_curves(self, doc, options):
        from outline_artifacts import clean_divide_outline
        layer = self.workspace_split_target(doc, options['layerId'])
        ownership = layer.get('vectorOwnership')
        outline = layer.get('layerOutline')
        if not ownership or not outline or layer.get('castShadow') or layer.get('isInitialImage'):
            raise ValueError('Select a divided artwork layer with saved cut evidence.')
        if any(v.get('seamId') and not v['seamId'].startswith('divide-') or v.get('weldId') or v.get('junctionId') and not is_contact_junction(v)
               for c in outline['contours'] for v in c['vertices']):
            raise ValueError('Unlink the outline before recalculating its anchors.')
        sensitivity = options['sensitivity']
        if type(sensitivity) is not int or not 0 <= sensitivity <= 100:
            raise ValueError('Curve sensitivity must be an integer from 0 to 100.')
        frame = tuple(layer[k] for k in ('left','top','width','height'))
        fitting = self.curve_options(doc)
        fitting['tolerance'] = np.clip(fitting['tolerance'] * 2**((50-sensitivity)/20), .1, 8.)
        if evidence := layer.get('divideTrace'):
            from divide_topology import DivideFitter
            fitted = dict(contours=DivideFitter(evidence['tolerance']).contours(
                evidence['rings'],frame[:2],fitting['tolerance']))
            if radius := evidence.get('alphaMagnetPx'):
                from alpha_magnet import AlphaMagnet
                parent = self.workspace_split_target(doc,layer['vectorParentId'])
                with Image.open(self.path(parent['image'])) as opened:
                    support=np.asarray(opened.getchannel('A'))>0
                delta=(frame[0]-parent['left'],frame[1]-parent['top'])
                bounds=np.asarray(evidence['alphaMagnetBounds'])-np.tile([parent['left'],parent['top']],2)
                fitted,_=AlphaMagnet(parent['layerOutline'],radius).align(fitted,delta,support,bounds)
        else:
            owned = np.asarray(self.projected_outline(layer, 'vectorOwnership', frame)) >= 128
            pixels,_ = self.workspace_source_pixels(doc, layer, frame)
            alpha = np.asarray(pixels.getchannel('A'))
            if not owned.any():
                raise ValueError('The saved cut contains no visible area to fit.')
            support = owned & (alpha >= max(1, round(float(alpha[owned].max())*.125)))
            if not support.any():
                support = owned
            fitted = trace_region(support,support,layer['id'],is_alpha=True,compact=True,synthesize=True,**fitting)
        clean_divide_outline(fitted, options.get('minLoopArea',16), options.get('islandAreaPercent',5),
                             protect_seams=bool(evidence))
        # Live IDs, including manually subdivided spans, come from the original owners.
        if evidence:
            for contour in fitted['contours']:
                for vertex in contour['vertices']:
                    for key in ('seamId','seamReverse','junctionId'):
                        vertex.pop(key,None)
        from divide_seams import retain_divide_seams
        reference_fit=retain_divide_seams(outline,layer['vectorOwnershipReference'],fitted)
        outline.update(contours=fitted['contours'],edited=reference_fit is not None)
        layer['vectorOwnershipReference'] = copy.deepcopy(outline)
        layer['vectorOwnershipReference'].pop('pushPull', None)
        if reference_fit is not None:
            layer['vectorOwnershipReference'].update(contours=reference_fit['contours'],edited=False)
        register_divide_contacts(doc['layers'], layer.get('vectorParentId'))
        layer['curveSensitivity'] = sensitivity
        self.update_workspace_cuts(doc,{layer['id']})
        return doc

    def edit_workspace_effects(self, doc, layer_id):
        self.validate(doc)
        layer = next(l for l in doc['layers'] if l['id']==layer_id)
        if layer.get('vectorSource'):
            self.update_workspace_cuts(doc, {layer_id})
        elif layer['kind'] != 'group':
            if not layer.get('effectSourceImage'):
                layer['effectSourceImage'] = layer['image']
            with Image.open(self.path(layer['effectSourceImage'])) as image:
                self.store_workspace_render(layer,paint_over(self,layer,apply_effects(image.convert('RGBA'),layer.get('effects', []))))
            self.render_workspace_dependencies(doc,{layer_id})
        return doc

    def link_workspace_edge(self, doc, options):
        source = self.workspace_split_target(doc, options.get('layerId'))
        if options.get('unlink'):
            unlink_outline_edge(doc, source, options.get('vertexId'))
            from common_area import prune
            if cleared := prune(doc):
                self.update_workspace_cuts(doc,cleared)
            return doc
        target = self.workspace_split_target(doc, options.get('targetLayerId'))
        if source.get('isInitialImage') or target.get('isInitialImage'):
            raise ValueError('Initial images are read-only.')
        if source is target:
            raise ValueError('Choose an outline edge on a different layer.')
        for layer in (source, target):
            if not layer.get('vectorSource'):
                layer['vectorSource'] = {key: layer[key] for key in ('image', 'left', 'top', 'width', 'height')}
            if layer.get('vectorOwnership') and not layer.get('vectorOwnershipReference'):
                layer['vectorOwnershipReference'] = copy.deepcopy(layer['layerOutline'])
        link_outline_edges(source, options.get('vertexId'), target, options.get('targetVertexId'))
        affected = synchronize_outline_edges(doc, source) | {target['id']}
        self.update_workspace_cuts(doc, affected)
        return doc

    def update_workspace_cuts(self, doc, affected, previous=None, render_sources=()):
        from common_area import prune
        affected.update(prune(doc))
        for layer in doc['layers']:
            if layer['id'] not in affected:
                continue
            self.grow_workspace_frame(doc, layer)
            parent_id = layer.get('vectorParentId')
            parent = next((candidate for candidate in doc['layers'] if candidate['id'] == parent_id), None)
            if parent and parent.get('fillOccluderId') == layer['id']:
                affected.add(parent['id'])
        self.render_workspace_dependencies(doc, affected.union(render_sources), previous)
        self.validate(doc)

    def grow_workspace_frame(self, doc, layer):
        layer_id = layer['id']
        source = layer['vectorSource']
        left, top, width, height = (layer[k] for k in ('left', 'top', 'width', 'height'))
        shapes = [shape for key in ('layerOutline', 'fillerOutline')
                  if (shape := layer.get(key)) is not None and shape['contours']]
        if shapes:
            bounds = [expanded_bounds(shape, region_bounds(shape)) for shape in shapes]
            for member in doc['layers'] if layer.get('mergeInputs') else ():
                if member['id'] in layer['mergeInputs']:
                    x,y=member['left']-left,member['top']-top
                    bounds.append((x,y,x+member['width'],y+member['height']))
            x1, y1, x2, y2 = (min(b[0] for b in bounds), min(b[1] for b in bounds),
                              max(b[2] for b in bounds), max(b[3] for b in bounds))
            expanded = (max(source['left'], left + min(0, math.floor(x1))),
                        max(source['top'], top + min(0, math.floor(y1))),
                        min(source['left'] + source['width'], left + max(width, math.ceil(x2))),
                        min(source['top'] + source['height'], top + max(height, math.ceil(y2))))
            new_left, new_top, right, bottom = expanded
            if layer.get('commonEdgeWidths') or layer.get('commonAreas'):
                from common_area import active_edges, bounds as overlap_bounds
                for a,b,_,ends in active_edges(doc,layer):
                    l,t,r,bot = map(int,overlap_bounds(layer,a,b,ends))
                    new_left,new_top = min(new_left,max(0,l)),min(new_top,max(0,t))
                    right,bottom = max(right,min(doc['width'],r)),max(bottom,min(doc['height'],bot))
            # Filler extrapolates beyond source evidence. A cropped pixel
            # backing limits the donors, while the document limits the fill.
            if filler := layer.get('fillerOutline'):
                if filler['contours']:
                    fx0,fy0,fx1,fy1 = expanded_bounds(filler, region_bounds(filler))
                    for contour in filler['contours']:
                        blur=contour.get('alphaBoxBlur',0)
                        if blur:
                            group=dict(filler,contours=[contour])
                            l,t,r,b=expanded_bounds(group,region_bounds(group))
                            fx0,fy0,fx1,fy1=min(fx0,l-blur),min(fy0,t-blur),max(fx1,r+blur),max(fy1,b+blur)
                    new_left = min(left,new_left,max(0,left+math.floor(fx0)))
                    new_top = min(top,new_top,max(0,top+math.floor(fy0)))
                    right = max(left+width,right,min(doc['width'],left+math.ceil(fx1)))
                    bottom = max(top+height,bottom,min(doc['height'],top+math.ceil(fy1)))
            for paint in paint_assets(layer):
                new_left, new_top = min(new_left,paint['left']), min(new_top,paint['top'])
                right, bottom = max(right,paint['left']+paint['width']), max(bottom,paint['top']+paint['height'])
            if (new_left,new_top,right,bottom) != (left, top, left + width, top + height):
                offset = new_left - left, new_top - top
                new_size = right - new_left, bottom - new_top
                self.rebase_workspace_regions(doc, layer_id, offset, new_size)
                for shape in shapes:
                    self.offset_workspace_contours(shape, offset)
                for name in ('vectorOwnership', 'vectorOwnershipReference', 'vectorExclusion', 'browCutout'):
                    if layer.get(name):
                        self.offset_workspace_contours(layer[name], offset)
                layer.update(left=new_left, top=new_top, width=new_size[0], height=new_size[1])

    def rebase_workspace_regions(self, doc, layer_id, offset, size):
        for region in doc.get('sourceRegions', []) + doc.get('partRegions', []):
            if region['layerId'] != layer_id:
                continue
            dx, dy = offset
            self.offset_workspace_contours(region, offset)
            for span in region.get('transferredSpans', []):
                for name in ('start', 'control1', 'control2', 'end'):
                    span[name + 'X'] -= dx
                    span[name + 'Y'] -= dy
            if region.get('rawMask'):
                with Image.open(self.path(region['rawMask'])) as mask:
                    region['rawMask'] = self.png(mask.crop((dx, dy, dx + size[0], dy + size[1])), 'masks')

    @staticmethod
    def offset_workspace_contours(region, offset):
        dx, dy = offset
        for contour in region['contours'] + region.get('uncollapsedContours', []):
            for vertex in contour['vertices']:
                for x, y in (('x', 'y'), ('inX', 'inY'), ('outX', 'outY')):
                    vertex[x] -= dx
                    vertex[y] -= dy

    def read_workspace_mask(self, doc, layer, filename, name, space, bounds, *, trace=True):
        layer_id = layer['id']
        layer_size = layer['width'], layer['height']
        canvas_size = doc['width'], doc['height']
        left, top = layer['left'], layer['top']
        target_size = None
        with Image.open(filename, formats=['PNG']) as opened:
            if bounds is None:
                if space == 'auto':
                    space = 'layer' if opened.size == layer_size else 'canvas'
                if space not in ('layer', 'canvas') or opened.size != (layer_size if space == 'layer' else canvas_size):
                    raise ValueError('The PNG mask dimensions must match the selected layer or document canvas.')
                origin = (left, top) if space == 'layer' else (0, 0)
            else:
                x1, y1, x2, y2 = bounds
                target_size = (x2-x1, y2-y1)
                if space != 'auto' or not all(0 < size <= 30000 for size in target_size):
                    raise ValueError('Use positive crop bounds up to 30,000 pixels per side with automatic mask space.')
                if x2 <= left or y2 <= top or x1 >= left+layer_size[0] or y1 >= top+layer_size[1]:
                    raise ValueError('Mask bounds do not intersect this layer.')
                origin = (x1, y1)
            if opened.has_transparency_data:
                alpha = opened.convert('RGBA').getchannel('A')
                gray = alpha if alpha.getextrema()[0] < 255 else opened.convert('L')
            else:
                gray = opened.convert('L')
        mask = gray.point(lambda value: 255 if value >= 128 else 0)
        if target_size is not None and mask.size != target_size:
            mask = mask.resize(target_size, resample=Image.Resampling.NEAREST)
        pixels = np.asarray(mask) > 0
        geometry = trace_region(pixels, pixels, layer_id, name, 'external-mask', is_alpha=True, compact=True, synthesize=True,
                                **self.curve_options(doc)) if trace else None
        local_x, local_y = left - origin[0], top - origin[1]
        registered = (mask,(-local_x,-local_y))
        if geometry is not None and (local_x or local_y):
            geometry = self.layer_outline(layer, doc, geometry, (local_x, local_y))
        if local_x or local_y or mask.size != layer_size:
            mask = mask.crop((local_x, local_y, local_x + layer_size[0], local_y + layer_size[1]))
        return mask, geometry if trace else registered

    def split_workspace_pixels(self, doc, layer, entries, remainder):
        if not entries:
            return doc

        with Image.open(self.path(layer['image'])) as pixels:
            source = pixels.convert('RGBA')
        remaining = np.asarray(source.getchannel('A')) > 0
        pieces = []
        backing = layer.get('backing') or {key: layer[key] for key in ('image', 'left', 'top', 'width', 'height')}
        for entry in entries:
            with Image.open(self.path(entry['ownershipMask'])) as mask:
                owned = (np.asarray(mask.convert('L')) > 0) & remaining
            remaining &= ~owned
            pieces.append((owned, entry.get('displayName') or entry['prompt'], entry.get('region')))
        pieces = [piece for piece in pieces if piece[0].any()]
        if remaining.any():
            geometry = None
            if remainder.get('ownershipMask'):
                with Image.open(self.path(remainder['ownershipMask'])) as mask:
                    if np.array_equal(np.asarray(mask.convert('L')) > 0, remaining):
                        geometry = remainder.get('region')
            pieces.insert(0, (remaining, layer['name'] + ' - remainder', geometry))
        if len(pieces) < 2:
            return doc

        children = []
        for owned, name, geometry in pieces:
            mask = Image.fromarray(owned.astype(np.uint8) * 255)
            bounds = mask.getbbox()
            image = source.crop(bounds)
            image.putalpha(ImageChops.multiply(image.getchannel('A'), mask.crop(bounds)))
            child = self.workspace_piece(doc, layer, image, bounds[:2], name, geometry, len(children))
            child['backing'] = backing
            child['vectorSource'] = {key: layer[key] for key in ('image', 'left', 'top', 'width', 'height')}
            child['vectorParentId'] = layer['id']
            selection = owned[bounds[1]:bounds[3], bounds[0]:bounds[2]]
            child['vectorOwnership'] = trace_region(selection, selection, child['id'], cache_key=child['fingerprint'],
                                                   tolerance=.1, max_span=64)
            self.initialize_remainder_fill(child, doc)
            child['layerOutline']['edited'] = False
            self.render_workspace_piece(doc, child)
            children.append(child)
        steps = layer_recipe.ensure_recipe(doc)
        self.replace_workspace_layer(doc, layer, children)
        doc['outputStale'] = False
        self.validate(doc)
        steps.append(layer_recipe.split(layer, children, children[0]['id'] if remaining.any() else None))
        return doc

    def merge_workspace_islands(self, doc, layer_ids, name):
        """Join separate Divide elements while preserving editable external seams."""
        steps = layer_recipe.ensure_recipe(doc)
        name = name.strip()
        ids = set(layer_ids)
        parts = [layer for layer in doc['layers'] if layer['id'] in ids]
        if not name or len(ids) < 2 or len(parts) != len(layer_ids) or len(parts) != len(ids):
            raise ValueError('Choose distinct layers and a name for the merged artwork.')
        first = parts[0]
        parent = first.get('vectorParentId')
        if not parent or any(p.get('vectorParentId') != parent or p.get('folderId') != first.get('folderId')
                or not p.get('divideTrace') or not p.get('vectorOwnershipReference') or not p.get('vectorOwnership')
                or any(p.get(k) for k in ('isLatent', 'effects', 'reconstructions', 'castShadow'))
                or (p.get('fillerOutline') and not self.unchanged_remainder_fill(p))
                for p in parts) or any(l.get('vectorParentId') in ids for l in doc['layers']):
            raise ValueError('Choose sibling Divide islands in one folder before adding fills, effects or children.')
        seen = set()
        for p in parts:
            seams = {a['seamId'] for a, _ in edges(p) if a.get('seamId')}
            if seen & seams:
                raise ValueError('Choose disconnected elements. These layers share a cut edge.')
            seen.update(seams)
        left, top = min(p['left'] for p in parts), min(p['top'] for p in parts)
        size = (max(p['left']+p['width'] for p in parts)-left, max(p['top']+p['height'] for p in parts)-top)
        if max(size) > 30000:
            raise ValueError('The merged layer would exceed 30,000 pixels on one side.')
        image = Image.new('RGBA', size)
        for p in parts:
            x,y = p['left']-left,p['top']-top
            with Image.open(self.path(p['image'])) as opened:
                pixels = opened.convert('RGBA')
            if ImageChops.darker(image.crop((x,y,x+pixels.width,y+pixels.height)).getchannel('A'),
                                 pixels.getchannel('A')).getbbox():
                raise ValueError('Choose disconnected elements with distinct pixel ownership.')
            image.alpha_composite(pixels,(x,y))
        merged = self.workspace_piece(doc, first, image, (left-first['left'],top-first['top']), name, {'contours':[]}, 0)
        merged.update(vectorParentId=parent, vectorSource=copy.deepcopy(first['vectorSource']),
                      vectorClips=copy.deepcopy(first.get('vectorClips', [])), visible=any(p['visible'] for p in parts))
        for field in ('layerOutline','vectorOwnership','vectorOwnershipReference'):
            shape = dict(merged['layerOutline'], contours=[], edited=any(p[field].get('edited') for p in parts))
            next_group = 0
            for p in parts:
                source = copy.deepcopy(p[field])
                self.offset_workspace_contours(source,(left-p['left'],top-p['top']))
                groups = {}
                for contour in source['contours']:
                    key = contour.get('fillGroup',0)
                    contour['fillGroup'] = groups.setdefault(key,next_group+len(groups))
                    shape['contours'].append(contour)
                next_group += len(groups)
            merged[field] = shape
        if any(p.get('fillerOutline') for p in parts):
            self.initialize_remainder_fill(merged, doc)
        merged['divideTrace'] = dict(tolerance=first['divideTrace']['tolerance'],
            rings=[copy.deepcopy(r) for p in parts for r in p['divideTrace']['rings']])
        front = next(key for key in reversed(stack_ids(doc)) if key in ids)
        insert_after(doc, front, [merged['id']])
        doc['layers'].insert(doc['layers'].index(parts[-1])+1,merged)
        for p in parts:
            p.update(visible=False,isLatent=True)
            for field in ('layerOutline','vectorOwnershipReference'):
                for contour in p[field]['contours']:
                    for anchor in contour['vertices']:
                        for tag in ('junctionId','seamId','seamReverse'):
                            anchor.pop(tag,None)
        merge_dependencies.attach(merged, parts)
        self.validate(doc)
        steps.append(layer_recipe.merge(parts, merged))
        return merged

    def merge_workspace_layers(self, doc, options, *, replay=False):
        self.validate(doc)
        selected = next((layer for layer in doc['layers'] if layer['id'] == options.get('selectedId')), None)
        if not doc.get('layerWorkspace') or selected is None or selected['kind'] == 'group':
            raise ValueError('Select a pixel layer to merge down.')
        layers_by_id = {layer['id']: layer for layer in doc['layers']}
        siblings = [layer for key in stack_ids(doc) if not (layer := layers_by_id[key]).get('isLatent')
                    and layer.get('parentId') == selected.get('parentId')
                    and layer.get('folderId') == selected.get('folderId')]
        if selected not in siblings:
            raise ValueError('Select an active pixel layer to merge down.')
        index = siblings.index(selected)
        below = next((layer for layer in siblings if layer['id'] == options.get('belowId') and layer is not selected), None)
        if below is None or (not replay and (not index or siblings[index - 1] is not below)):
            raise ValueError('The selected layer has no pixel layer directly below it in this folder.')
        layers = (below, selected)
        left, top = min(l['left'] for l in layers), min(l['top'] for l in layers)
        width = max(l['left'] + l['width'] for l in layers) - left
        height = max(l['top'] + l['height'] for l in layers) - top
        if max(width, height) > 30000:
            raise ValueError('The merged layer would exceed 30,000 pixels on one side.')
        image = Image.new('RGBA', (width, height))
        geometry = dict(edited=False, contours=[])
        next_group = 0
        for layer in layers:
            with Image.open(self.path(layer['image'])) as opened:
                image.alpha_composite(opened.convert('RGBA'), (layer['left'] - left, layer['top'] - top))
            outline = layer.get('layerOutline') or self.layer_outline(layer, doc)
            offset = selected['left'] - layer['left'], selected['top'] - layer['top']
            translated = self.layer_outline(layer, doc, outline, offset)
            geometry['edited'] |= translated['edited']
            groups = {}
            for contour in translated['contours']:
                group = contour.get('fillGroup', 0)
                contour['fillGroup'] = groups.setdefault(group, next_group + len(groups))
            next_group += len(groups)
            geometry['contours'].extend(translated['contours'])
        merged = self.workspace_piece(doc, selected, image,
                                      (left - selected['left'], top - selected['top']), selected['name'], geometry, 0)
        if selected.get('backing') and selected['backing'] == below.get('backing'):
            merged['backing'] = selected['backing']
        merged['visible'] = bool(selected['visible'] or below['visible'])
        steps = layer_recipe.ensure_recipe(doc)
        self.replace_workspace_layer(doc, selected, [merged])
        self.replace_workspace_layer(doc, below, [])
        self.validate(doc)
        steps.append(layer_recipe.merge(layers, merged, islands=False))
        return doc
