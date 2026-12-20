"""Live2D D3D12 移植の確認用 (L2D1) : D3D11 版と D3D12 版で全部の場面を描いて比べる

使い方 : python Live2D/Tests/run_tests.py [--config Release|Debug] [--perf フレーム数] [--out 出力フォルダ]
  - 先に CubismD3D11Reference / CubismD3D12Test をビルドしておく (Live2D/x64/<構成>/)
  - SDK はリポジトリ直下の CubismSdkForNative-5-r.5、ひよりは CubismSample_hiyori_ja (どちらも git には入れていない)
  - D3D12 版は D3D12 のデバッグレイヤーを付けて動かす (エラーが 1 個でもあれば失敗)
  - --perf を付けると、場面ごとの GPU / CPU の時間も出す (デバッグレイヤーは外す)
  - Live2DDllTest があれば (v7.9 L2D2)、Live2D.dll の C の関数だけで描いた物も D3D12 版と比べる
"""
import os
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.abspath(os.path.join(HERE, '..', '..'))


def main():
    args = sys.argv[1:]
    config = 'Release'
    perf = 0
    out = os.path.join(ROOT, 'Live2D', 'x64', 'TestOutput')
    i = 0
    while i < len(args):
        if args[i] == '--config':
            config = args[i + 1]
            i += 2
        elif args[i] == '--perf':
            perf = int(args[i + 1])
            i += 2
        elif args[i] == '--out':
            out = args[i + 1]
            i += 2
        else:
            print(__doc__)
            return 2

    bin_dir = os.path.join(ROOT, 'Live2D', 'x64', config)
    sdk = os.path.join(ROOT, 'CubismSdkForNative-5-r.5')
    models = os.path.join(ROOT, 'CubismSample_hiyori_ja')
    out11 = os.path.join(out, 'd3d11')
    out12 = os.path.join(out, 'd3d12')
    outdll = os.path.join(out, 'dll')
    diff = os.path.join(out, 'diff')
    for d in (out11, out12, outdll):
        os.makedirs(d, exist_ok=True)
        for name in os.listdir(d):
            if name.endswith('.png'):
                os.remove(os.path.join(d, name))

    common = ['--sdk', sdk, '--models', models]
    runs = [
        ('D3D11', [os.path.join(bin_dir, 'CubismD3D11Reference.exe')] + common + ['--out', out11]),
        ('D3D12', [os.path.join(bin_dir, 'CubismD3D12Test.exe')] + common + ['--out', out12, '--debug']),
    ]
    failed = False
    for label, cmd in runs:
        print('==== %s (%s)' % (label, config), flush=True)
        result = subprocess.run(cmd)
        if result.returncode != 0:
            print('%s exit code %d' % (label, result.returncode))
            failed = True

    print('==== compare', flush=True)
    result = subprocess.run([sys.executable, '-I', os.path.join(HERE, 'compare.py'), out11, out12, '--diff', diff])
    if result.returncode != 0:
        failed = True

    # v7.9 L2D2 : Live2D.dll (エンジンが使う C の関数) で描いた物を D3D12 版と比べる (同じ名前の場面だけ)
    dll_exe = os.path.join(bin_dir, 'Live2DDllTest.exe')
    if os.path.exists(dll_exe):
        print('==== Live2D.dll (%s)' % config, flush=True)
        result = subprocess.run([dll_exe] + common + ['--out', outdll, '--debug'])
        if result.returncode != 0:
            print('Live2D.dll exit code %d' % result.returncode)
            failed = True
        result = subprocess.run([sys.executable, '-I', os.path.join(HERE, 'compare.py'), outdll, out12, '--diff', diff])
        if result.returncode != 0:
            failed = True
    else:
        print('==== Live2D.dll : SKIP (%s が無い)' % dll_exe)

    if perf > 0:
        perf11 = os.path.join(out, 'perf11')
        perf12 = os.path.join(out, 'perf12')
        os.makedirs(perf11, exist_ok=True)
        os.makedirs(perf12, exist_ok=True)
        print('==== perf (%d frames)' % perf, flush=True)
        subprocess.run([os.path.join(bin_dir, 'CubismD3D11Reference.exe')] + common + ['--out', perf11, '--perf', str(perf)])
        subprocess.run([os.path.join(bin_dir, 'CubismD3D12Test.exe')] + common + ['--out', perf12, '--perf', str(perf)])

    print('RUN', 'FAIL' if failed else 'PASS')
    return 1 if failed else 0


if __name__ == '__main__':
    sys.exit(main())
