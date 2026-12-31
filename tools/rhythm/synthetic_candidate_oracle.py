"""Private known-synthetic report candidate coverage; oracle is an unattainable
reference-dependent ceiling, not a selection rule or independent holdout.
Requires synthetic_report_regression from tools/rhythm and its dependencies.
No track identities, labels, individual scores or audio bytes are returned.
"""
import argparse
from collections import Counter, defaultdict
import json
from pathlib import Path
import zipfile

import numpy as np

from synthetic_report_regression import (RATE, clock_frames, counts, digest, metric,
                                         pack_inventory, phase, probe_packet_clock, csv_rows)
from report_regression import coordinates, grid, read_json, unique_entries, verified_report
from rhythm_metrics import timing_errors
from hypothesis_margin_audit import read_windows, score_windows, describe_margins

NAMED = ('predicted','audit-baseline','joint','joint-alternative','hybrid-tempogram',
         'envelope-rise','envelope-decay','envelope-hybrid','envelope-refined-decay',
         'role-selected','template-ranked','template-guarded','template-conditional-ranked',
         'template-conditional-guarded','template-soft-ranked','template-soft-guarded')
FAMILIES = ('metric','refined-metric')


def families(bundle,prefix,name,total,entries):
    """Validate complete full-grid candidate inventories, not local hypotheses."""
    a,b=prefix+name+'-paths.csv',prefix+name+'-beats.csv'
    if a not in entries and b not in entries:return []
    if a not in entries or b not in entries:raise ValueError('incomplete path family')
    inventory={}
    for r in csv_rows(bundle,a):
        if r['id'] in inventory:raise ValueError('duplicate metric path')
        inventory[r['id']]=int(r['beat_count'])
    by_path=defaultdict(list)
    for r in csv_rows(bundle,b):
        if r['id'] not in inventory:raise ValueError('unlisted metric path')
        by_path[r['id']].append(int(r['frame']))
    result=[]
    for key,n in inventory.items():
        values=by_path[key]
        if n!=len(values):raise ValueError('metric path count mismatch')
        result.append(coordinates(values,total))
    return result


def f1(row):
    h,p,r=row
    return 2*h/(p+r) if p+r else 0.


