"""Rewrite PlayerSettings in a Unity 2017.4.40 globalgamemanagers to the 2017.4.4 layout the Vita player reads.
Minimal patch: only the PlayerSettings object's bytes change; later objects move by a multiple of 8 and their
offsets and the file size are updated. Everything else stays exactly as Unity wrote it.
Usage: python -I fix_playersettings.py <in.vpk> <out.vpk> [reference_2017.4.4.vpk]"""
import struct
import sys
import zipfile

import UnityPy
from UnityPy.helpers import Tpk
from UnityPy.helpers.UnityVersion import UnityVersion

GGM = 'Media/globalgamemanagers'
PLAYER_SETTINGS = 129


def parse(buf):
    """format 17 serialized file without type trees -> header fields, object table entries"""
    meta_size, file_size, fmt, data_off = struct.unpack_from('>IIII', buf, 0)
    assert fmt == 17 and buf[0x10] == 0, 'expects format 17, little-endian'
    o = 0x14
    end = buf.index(b'\0', o)
    version = buf[o:end].decode()
    o = end + 1
    platform, = struct.unpack_from('<I', buf, o); o += 4
    type_trees = buf[o]; o += 1
    assert type_trees == 0, 'file has type trees'
    count, = struct.unpack_from('<I', buf, o); o += 4
    classes = []
    for _ in range(count):
        cid, stripped, script_index = struct.unpack_from('<iBh', buf, o); o += 7
        if cid == 114:
            o += 16
        o += 16
        classes.append(cid)
    nobj, = struct.unpack_from('<I', buf, o); o += 4
    o = (o + 3) & ~3
    objects = []  # (table offset, path id, start, size, class id)
    for _ in range(nobj):
        path_id, start, size, type_index = struct.unpack_from('<qIIi', buf, o)
        objects.append((o, path_id, start, size, classes[type_index]))
        o += 20
    return dict(meta_size=meta_size, file_size=file_size, data_off=data_off, version=version), objects




def patch(buf):
    head, objects = parse(buf)
    assert head['version'].startswith('2017.4.40'), head['version']
    assert head['file_size'] == len(buf)
    ps = [x for x in objects if x[4] == PLAYER_SETTINGS]
    assert len(ps) == 1
    table_off, path_id, start, size, _ = ps[0]

    env = UnityPy.load(buf)
    obj = [o for o in env.objects if o.type.name == 'PlayerSettings'][0]
    info = Tpk.get_typetree().ClassInformation[PLAYER_SETTINGS]
    new_nodes = Tpk.generate_node(info.getVersionedClass(UnityVersion.from_str('2017.4.40f1')))
    old_nodes = Tpk.generate_node(info.getVersionedClass(UnityVersion.from_str('2017.4.4f1')))
    tree = obj.read_typetree(nodes=new_nodes, wrap=False, check_read=True)
    custom = bool(tree.pop('iosUseCustomAppBackgroundBehavior'))
    tree['iosAppInBackgroundBehavior'] = -1 if custom else 0  # 2017.4.4 enum: Custom = -1, Suspend = 0
    converted = obj.save_typetree(tree, nodes=old_nodes)

    a0 = head['data_off'] + start
    old_end = (start + size + 7) & ~7
    new_end = (start + len(converted) + 7) & ~7
    shift = new_end - old_end
    later = [x for x in objects if x[2] > start]
    assert all(x[2] >= old_end for x in later), 'an object starts inside the PlayerSettings padding'
    pad = new_end - start - len(converted)
    out = bytearray(buf[:a0] + converted + b'\0' * pad + buf[head['data_off'] + old_end:])
    struct.pack_into('<I', out, table_off + 12, len(converted))
    for t, _, s, _, _ in later:
        struct.pack_into('<I', out, t + 8, s + shift)
    struct.pack_into('>I', out, 4, len(out))
    return bytes(out), converted, size, custom, shift


if __name__ == '__main__':
    src, dst = sys.argv[1], sys.argv[2]
    ref = sys.argv[3] if len(sys.argv) > 3 else None
    zin = zipfile.ZipFile(src)
    raw = zin.read(GGM)
    out, converted, old_size, custom, shift = patch(raw)
    print('PlayerSettings %d -> %d bytes (iosUseCustomAppBackgroundBehavior was %s); later objects moved %d bytes'
          % (old_size, len(converted), custom, shift))

    if ref:
        ref_env = UnityPy.load(zipfile.ZipFile(ref).read(GGM))
        ref_ps = [o for o in ref_env.objects if o.type.name == 'PlayerSettings'][0].get_raw_data()
        print("identical to the 2017.4.4 build's PlayerSettings:", converted == ref_ps)

    a = {(o.type.name, o.path_id): o.get_raw_data() for o in UnityPy.load(raw).objects}
    b = {(o.type.name, o.path_id): o.get_raw_data() for o in UnityPy.load(out).objects}
    assert a.keys() == b.keys()
    for k in a:
        assert b[k] == (converted if k[0] == 'PlayerSettings' else a[k]), k
    h0, o0 = parse(raw)
    h1, o1 = parse(out)
    assert (h0['meta_size'], h0['data_off'], h0['version']) == (h1['meta_size'], h1['data_off'], h1['version'])
    assert all(x[2] % 8 == 0 for x in o1) == all(x[2] % 8 == 0 for x in o0)
    print('globalgamemanagers %d -> %d bytes; header, type table and all %d other objects unchanged'
          % (len(raw), len(out), len(a) - 1))

    with zipfile.ZipFile(dst, 'w') as zout:
        for item in zin.infolist():
            data = out if item.filename == GGM else zin.read(item.filename)
            zi = zipfile.ZipInfo(item.filename, item.date_time)
            zi.compress_type = item.compress_type
            zi.external_attr = item.external_attr
            zout.writestr(zi, data)
    print('wrote', dst)
