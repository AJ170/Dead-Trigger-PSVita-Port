"""Match the original game's LensFlares (flares_v2.json from dump_flares.py) to the project's empty flare points.
Writes flare_map.json: per scene, the GameObject fileID of each point and the original LensFlare settings.
Usage: python -I match_flares.py <project Assets dir> <flares_v2.json> <out json>"""
import json
import math
import os
import re
import sys
from collections import defaultdict

assets, src, out = sys.argv[1], sys.argv[2], sys.argv[3]
LEVELS = {
    'level1': 'Levels/Game/City.unity', 'level2': 'Levels/Test/arealights.unity',
    'level3': 'Levels/Test/graveyard.unity', 'level4': 'Levels/Test/graveyard_final.unity',
    'level5': 'Levels/Test/arena_3.unity', 'level6': 'Levels/Test/northpole.unity',
    'level7': 'Levels/Test/blue_corridors.unity', 'level8': 'Levels/Test/bunkr_2.unity',
    'level9': 'Levels/Test/bunkr_2b.unity', 'level10': 'Levels/Test/mall.unity',
    'level11': 'Levels/Test/strecha.unity', 'level12': 'Levels/Test/subway.unity',
    'level13': 'Levels/Test/ulicka_01.unity', 'level14': 'Levels/Test/ulicka_night.unity',
    'level15': 'Levels/Test/underpass.unity',
}
doc_re = re.compile(r'^--- !u!(\d+) &(-?\d+)( stripped)?', re.M)
vec_re = r'\{x: ([-\d.eE+]+), y: ([-\d.eE+]+), z: ([-\d.eE+]+)(?:, w: ([-\d.eE+]+))?\}'


def qrot(q, v):
    x, y, z, w = q
    ix = w * v[0] + y * v[2] - z * v[1]
    iy = w * v[1] + z * v[0] - x * v[2]
    iz = w * v[2] + x * v[1] - y * v[0]
    iw = -x * v[0] - y * v[1] - z * v[2]
    return (ix * w - iw * x - iy * z + iz * y,
            iy * w - iw * y - iz * x + ix * z,
            iz * w - iw * z - ix * y + iy * x)


def qmul(a, b):
    ax, ay, az, aw = a
    bx, by, bz, bw = b
    return (aw * bx + ax * bw + ay * bz - az * by, aw * by - ax * bz + ay * bw + az * bx,
            aw * bz + ax * by - ay * bx + az * bw, aw * bw - ax * bx - ay * by - az * bz)


def parse(path):
    text = open(path, encoding='utf-8', errors='replace').read()
    starts = [(m.start(), m.group(1), m.group(2), bool(m.group(3))) for m in doc_re.finditer(text)]
    name, comps, active, tr, local, father = {}, {}, {}, {}, {}, {}
    for i, (pos, cls, fid, stripped) in enumerate(starts):
        end = starts[i + 1][0] if i + 1 < len(starts) else len(text)
        doc = text[pos:end]
        if cls == '1':
            m = re.search(r'm_Name: (.*)', doc)
            name[fid] = m.group(1).strip() if m else '?'
            comps[fid] = re.findall(r'component: \{fileID: (-?\d+)\}', doc) or re.findall(r'- \d+: \{fileID: (-?\d+)\}', doc)
            a = re.search(r'm_IsActive: (\d)', doc)
            active[fid] = a.group(1) == '1' if a else True
        elif cls == '4' and not stripped:
            g = re.search(r'm_GameObject: \{fileID: (-?\d+)\}', doc)
            if not g:
                continue
            p = re.search(r'm_LocalPosition: ' + vec_re, doc)
            r = re.search(r'm_LocalRotation: ' + vec_re, doc)
            s = re.search(r'm_LocalScale: ' + vec_re, doc)
            f = re.search(r'm_Father: \{fileID: (-?\d+)\}', doc)
            tr[g.group(1)] = fid
            if not (p and r and s):
                bad.append(doc[:400])
                continue
            local[fid] = (tuple(float(x) for x in p.groups()[:3]), tuple(float(x) for x in r.groups()),
                          tuple(float(x) for x in s.groups()[:3]))
            father[fid] = f.group(1) if f else '0'
    tr_go = {t: g for g, t in tr.items()}

    def world(t):
        chain = []
        while t in local:
            chain.append(t)
            t = father.get(t, '0')
        complete = t == '0'
        wp, wr, ws = (0.0, 0.0, 0.0), (0.0, 0.0, 0.0, 1.0), (1.0, 1.0, 1.0)
        names = []
        for c in reversed(chain):
            lp, lr, ls = local[c]
            rp = qrot(wr, (lp[0] * ws[0], lp[1] * ws[1], lp[2] * ws[2]))
            wp = (wp[0] + rp[0], wp[1] + rp[1], wp[2] + rp[2])
            wr = qmul(wr, lr)
            ws = (ws[0] * ls[0], ws[1] * ls[1], ws[2] * ls[2])
            names.append(name.get(tr_go.get(c), '?'))
        return wp, '/'.join(names), complete

    return name, comps, active, tr, world


bad = []
rows = json.load(open(src))
result = {}
report = []
for level, scene in LEVELS.items():
    orig = [r for r in rows if r['file'] == level]
    if not orig:
        continue
    name, comps, active, tr, world = parse(os.path.join(assets, scene))
    names = {r['path'].split('/')[-1] for r in orig}
    cands = []
    for g, n in name.items():
        if n in names and g in tr:
            wp, path, complete = world(tr[g])
            cands.append({'go': g, 'name': n, 'path': path, 'pos': wp, 'complete': complete,
                          'empty': len(comps.get(g, [])) == 1, 'active': active.get(g, True)})
    used = set()
    matched = []
    # closest pairs first, same name and same path required
    pairs = []
    for i, r in enumerate(orig):
        for j, c in enumerate(cands):
            if c['name'] != r['path'].split('/')[-1]:
                continue
            d = math.sqrt(sum((a - b) ** 2 for a, b in zip(r['pos'], c['pos'])))
            pairs.append((d, r['path'] != c['path'], i, j))
    pairs.sort()
    done_o = set()
    for d, pathdiff, i, j in pairs:
        if i in done_o or j in used:
            continue
        done_o.add(i)
        used.add(j)
        r, c = orig[i], cands[j]
        matched.append({'go': c['go'], 'path': c['path'], 'dist': round(d, 4), 'path_differs': pathdiff,
                        'empty': c['empty'], 'active_orig': r['go_active'], 'active_now': c['active'],
                        'flare': r['flare'], 'color': r['color'], 'brightness': r['brightness'],
                        'fadeSpeed': r['fadeSpeed'], 'ignoreLayers': r['ignoreLayers'].get('m_Bits') if isinstance(r['ignoreLayers'], dict) else r['ignoreLayers'],
                        'directional': r['directional'], 'enabled': r['enabled']})
    result[scene] = matched
    far = [m for m in matched if m['dist'] > 0.01]
    report.append('%-34s orig %3d  points %3d  matched %3d  dist>0.01: %d  path differs: %d  not empty: %d  active changed: %d' % (
        scene, len(orig), len(cands), len(matched), len(far), sum(m['path_differs'] for m in matched),
        sum(not m['empty'] for m in matched), sum(m['active_orig'] != m['active_now'] for m in matched)))
    for m in far[:4]:
        report.append('     far: %s %.3f' % (m['path'], m['dist']))
json.dump(result, open(out, 'w'), indent=1)
print('\n'.join(report))
