"""Put the original LensFlare components back on the level scenes' flare points.

The rip kept the flare points (empty "flara", "slunce", "sun" GameObjects) and the .flare assets in Assets/Flare, but
dropped every LensFlare component (class 123). dump_flares.py read all 228 of them from the game's own data (the
2.0.2 OBB, main.20020065.com.madfingergames.deadtrigger.obb) and match_flares.py paired each with its point in the
project's scenes by world position (all 228 within 0.01 units). This writes them back from flare_map.json.

Safe to run again: points that already have a LensFlare are skipped. Also switches the world camera's FlareLayer back
on in ulicka_night (it was turned off with the ProFlares experiment, which was later removed).

Usage (from the project root): python -I Tools/flares/restore_flares.py Tools/flares/flare_map.json"""
import json
import os
import re
import struct
import sys

FLARES = {  # .flare asset GUIDs in Assets/Flare
    'Flare_light_1': '985c0a94aee21a149960a60b6372dd9f',
    'Flare_sun 2': '1648f613770323f4c825cd3bbf9d0ef4',
    'Flare_sun': '6131a981d41d81f458ac5dbff65f6631',
    'Flare_sun_mall': 'aa7132c35f25e4b4c9b3b2bbaef66e35',
}


def f32(x):
    """shortest text that reads back as the same 32-bit float (as Unity writes them)"""
    target = struct.unpack('f', struct.pack('f', float(x)))[0]
    for digits in range(1, 10):
        s = '%.*g' % (digits, target)
        if struct.unpack('f', struct.pack('f', float(s)))[0] == target:
            return s
    return repr(target)


def lens_flare_doc(fid, go, r):
    c = r['color']
    return ('--- !u!123 &%s\n'
            'LensFlare:\n'
            '  m_ObjectHideFlags: 0\n'
            '  m_PrefabParentObject: {fileID: 0}\n'
            '  m_PrefabInternal: {fileID: 0}\n'
            '  m_GameObject: {fileID: %s}\n'
            '  m_Enabled: %d\n'
            '  m_Flare: {fileID: 12100000, guid: %s, type: 2}\n'
            '  m_Color: {r: %s, g: %s, b: %s, a: %s}\n'
            '  m_Brightness: %s\n'
            '  m_FadeSpeed: %s\n'
            '  m_IgnoreLayers:\n'
            '    serializedVersion: 2\n'
            '    m_Bits: %d\n'
            '  m_Directional: %d\n') % (
        fid, go, 1 if r['enabled'] else 0, FLARES[r['flare']], f32(c['r']), f32(c['g']), f32(c['b']), f32(c['a']),
        f32(r['brightness']), f32(r['fadeSpeed']), int(r['ignoreLayers']), 1 if r['directional'] else 0)


def main():
    mapping = json.load(open(sys.argv[1]))
    root = 'Assets'
    total = 0
    for scene, rows in mapping.items():
        path = os.path.join(root, scene)
        raw = open(path, 'rb').read()
        crlf = b'\r\n' in raw[:4000]
        text = raw.decode('utf-8').replace('\r\n', '\n')
        ids = [int(x) for x in re.findall(r'^--- !u!\d+ &(\d+)', text, re.M)]
        next_id = max(ids) + 1
        added = []
        for r in rows:
            go = r['go']
            m = re.search(r'^--- !u!1 &%s\n(.*?)(?=^--- |\Z)' % go, text, re.M | re.S)
            if not m:
                print('  %s: GameObject %s not found (%s), skipped' % (scene, go, r['path']))
                continue
            body = m.group(1)
            comp_ids = re.findall(r'component: \{fileID: (\d+)\}', body)
            if any(re.search(r'^--- !u!123 &%s\n' % c, text, re.M) for c in comp_ids):
                continue
            fid = str(next_id)
            next_id += 1
            last = re.findall(r'  - component: \{fileID: \d+\}\n', body)[-1]
            new_body = body.replace(last, last + '  - component: {fileID: %s}\n' % fid, 1)
            text = text[:m.start(1)] + new_body + text[m.end(1):]
            added.append(lens_flare_doc(fid, go, r))
        if scene.endswith('ulicka_night.unity'):
            # the world camera's FlareLayer (component 124) back on
            # (Unity 2017 writes the FlareLayer under a "Behaviour:" header)
            text, n = re.subn(r'(^--- !u!124 &\d+\n(?:FlareLayer|Behaviour):\n(?:  .*\n)*?  m_Enabled: )0', r'\g<1>1', text, flags=re.M)
            if n:
                print('  %s: FlareLayer switched back on' % scene)
        if added:
            if not text.endswith('\n'):
                text += '\n'
            text += ''.join(added)
        if crlf:
            text = text.replace('\n', '\r\n')
        if added or scene.endswith('ulicka_night.unity'):
            open(path, 'wb').write(text.encode('utf-8'))
        print('%-36s %3d lens flares added' % (scene, len(added)))
        total += len(added)
    print('total', total)


if __name__ == '__main__':
    main()
