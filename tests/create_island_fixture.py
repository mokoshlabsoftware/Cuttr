"""Create a cached synthetic pair for the WPF --islands-test harness."""
from pathlib import Path
import sys
import test_islands

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from cuttr_paths import ARTIFACTS


case = test_islands.Islands()
case.setUp()
try:
    case.prepare({'left eye': (case.pair(), .9), 'right eye': (case.pair(), .8)})
    doc = case.engine.process(case.doc)
    path = ARTIFACTS / 'islands' / 'fixture.cuttr'
    case.engine.save(doc, path)
    print(path)
finally:
    case.tearDown()
