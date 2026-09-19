"""Compile fresh GameMain.Runtime sources against cached Unity references.

Does not launch Unity, write Library assemblies, invoke IL postprocessing, or
build a player. Compiler outputs and immutable input copies are kept outside the
project. Requires the project's existing Bee response files/references.
"""
from pathlib import Path
import argparse
import datetime
import hashlib
import json
import re
import subprocess

REPO = Path(__file__).resolve().parents[2]
RUNTIME = REPO / 'Assets/GameScripts/Runtime'
CHANGED = [
    'Assets/GameScripts/Runtime/OVR/Gaze/GazeDataSaver.cs',
    'Assets/GameScripts/Runtime/OVR/Gaze/EyeGeometrySample.cs',
    'Assets/GameScripts/Runtime/OVR/Hand/HandRigidPoseCsvWriter.cs',
    'Assets/GameScripts/Runtime/Network/PerformanceMonitor/NetworkPerformanceMonitor.Recording.cs',
]
HELPER = 'Assets/GameScripts/Runtime/Recording/CsvFormatting.cs'


def sha(data):
    return hashlib.sha256(data).hexdigest()


def equivalent_errors(current, baseline):
    """Ignore the isolated snapshot prefixes and compiler diagnostic ordering."""
    def normalize(items):
        return sorted(re.sub(r'^.*[\\/]Assets[\\/]', 'Assets/', item)
                      .replace('\\', '/') for item in items)
    return normalize(current) == normalize(baseline)


