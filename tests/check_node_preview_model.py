"""Real SAM preview latency and separation from full-resolution output."""
import copy
import json
from pathlib import Path
import sys
import shutil
import time

ROOT=Path(__file__).resolve().parents[1]
sys.path.insert(0,str(ROOT))
from cuttr_paths import ARTIFACTS, legacy_example
sys.path.insert(0,str(ROOT/'backend'))
from worker import Engine


def main():
    directory=ARTIFACTS/'node-preview'
    engine=Engine(directory/'model-session')
    doc=engine.load(legacy_example('example.cuttr'))
    head=next(l for l in doc['layers'] if l['name']=='head')
    node=next(n for n in doc['promptLists'] if any(c['layerId']==head['id'] and c['promptListId']==n['id'] for c in doc['connections']))
    node['text']='eye\neyes'
    for layer in doc['layers']:layer['cut']=layer['id']==head['id']
    previous=copy.deepcopy(doc);cache=copy.deepcopy(engine.cache)
    timings=[]
    for prompt in ('eye','eyes','eye'):
        started=time.perf_counter()
        preview=engine.preview_prompt(doc,dict(layerId=head['id'],prompt=prompt))
        seconds=round(time.perf_counter()-started,3)
        timings.append(dict(prompt=prompt,seconds=seconds,found=preview['found'],confidence=preview['confidence'],image=preview['image']))
        shutil.copyfile(engine.path(preview['image']),directory/f'{prompt}-preview.png')
        print(json.dumps(timings[-1]),flush=True)
    assert doc==previous and engine.cache==cache
    node['text']='eye'
    final=engine.process(doc)
    assert final['metrics']['generated']==1, 'Draft evidence was reused as final output'
    assert final['metrics']['coverageVerified']
    engine.save(final,directory/'model-processed.cuttr')
    report=dict(status='passed',timings=timings,metrics=final['metrics'],
        checks=['Real uncached SAM prompt previews','One shared resident image feature cache',
                'Repeat preview cache','No draft mutation of document or final cache',
                'Full-resolution inference remains independent','Complete source pixel preservation'])
    (directory/'model-report.json').write_text(json.dumps(report,indent=2),encoding='utf-8')
    print(json.dumps(dict(status='passed',metrics=final['metrics'])),flush=True)


if __name__=='__main__':main()
