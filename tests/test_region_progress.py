"""Region totals stay fixed across local stages and data-dependent islands."""
import copy
import unittest
from unittest.mock import patch

import test_separation
from region_progress import RegionProgress


class RegionTiming(unittest.TestCase):
    def test_eta_uses_remaining_work_by_kind_and_size(self):
        now = [0.0]
        plan = RegionProgress([], [], set(), False, clock=lambda: now[0])
        plan.add(('a',), 'fit', 10)
        plan.add(('b',), 'fit', 30)
        plan.add(('c',), 'separate', 20)
        plan.begin(('a',))
        now[0] = 10
        plan.advance()
        self.assertIsNone(plan.snapshot()['remainingSeconds'], 'Unmeasured stages must not use a different stage rate')
        plan.begin(('c',))
        now[0] = 12
        plan.advance()
        plan.begin(('b',))
        self.assertEqual(plan.snapshot()['remainingSeconds'], 30)
        now[0] = 17
        self.assertEqual(plan.snapshot()['remainingSeconds'], 25)
        now[0] = 45
        self.assertIsNone(plan.snapshot()['remainingSeconds'], 'Overdue work must invalidate the countdown')
        plan.advance()
        self.assertEqual(plan.snapshot()['fraction'], 1)

    def test_part_samples_keep_the_fixed_total(self):
        now = [0.0]
        plan = RegionProgress([], [], set(), False, clock=lambda: now[0])
        plan.add(('parts',), 'parts', 100)
        plan.begin(('parts',))
        now[0] = 4
        plan.advance(.25)
        self.assertEqual(plan.snapshot()['remainingSeconds'], 12)
        self.assertEqual(plan.snapshot()['total'], 1)
        self.assertEqual(plan.snapshot()['completed'], 0)
        self.assertEqual(plan.snapshot()['fraction'], .25)


class RegionWorkload(unittest.TestCase):
    setUp = test_separation.Separation.setUp
    tearDown = test_separation.Separation.tearDown
    prepare = test_separation.Separation.prepare
    mask = test_separation.Separation.mask

    def capture(self):
        events = []
        self.engine.progress = lambda message, current, total: events.append(
            (message, current, total, self.engine.region_progress.snapshot() if self.engine.region_progress else None))
        return events

    def test_full_inventory_precedes_work_and_survives_local_resets(self):
        self.prepare({'arm': (self.mask(2, 8), .9), 'leg': (self.mask(10, 16), .8)}, both=True)
        # Uneven prompt counts, duplicate links, a no-mask result and islands.
        self.doc['promptLists'].append(dict(id='extra', name='Extra', text='arm\nleg\nempty', x=0, y=0))
        self.doc['connections'][0]['promptListId'] = 'extra'
        self.doc['connections'].append(copy.deepcopy(self.doc['connections'][0]))
        for _, prompt, key in self.engine.desired(self.doc):
            if prompt == 'empty':
                self.engine.cache[key] = dict(status='No mask', confidence=.1, cacheKey=key, image=None, mask=None)
        events = self.capture()
        result = self.engine.process(self.doc, regions_only='editable')
        snapshots = [e[3] for e in events if e[3] is not None]
        self.assertEqual(events[0][0], 'Counting region work')
        self.assertEqual(snapshots[0]['prompts'], 5)
        self.assertEqual(snapshots[0]['layers'], 2)
        self.assertEqual(snapshots[0]['newMasks'], 0)
        self.assertEqual(snapshots[0]['completed'], 0)
        self.assertEqual({s['total'] for s in snapshots}, {16})  # 2 per prompt + 3 per layer
        fractions = [s['fraction'] for s in snapshots]
        self.assertEqual(fractions, sorted(fractions))
        self.assertTrue(all(s['fraction'] < 1 for message, _, _, s in events if s and message.startswith('Separating')))
        self.assertEqual(snapshots[-1]['completed'], 16)
        self.assertEqual(snapshots[-1]['fraction'], 1)
        self.assertTrue(result['partRegions'])
        self.assertIsNone(self.engine.region_progress)

    def test_model_work_is_counted_and_failure_clears_plan(self):
        events = self.capture()
        with patch.object(self.engine, 'load_model', side_effect=RuntimeError('test failure')):
            with self.assertRaisesRegex(RuntimeError, 'test failure'):
                self.engine.process(self.doc, regions_only='editable')
        plan = next(e[3] for e in events if e[3])
        self.assertEqual(plan['newMasks'], 4)
        self.assertEqual(plan['total'], 15)  # 8 prompt steps + 6 layer steps + model
        self.assertIsNone(plan['remainingSeconds'])
        self.assertIsNone(self.engine.region_progress)

    def test_source_only_recalculation_recreates_deleted_prompts_and_finishes(self):
        self.prepare({'arm': (self.mask(2, 8), .9)})
        doc = self.engine.process(self.doc, regions_only=True)
        self.doc['sourceRegions'] = doc
        for region in doc:
            if not region.get('isAlpha'):
                region['deleted'] = True
        events = self.capture()
        self.engine.process(self.doc, regions_only=True)
        final = [e[3] for e in events if e[3]][-1]
        self.assertEqual(final['prompts'], 1)
        self.assertEqual(final['completed'], final['total'])
        self.assertEqual(final['fraction'], 1)


if __name__ == '__main__':
    unittest.main()
