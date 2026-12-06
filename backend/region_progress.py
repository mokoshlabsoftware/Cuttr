"""Fixed region workload, with timings kept separate for unlike operations."""
import math
import time


class RegionProgress:
    def __init__(self, jobs, layers, missing, editable, clock=time.monotonic, finalize_regions=False):
        self.clock = clock
        self.tasks = {}
        self.samples = {}
        self.active = None
        self.started = clock()
        self.layer_count = len(layers)
        self.prompt_count = len(jobs)
        self.new_masks = len(missing)
        if missing:
            self.add(('model',), 'model', 1)
        for layer, prompt, key in jobs:
            pixels = max(1, layer['width'] * layer['height'])
            self.add(('mask', layer['id'], key), 'inference' if key in missing else 'cached', pixels)
            self.add(('source', layer['id'], key), 'source', pixels)
        for layer in layers:
            pixels = max(1, layer['width'] * layer['height'])
            prompts = sum(l['id'] == layer['id'] for l, _, _ in jobs)
            self.add(('alpha', layer['id']), 'alpha', pixels)
            if editable:
                self.add(('separate', layer['id']), 'separate', pixels * max(1, prompts))
                # Islands are discovered later; one planned batch includes all
                # parts and the remainder for this layer. Its total never grows.
                self.add(('parts', layer['id']), 'parts', pixels * (prompts + 1))
            if finalize_regions:
                self.add(('finalize',layer['id']), 'finalize',pixels * max(1,prompts))

    def add(self, key, kind, weight):
        self.tasks[key] = dict(kind=kind, weight=weight, fraction=0.0)

    def begin(self, key):
        self.active = key
        self.started = self.clock()

    def advance(self, fraction=1.0):
        if self.active is None:
            return
        task = self.tasks[self.active]
        fraction = min(1.0, max(task['fraction'], fraction))
        delta = fraction - task['fraction']
        if delta <= 0:
            return
        now = self.clock()
        seconds, weight = self.samples.get(task['kind'], (0.0, 0.0))
        self.samples[task['kind']] = (seconds + now - self.started, weight + delta * task['weight'])
        task['fraction'] = fraction
        self.started = now
        if fraction == 1:
            self.active = None

    def snapshot(self):
        remaining = 0.0
        for key, task in self.tasks.items():
            if task['fraction'] == 1:
                continue
            sample = self.samples.get(task['kind'])
            if sample is None or sample[0] < .25:
                remaining = None
                break
            estimate = sample[0] / sample[1] * task['weight'] * (1 - task['fraction'])
            if key == self.active:
                spent = self.clock() - self.started
                # An overdue unit invalidates the ETA; never promise zero while
                # a slow boundary is still being fitted.
                if spent >= estimate:
                    remaining = None
                    break
                estimate -= spent
            remaining += estimate
        total = len(self.tasks)
        return dict(completed=sum(t['fraction'] == 1 for t in self.tasks.values()), total=total,
                    fraction=sum(t['fraction'] for t in self.tasks.values()) / total if total else 1,
                    layers=self.layer_count, prompts=self.prompt_count, newMasks=self.new_masks,
                    remainingSeconds=math.ceil(remaining) if remaining is not None else None)
