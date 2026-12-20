"""Live2D D3D12 移植の確認用 (L2D1) : D3D11 版と D3D12 版の PNG を比べる

使い方 : python compare.py <D3D11の出力フォルダ> <D3D12の出力フォルダ> [--diff <差の画像を書くフォルダ>]
  - 同じ名前の PNG を 1 画素ずつ比べ、チャンネルの差の最大 / 平均 / 差のある画素の割合を出す
  - 標準のライブラリだけで PNG を読む (8bit RGBA、インターレース無し。WIC が書く物)
  - 差が 2 を超える画素が 0.1% を超えたら NG (GPU の丸めの違いは 1〜2 に収まる想定)
"""
import os
import struct
import sys
import zlib

MAX_ALLOWED_DIFF = 2
MAX_BAD_RATIO = 0.001


def read_png(path):
    with open(path, 'rb') as f:
        data = f.read()
    if data[:8] != b'\x89PNG\r\n\x1a\n':
        raise ValueError('not png: ' + path)
    pos = 8
    width = height = 0
    idat = b''
    while pos < len(data):
        length = struct.unpack('>I', data[pos:pos + 4])[0]
        kind = data[pos + 4:pos + 8]
        body = data[pos + 8:pos + 8 + length]
        pos += 12 + length
        if kind == b'IHDR':
            width, height, depth, color, _, _, interlace = struct.unpack('>IIBBBBB', body)
            if depth != 8 or color not in (2, 6) or interlace != 0:
                raise ValueError('unsupported png: ' + path)
            channels = 4 if color == 6 else 3
        elif kind == b'IDAT':
            idat += body
        elif kind == b'IEND':
            break
    raw = zlib.decompress(idat)
    stride = width * channels
    out = bytearray(width * height * 4)
    prev = bytearray(stride)
    p = 0
    for y in range(height):
        filt = raw[p]
        line = bytearray(raw[p + 1:p + 1 + stride])
        p += 1 + stride
        if filt == 1:
            for i in range(channels, stride):
                line[i] = (line[i] + line[i - channels]) & 0xFF
        elif filt == 2:
            for i in range(stride):
                line[i] = (line[i] + prev[i]) & 0xFF
        elif filt == 3:
            for i in range(stride):
                left = line[i - channels] if i >= channels else 0
                line[i] = (line[i] + ((left + prev[i]) >> 1)) & 0xFF
        elif filt == 4:
            for i in range(stride):
                a = line[i - channels] if i >= channels else 0
                b = prev[i]
                c = prev[i - channels] if i >= channels else 0
                pa = abs(b - c)
                pb = abs(a - c)
                pc = abs(a + b - 2 * c)
                pred = a if (pa <= pb and pa <= pc) else (b if pb <= pc else c)
                line[i] = (line[i] + pred) & 0xFF
        prev = line
        for x in range(width):
            o = (y * width + x) * 4
            s = x * channels
            out[o:o + 3] = line[s:s + 3]
            out[o + 3] = line[s + 3] if channels == 4 else 255
    return width, height, bytes(out)


def write_png(path, width, height, rgba):
    rows = b''.join(b'\x00' + rgba[y * width * 4:(y + 1) * width * 4] for y in range(height))

    def chunk(kind, body):
        return struct.pack('>I', len(body)) + kind + body + struct.pack('>I', zlib.crc32(kind + body) & 0xFFFFFFFF)

    with open(path, 'wb') as f:
        f.write(b'\x89PNG\r\n\x1a\n')
        f.write(chunk(b'IHDR', struct.pack('>IIBBBBB', width, height, 8, 6, 0, 0, 0)))
        f.write(chunk(b'IDAT', zlib.compress(rows, 6)))
        f.write(chunk(b'IEND', b''))


def compare(a_path, b_path, diff_path=None):
    wa, ha, a = read_png(a_path)
    wb, hb, b = read_png(b_path)
    if (wa, ha) != (wb, hb):
        return None
    max_diff = 0
    total = 0
    bad = 0
    covered = 0
    diff_image = bytearray(len(a)) if diff_path else None
    for i in range(0, len(a), 4):
        d = max(abs(a[i] - b[i]), abs(a[i + 1] - b[i + 1]), abs(a[i + 2] - b[i + 2]), abs(a[i + 3] - b[i + 3]))
        total += d
        if d > max_diff:
            max_diff = d
        if d > MAX_ALLOWED_DIFF:
            bad += 1
        if a[i + 3] != 0 or b[i + 3] != 0:
            covered += 1
        if diff_image is not None:
            v = min(255, d * 32)
            diff_image[i:i + 4] = bytes((v, v, v, 255))
    pixels = wa * ha
    if diff_image is not None:
        write_png(diff_path, wa, ha, bytes(diff_image))
    return {
        'max': max_diff,
        'mean': total / pixels,
        'bad_ratio': bad / pixels,
        'bad': bad,
        'covered': covered / pixels,
    }


def main():
    args = sys.argv[1:]
    diff_dir = None
    if '--diff' in args:
        i = args.index('--diff')
        diff_dir = args[i + 1]
        del args[i:i + 2]
        os.makedirs(diff_dir, exist_ok=True)
    if len(args) != 2:
        print(__doc__)
        return 2
    ref_dir, test_dir = args
    names = sorted(n for n in os.listdir(ref_dir) if n.lower().endswith('.png'))
    failures = 0
    print('%-18s %5s %8s %9s %8s %8s' % ('scenario', 'max', 'mean', 'bad>2', 'bad%', 'covered'))
    for name in names:
        test_path = os.path.join(test_dir, name)
        if not os.path.exists(test_path):
            print('%-18s MISSING' % name[:-4])
            failures += 1
            continue
        diff_path = os.path.join(diff_dir, name) if diff_dir else None
        r = compare(os.path.join(ref_dir, name), test_path, diff_path)
        if r is None:
            print('%-18s SIZE MISMATCH' % name[:-4])
            failures += 1
            continue
        ok = r['bad_ratio'] <= MAX_BAD_RATIO and r['covered'] > 0.01
        if not ok:
            failures += 1
        print('%-18s %5d %8.4f %9d %7.3f%% %7.1f%% %s' % (
            name[:-4], r['max'], r['mean'], r['bad'], r['bad_ratio'] * 100.0, r['covered'] * 100.0, 'OK' if ok else 'NG'))
    print('RESULT', 'PASS' if failures == 0 else 'FAIL (%d)' % failures)
    return 0 if failures == 0 else 1


if __name__ == '__main__':
    sys.exit(main())
