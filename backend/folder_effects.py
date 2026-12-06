"""Composite a folder's descendants bottom to top on a shared document frame."""
from PIL import Image
from layer_effects import apply_effects
from layer_stack import render_tree


def folder_composites(engine, doc):
    results = {}
    owners = {item['id']: item for item in (*doc.get('layerFolders', []), *doc['layers'])}

    def flatten(nodes):
        pieces = []
        for key, children, skipped in nodes:
            owner = owners[key]
            if children is None:
                rendered = [(owner['image'], owner['left'], owner['top'], owner['width'], owner['height'])]
            else:
                rendered = composite(owner, flatten(children))
            if owner['visible'] and all(owners[folder]['visible'] for folder in skipped):
                pieces.extend(rendered)
        return pieces

    def composite(owner, pieces):
        if not any(fx.get('visible',True) for fx in owner.get('effects', [])):
            return pieces
        if owner['id'] not in results:
            if not pieces:
                results[owner['id']] = []
            else:
                x,y = min(p[1] for p in pieces),min(p[2] for p in pieces)
                w,h = max(p[1]+p[3] for p in pieces)-x,max(p[2]+p[4] for p in pieces)-y
                if w>30000 or h>30000 or w*h>150_000_000:
                    raise ValueError('Folder effect frame is too large.')
                merged = Image.new('RGBA',(w,h))
                for path,px,py,_,_ in pieces:
                    with Image.open(engine.path(path)) as opened:
                        merged.alpha_composite(opened.convert('RGBA'), (px-x,py-y))
                merged = apply_effects(merged,owner['effects'])
                results[owner['id']] = [(engine.png(merged,'renders'),x,y,w,h)] if merged.getbbox() else []
        return results[owner['id']]

    flatten(render_tree(doc))
    return {key:dict(zip(('image','left','top','width','height'),value[0])) if value else None
            for key,value in results.items()}