def score(pred,ref,bpm):
    a=counts(pred,ref,70)
    estimate=60*RATE/np.median(np.diff(pred)) if len(pred)>=4 else None
    if estimate is None:kind='missing_or_short_grid'
    elif abs(estimate/bpm-1)<=.04:kind='strict_median_bpm_f1_low' if f1(a)<.8 else 'strict_median_bpm_f1_high'
    elif any(abs(estimate/bpm/k-1)<=.04 for k in (.5,2)):kind='octave_median_bpm_error'
    else:kind='other_median_bpm_error'
    return dict(at70=a,at20=counts(pred,ref,20),kind=kind,
                errors=-timing_errors(pred,ref,70*RATE//1000)/(RATE/1000))


def summary(items):
    return dict(tracks=len(items),at70=metric([s['at70'] for s in items]),
                at20=metric([s['at20'] for s in items]),phase70=phase([s['errors'] for s in items]),
                median_bpm_error_types=dict(Counter(s['kind'] for s in items)))


def oracle(track,keys):
    # Frozen objective F1@70 only; 20ms and errors describe the same chosen path.
    candidates=[s for k in keys for s in track.get(k,[])]
    return max(candidates,key=lambda s:f1(s['at70']))


def summarize_tracks(tracks):
    confirmed=[t['confirmed'][0] for t in tracks]
    result=dict(tracks=len(tracks),confirmed=summary(confirmed))
    result['local_spectral_margin']=describe_margins(
        [row for t in tracks for row in t.get('local_margin_rows', [])],
        sum(t.get('local_window_count', 0) for t in tracks))
    for name in NAMED:
        paired=[(t['confirmed'][0],t[name][0]) for t in tracks if t.get(name) and t[name][0]['at70'][1]>0]
        result[name]=dict(nonempty=len(paired),exported=sum(name in t for t in tracks),
                          available_candidate=summary([x[1] for x in paired]),
                          paired_confirmed=summary([x[0] for x in paired]))
    for family in FAMILIES:
        lengths=[sum(v['at70'][1]>0 for v in t.get(family,[])) for t in tracks]
        result[family]=dict(nonempty_tracks=sum(n>0 for n in lengths),
                            nonempty_paths=sum(lengths),min_paths=min(lengths),max_paths=max(lengths))
    for name,keys in [('named_oracle',('confirmed',*NAMED)),
                      ('full_grid_oracle',('confirmed',*NAMED,*FAMILIES))]:
        selected=[oracle(t,keys) for t in tracks]
        gain=[f1(s['at70'])-f1(c['at70']) for s,c in zip(selected,confirmed)]
        # Ties retain the original pool order (confirmed first). Deduplicated
        # score objects preserve that ordering without inventing a ranker.
        winner_sources=Counter(next(k for k in keys if any(v is chosen for v in track.get(k,[])))
                               for chosen,track in zip(selected,tracks))
        result[name]=dict(summary=summary(selected),winner_sources=dict(winner_sources),
                          improved_tracks=sum(g>1e-12 for g in gain),
                          macro_gain=float(np.mean(gain)),
                          recovered_to_f1_point8=sum(f1(c['at70'])<.8<=f1(s['at70']) for s,c in zip(selected,confirmed)),
                          still_below_f1_point8=sum(f1(s['at70'])<.8 for s in selected))
    return result


def evaluate(pack_path,report_path,offset,verify=False):
    if type(offset) is not int or offset<0:raise ValueError('require nonnegative declared source offset')
    cohorts=defaultdict(lambda:{'raw':[],'fixed_offset':[]})
    matched=set();seen=set();clock=[0,0];dedup_counts=[];local_hypotheses=0
    with zipfile.ZipFile(pack_path) as pack, verified_report(report_path) as bundle:
        references,rate=pack_inventory(pack);entries=unique_entries(bundle)
        roots={n.removesuffix('/annotations.json') for n in entries if n.startswith('tracks/') and n.endswith('/annotations.json')}
        summaries={n.removesuffix('/diagnostics/rhythm-summary.json') for n in entries if n.endswith('/diagnostics/rhythm-summary.json')}
        if roots!=summaries or not roots:raise ValueError('incomplete report')
        for root in sorted(roots):
            prefix=root+'/diagnostics/'
            data=read_json(bundle,prefix+'rhythm-summary.json');anno=read_json(bundle,root+'/annotations.json')
            if len(anno)!=1 or anno[0]['Id']!=data['track']:raise ValueError('report identity mismatch')
            identity=data['track'].lower()
            if identity in seen:raise ValueError('duplicate report identity')
            seen.add(identity)
            if identity not in references:continue
            matched.add(identity);r=references[identity];total=data['audioFrames']
            if data['schemaVersion']!=1 or data['traceSchema']!=18 or data['sampleRateHz']!=RATE or type(total) is not int or total<=0:raise ValueError('report clock mismatch')
            if data['outcome'] not in ('grid','no-estimate','low-confidence'):raise ValueError('invalid outcome')
            metadata=bundle.read(prefix+'metadata.txt').decode('utf-8-sig').splitlines()
            if 'Origin: fresh analysis at export, not the saved report analysis.txt' not in metadata or 'Decoder: NLayer' not in metadata:raise ValueError('expected fresh NLayer diagnostic analysis')
            if verify:
                x,y=probe_packet_clock(pack,r,total,offset);clock[0]+=int(x);clock[1]+=int(y)
            if not len(r['beats']):continue # no negative metrics; inventory discloses exclusion
            beatfile=prefix+'beats.csv'
            confirmed=grid(bundle,beatfile,total) if beatfile in entries else np.empty(0,dtype=np.int64)
            if len(confirmed)!=data['beats'] or beatfile not in entries and data['outcome']!='no-estimate':raise ValueError('invalid confirmed export')
            if data['outcome']!='grid':confirmed=np.empty(0,dtype=np.int64)
            paths={'confirmed':[confirmed]}
            for name in NAMED:
                namecsv=prefix+name+'-beats.csv'
                if namecsv in entries:paths[name]=[grid(bundle,namecsv,total)]
            for name in FAMILIES:paths[name]=families(bundle,prefix,name,total,entries)
            if prefix+'rhythm-hypotheses.csv' in entries:local_hypotheses+=len(csv_rows(bundle,prefix+'rhythm-hypotheses.csv'))
            vals=[g.tobytes() for seq in paths.values() for g in seq if len(g)]
            dedup_counts.append((len(vals),len(set(vals))))
            windows=read_windows(bundle,prefix,entries,total)
            bpm=60*r['rate']/float(np.median(np.diff(r['beats'])))
            for clock_name,shift in [('raw',0),('fixed_offset',offset)]:
                ref=coordinates(clock_frames(r['beats'],r['rate'],shift),total)
                cache={};scores={}
                for name,grids in paths.items():
                    scores[name]=[]
                    for g in grids:
                        key=g.tobytes()
                        if key not in cache:cache[key]=score(g,ref,bpm)
                        scores[name].append(cache[key])
                scores['local_margin_rows']=score_windows(windows,ref) if windows is not None else []
                scores['local_window_count']=len(windows) if windows is not None else 0
                cohorts[data['analyzerVersion']][clock_name].append(scores)
    if not dedup_counts:raise ValueError('no matched positive references')
    return dict(schema=1,scope='known synthetic regression; oracle retrospective, never production selection',
                pack_sha256=digest(pack_path),report_sha256=digest(report_path),source_sample_rate=rate,
                offset_source_samples=offset,sample_rate=RATE,pack_tracks=len(references),report_tracks=len(seen),
                matched_tracks=len(matched),positive_tracks=len(dedup_counts),
                missing_negative_controls=sum(1 for k,v in references.items() if not len(v['beats']) and k not in matched),
                candidate_entries=sum(a for a,b in dedup_counts),distinct_grids=sum(b for a,b in dedup_counts),
                excluded_local_hypotheses=local_hypotheses,
                packet_clock=dict(checked=len(matched),skip_matches=clock[0],untrimmed_length_matches=clock[1]) if verify else None,
                cohorts={rev:{kind:summarize_tracks(v) for kind,v in clocks.items()} for rev,clocks in cohorts.items()})


def main():
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument('pack',type=Path);p.add_argument('report',type=Path)
    p.add_argument('--offset-source-samples',type=int,required=True)
    p.add_argument('--verify-mp3-clock',action='store_true')
    a=p.parse_args();print(json.dumps(evaluate(a.pack,a.report,a.offset_source_samples,a.verify_mp3_clock),indent=2,allow_nan=False))


if __name__=='__main__':main()
