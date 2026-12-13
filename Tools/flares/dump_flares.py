"""Dump every LensFlare (class 123) in the original Dead Trigger data: level file, GameObject path,
world position, flare asset, colour, brightness, fade speed, ignore layers, directional, enabled.
Usage: python -I dump_flares.py <data dir> <out json>"""
import sys, os, json, math
import UnityPy
from UnityPy.enums import ClassIDType

data, out = sys.argv[1], sys.argv[2]
env = UnityPy.load(data)


def quat_rot(q, v):
    x, y, z, w = q
    # v' = q v q*
    ix = w * v[0] + y * v[2] - z * v[1]
    iy = w * v[1] + z * v[0] - x * v[2]
    iz = w * v[2] + x * v[1] - y * v[0]
    iw = -x * v[0] - y * v[1] - z * v[2]
    return (ix * w + iw * -x + iy * -z - iz * -y,
            iy * w + iw * -y + iz * -x - ix * -z,
            iz * w + iw * -z + ix * -y - iy * -x)


def quat_mul(a, b):
    ax, ay, az, aw = a
    bx, by, bz, bw = b
    return (aw * bx + ax * bw + ay * bz - az * by,
            aw * by - ax * bz + ay * bw + az * bx,
            aw * bz + ax * by - ay * bx + az * bw,
            aw * bw - ax * bx - ay * by - az * bz)


def _g(d, k):
    return d[k] if isinstance(d, dict) else getattr(d, k)


def v3(d):
    return (_g(d, 'x'), _g(d, 'y'), _g(d, 'z'))


def q4(d):
    return (_g(d, 'x'), _g(d, 'y'), _g(d, 'z'), _g(d, 'w'))


def deref(pptr):
    try:
        if pptr.path_id == 0:
            return None
        return pptr.read()
    except Exception:
        return None


def go_name(go):
    try:
        return go.m_Name
    except Exception:
        return '?'


def transform_of(go):
    for c in go.m_Component:
        if isinstance(c, tuple):
            cid, ptr = c
            if cid in (4, 224):
                return ptr.read()
            continue
        comp = c.component if hasattr(c, 'component') else c
        try:
            if comp.type.name in ('Transform', 'RectTransform'):
                return comp.read()
        except Exception:
            pass
    return None


def world(tr):
    """world position and path of a Transform"""
    pos = (0.0, 0.0, 0.0)
    names = []
    chain = []
    t = tr
    guard = 0
    while t is not None and guard < 64:
        chain.append(t)
        g = deref(t.m_GameObject)
        names.append(go_name(g) if g else '?')
        t = deref(t.m_Father)
        guard += 1
    # apply from the root down
    wpos = (0.0, 0.0, 0.0)
    wrot = (0.0, 0.0, 0.0, 1.0)
    wscale = (1.0, 1.0, 1.0)
    for t in reversed(chain):
        lp = v3(t.m_LocalPosition)
        lr = q4(t.m_LocalRotation)
        ls = v3(t.m_LocalScale)
        sp = (lp[0] * wscale[0], lp[1] * wscale[1], lp[2] * wscale[2])
        rp = quat_rot(wrot, sp)
        wpos = (wpos[0] + rp[0], wpos[1] + rp[1], wpos[2] + rp[2])
        wrot = quat_mul(wrot, lr)
        wscale = (wscale[0] * ls[0], wscale[1] * ls[1], wscale[2] * ls[2])
    return wpos, '/'.join(reversed(names))


rows = []
flare_names = {}
for obj in env.objects:
    if obj.type != ClassIDType.LensFlare:
        continue
    try:
        tt = obj.read_typetree()
    except Exception as e:
        rows.append({'file': obj.assets_file.name, 'error': str(e)})
        continue
    lf = obj.read()
    go = deref(lf.m_GameObject)
    tr = transform_of(go) if go else None
    pos, path = world(tr) if tr else ((0, 0, 0), go_name(go) if go else '?')
    fl = tt.get('m_Flare', {})
    fname = None
    try:
        fobj = deref(lf.m_Flare)
        if fobj is not None:
            fname = fobj.m_Name
    except Exception:
        pass
    rows.append({
        'file': obj.assets_file.name,
        'path': path,
        'pos': [round(p, 4) for p in pos],
        'go_active': bool(getattr(go, 'm_IsActive', True)) if go else None,
        'layer': getattr(go, 'm_Layer', None) if go else None,
        'enabled': tt.get('m_Enabled'),
        'flare': fname,
        'flare_ref': fl,
        'color': tt.get('m_Color'),
        'brightness': tt.get('m_Brightness'),
        'fadeSpeed': tt.get('m_FadeSpeed'),
        'ignoreLayers': tt.get('m_IgnoreLayers'),
        'directional': tt.get('m_Directional'),
    })

with open(out, 'w') as f:
    json.dump(rows, f, indent=1, default=str)
by = {}
for r in rows:
    by.setdefault(r['file'], 0)
    by[r['file']] += 1
print(len(rows), 'lens flares')
for k in sorted(by, key=lambda s: (len(s), s)):
    print(' ', k, by[k])
fl = {}
for r in rows:
    fl[r.get('flare')] = fl.get(r.get('flare'), 0) + 1
print('flare assets:', fl)
