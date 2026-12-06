"""Create a portable dirty-source fixture for Cuttr.App --cleanup-test."""
import hashlib
from pathlib import Path

import numpy as np
from PIL import Image

from test_artifact_cleanup import ArtifactCleanup


if __name__ == '__main__':
    fixture = ArtifactCleanup()
    fixture.setUp()
    try:
        rgba = np.array(fixture.pixels)
        rgba[:, :, 3] = fixture.mask(2, 10, 2, 14).astype(np.uint8)*255
        rgba[12:16, 2:6, 3] = 5
        rgba[18, 12, 3] = 255
        layer = fixture.doc['layers'][0]
        layer['image'] = fixture.engine.png(Image.fromarray(rgba), 'source')
        layer['fingerprint'] = hashlib.sha256(fixture.engine.path(layer['image']).read_bytes()).hexdigest()
        fixture.prepare({'detail': (fixture.mask(3, 8, 3, 9) | fixture.mask(8, 9, 12, 13), .9)})
        doc = fixture.engine.process(fixture.doc)
        output = Path(__file__).resolve().parents[1]/'artifacts'/'cleanup-ui'/'fixture.cuttr'
        fixture.engine.save(doc, output)
        print(output)
    finally:
        fixture.tearDown()