def sources():
    """Use current assembly ownership, not Bee's potentially stale source list."""
    result = []
    for source in sorted(RUNTIME.rglob('*.cs')):
        parent = source.parent
        separate = False
        while parent != RUNTIME:
            if list(parent.glob('*.asmdef')) or list(parent.glob('*.asmref')):
                separate = True
                break
            parent = parent.parent
        if not separate:
            result.append(source.relative_to(REPO).as_posix())
    if HELPER not in result:
        raise RuntimeError('New CSV helper was not found in current assembly sources')
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--unity-data', default='D:/Program Files/unity/2022.3.62f3/Editor/Data')
    parser.add_argument('--git', default='C:/Users/zhouc/.cache/codex-runtimes/codex-primary-runtime/dependencies/native/git/cmd/git.exe')
    parser.add_argument('--baseline', default='f8fd26dd73e0a429c3966607bab8ebbbda9972d6')
    parser.add_argument('--output', default='D:/vrcontent/MOSAIC-VR/ValidationRuns/csv-gc-optimization-20260919/compile')
    parser.add_argument('--config', action='append', choices=[
        'desktop-editor-manager', 'desktop-player-manager-managed-only',
        'android-player-managed-only'], help='Limit this run to selected configurations')
    args = parser.parse_args()
    output = Path(args.output).resolve() / datetime.datetime.now().strftime('%Y%m%d-%H%M%S')
    output.mkdir(parents=True)
    unity = Path(args.unity_data)
    command_prefix = [str(unity / 'NetCoreRuntime/dotnet.exe'), str(unity / 'DotNetSdkRoslyn/csc.dll')]
    current_sources = sources()
    snapshot = output / 'current-sources'
    original_hashes = {}
    for relative in current_sources:
        data = (REPO / relative).read_bytes()
        target = snapshot / relative
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(data)
        original_hashes[relative] = sha(data)
    configs = [
        ('desktop-editor-manager', '1900b0aE.dag', ['UNITY_EDITOR', 'UNITY_STANDALONE_WIN', 'MANAGER_SERVER']),
        ('desktop-player-manager-managed-only', '1900b0aP.dag', ['UNITY_STANDALONE_WIN', 'MANAGER_SERVER']),
        ('android-player-managed-only', '1300b0aP.dag', ['UNITY_ANDROID']),
    ]
    if args.config:
        configs = [config for config in configs if config[0] in args.config]
    report = {
        'project': str(REPO), 'baseline_for_failure_comparison': args.baseline,
        'fresh_source_count': len(current_sources), 'source_hashes': original_hashes,
        'new_csv_helper_included': HELPER in current_sources,
        'compiler': command_prefix, 'configs': [],
        'scope': 'C# compilation only, cached real Unity references and defines, fresh assembly source list. No Unity launch, Library output, weaving, IL2CPP, APK/player build or device execution.'
    }

    def compile_one(name, cached, mode, source_root, source_paths):
        folder = output / name / mode
        folder.mkdir(parents=True)
        lines = cached.read_text(encoding='utf-8-sig').splitlines()
        flags = []
        for line in lines:
            if line.lstrip().startswith('"') and line.rstrip().endswith('.cs"'):
                continue
            if line.startswith(('-out:', '-refout:', '/out:', '/refout:', '/pdb:', '-pdb:')):
                continue
            flags.append(line)
        flags += [
            '-out:"' + (folder / 'GameMain.Runtime.dll').as_posix() + '"',
            '-refout:"' + (folder / 'GameMain.Runtime.ref.dll').as_posix() + '"',
        ]
        flags += ['"' + (source_root / relative).as_posix() + '"' for relative in source_paths]
        rsp = folder / 'compile.rsp'
        rsp.write_text('\n'.join(flags) + '\n', encoding='utf-8')
        command = command_prefix + ['@' + str(rsp)]
        run = subprocess.run(command, cwd=REPO, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=180)
        log = run.stdout.decode('utf-8-sig', errors='replace')
        (folder / 'compile.log').write_text(log, encoding='utf-8')
        errors = [line for line in log.splitlines() if re.search(r'\berror [A-Z]+\d+:', line)]
        return {
            'exit_code': run.returncode, 'success': run.returncode == 0,
            'source_count': len(source_paths), 'response_file': str(rsp),
            'log': str(folder / 'compile.log'), 'error_count': len(errors),
            'errors': errors, 'warning_count': len(re.findall(r'\bwarning [A-Z]+\d+:', log)),
            'output_dll': str(folder / 'GameMain.Runtime.dll') if run.returncode == 0 else None,
        }

    for name, dag, required in configs:
        cached = REPO / 'Library/Bee/artifacts' / dag / 'GameMain.Runtime.rsp'
        flags = cached.read_text(encoding='utf-8-sig').splitlines()
        definitions = [line.split(':', 1)[1] for line in flags if line.startswith('-define:')]
        if any(define not in definitions for define in required):
            raise RuntimeError('Missing required configuration defines: ' + name)
        references = []
        for line in flags:
            if line.startswith('-r:'):
                path = Path(line[3:].strip('"'))
                if not path.is_absolute():
                    path = REPO / path
                if not path.exists():
                    raise FileNotFoundError(path)
                references.append({'path': str(path), 'sha256': sha(path.read_bytes())})
        entry = {'name': name, 'cached_response_file': str(cached), 'cached_response_sha256': sha(cached.read_bytes()), 'defines': definitions, 'references': references}
        entry['current'] = compile_one(name, cached, 'current', snapshot, current_sources)
        if not entry['current']['success']:
            baseline_root = output / 'baseline-sources'
            baseline_paths = [relative for relative in current_sources if relative != HELPER]
            for relative in baseline_paths:
                data = (snapshot / relative).read_bytes()
                if relative in CHANGED:
                    data = subprocess.check_output([args.git, '-C', str(REPO), 'show', args.baseline + ':' + relative])
                target = baseline_root / relative
                target.parent.mkdir(parents=True, exist_ok=True)
                target.write_bytes(data)
            entry['baseline_affected_sources_only'] = compile_one(name, cached, 'baseline', baseline_root, baseline_paths)
            entry['current_errors_match_affected_source_baseline'] = equivalent_errors(
                entry['current']['errors'], entry['baseline_affected_sources_only']['errors'])
        report['configs'].append(entry)
        print(name + ': ' + ('PASS' if entry['current']['success'] else 'FAIL') + ', errors=' + str(entry['current']['error_count']), flush=True)
    report['source_integrity_after'] = {
        relative: sha((REPO / relative).read_bytes()) == digest for relative, digest in original_hashes.items()
    }
    report['all_current_compiles_passed'] = all(entry['current']['success'] for entry in report['configs'])
    report['all_sources_unchanged_during_compile'] = all(report['source_integrity_after'].values())
    report_path = output / 'compile-results.json'
    report_path.write_text(json.dumps(report, indent=2, ensure_ascii=False), encoding='utf-8')
    print('Results: ' + str(report_path), flush=True)


if __name__ == '__main__':
    main()
