"""Compile Android Player branches and compare them with the pre-GC SDK client.

Runs copied sources with the installed Unity Mono runtime, not on Android.
No application Library files, project settings, native SDK or devices are used.
"""
from pathlib import Path
import argparse
import datetime
import hashlib
import json
import shutil
import subprocess

HERE = Path(__file__).resolve().parent
REPO = HERE.parents[1]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--unity-data', default='D:/Program Files/unity/2022.3.62f3/Editor/Data')
    parser.add_argument('--output', default='D:/vrcontent/MOSAIC-VR/ValidationRuns/quest-sdk-isolation-20260920')
    parser.add_argument('--git', default='C:/Users/zhouc/.cache/codex-runtimes/codex-primary-runtime/dependencies/native/git/cmd/git.exe')
    parser.add_argument('--baseline', default='7b1400e8^')
    args = parser.parse_args()
    unity = Path(args.unity_data)
    output = Path(args.output).resolve() / ('android-legacy-' + datetime.datetime.now().strftime('%Y%m%d-%H%M%S'))
    output.mkdir(parents=True)
    sdkroot = REPO / 'Assets/NokovMotionCapture/Nokov'
    originals = {
        'Client.cs': sdkroot / 'Plugins/Managed/NokovSDKLib/Client.cs',
        'NokovFrameReader.cs': sdkroot / 'Plugins/Managed/NokovSDKLib/NokovFrameReader.cs',
        'AndroidLegacySmoke.cs': HERE / 'AndroidLegacySmoke.cs',
        'CSNokovSDK.dll': sdkroot / 'Plugins/x86_64/CSNokovSDK.dll',
    }
    snapshots = {}
    hashes = {}
    for name, original in originals.items():
        data = original.read_bytes()
        hashes[str(original)] = hashlib.sha256(data).hexdigest()
        snapshots[name] = data
    old_client = subprocess.check_output([
        args.git, 'show', args.baseline + ':Assets/NokovMotionCapture/Nokov/Plugins/Managed/NokovSDKLib/Client.cs'
    ], cwd=REPO)
    resolved_baseline = subprocess.check_output([args.git, 'rev-parse', args.baseline], cwd=REPO, text=True).strip()
    report = {'scope': 'Android-symbol C# branches executed on Unity Mono with synthetic native frames; not an IL2CPP/device test.',
              'source_sha256': hashes, 'baseline': resolved_baseline,
              'baseline_client_sha256': hashlib.sha256(old_client).hexdigest(), 'variants': []}
    for name, client in [('current', snapshots['Client.cs']), ('baseline', old_client)]:
        folder = output / name
        folder.mkdir()
        for filename, data in snapshots.items():
            (folder / filename).write_bytes(client if filename == 'Client.cs' else data)
        core = unity / 'Managed/UnityEngine/UnityEngine.CoreModule.dll'
        shutil.copy2(core, folder / core.name)
        profile = unity / 'MonoBleedingEdge/lib/mono/unityjit-win32'
        executable = folder / 'AndroidLegacySmoke.exe'
        flags = ['-nostdlib+', '-target:exe', '-langversion:9.0',
                 '-define:UNITY_ANDROID,ENABLE_IL2CPP', '-out:"' + str(executable) + '"']
        refs = [profile / item for item in ['mscorlib.dll', 'System.dll', 'System.Core.dll']]
        refs += [profile / 'Facades/netstandard.dll', folder / 'CSNokovSDK.dll', core]
        flags += ['-reference:"' + str(ref) + '"' for ref in refs]
        flags += ['"' + str(folder / source) + '"' for source in ['Client.cs', 'NokovFrameReader.cs', 'AndroidLegacySmoke.cs']]
        response = folder / 'compile.rsp'
        response.write_text('\n'.join(flags), encoding='utf-8')
        compiler = [str(unity / 'NetCoreRuntime/dotnet.exe'), str(unity / 'DotNetSdkRoslyn/csc.dll'), '-noconfig', '@' + str(response)]
        compiled = subprocess.run(compiler, capture_output=True, text=True,
                                  encoding='utf-8-sig', errors='replace', timeout=120)
        (folder / 'compile.log').write_text(compiled.stdout + compiled.stderr, encoding='utf-8')
        variant = {'name': name, 'compile_exit': compiled.returncode}
        if compiled.returncode == 0:
            run = subprocess.run([str(unity / 'MonoBleedingEdge/bin/mono.exe'), str(executable)],
                                 cwd=folder, capture_output=True, text=True,
                                 encoding='utf-8-sig', errors='replace', timeout=30)
            (folder / 'run.log').write_text(run.stdout + run.stderr, encoding='utf-8')
            variant.update(run_exit=run.returncode, output=run.stdout.strip(), error=run.stderr.strip())
        report['variants'].append(variant)
    report['inputs_unchanged'] = all(hashlib.sha256(Path(path).read_bytes()).hexdigest() == digest
                                     for path, digest in hashes.items())
    report['success'] = report['inputs_unchanged'] and all(item.get('run_exit') == 0 for item in report['variants'])
    report['baseline_output_matches'] = report['success'] and report['variants'][0]['output'] == report['variants'][1]['output']
    (output / 'summary.json').write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding='utf-8')
    print(json.dumps({'output': str(output), **report}, ensure_ascii=False, indent=2))
    return 0 if report['success'] and report['baseline_output_matches'] else 1


if __name__ == '__main__':
    raise SystemExit(main())
