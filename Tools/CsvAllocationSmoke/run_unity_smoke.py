"""Run CSV compatibility/allocation tests in an isolated Unity Mono project.

Production inputs are copied, never edited. The baseline is read with git show
from --baseline, rather than reimplementing the former formatting rules.
"""
from pathlib import Path
import argparse, datetime, hashlib, json, os, re, shutil, subprocess

HERE = Path(__file__).resolve().parent
REPO = HERE.parent.parent

def sha(path):
    with path.open('rb') as f:
        return hashlib.file_digest(f, 'sha256').hexdigest()

def expose(text):
    # Visibility-only adaptation lets tests use strongly typed calls: reflection
    # boxing/delegate construction is never part of the allocation measurement.
    return re.sub(r'\bprivate\b', 'internal', text)

def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--unity', default='D:/Program Files/unity/2022.3.62f3/Editor/Unity.exe')
    parser.add_argument('--git', default='C:/Users/zhouc/.cache/codex-runtimes/codex-primary-runtime/dependencies/native/git/cmd/git.exe')
    parser.add_argument('--baseline', default='f8fd26dd73e0a429c3966607bab8ebbbda9972d6')
    parser.add_argument('--output', default='D:/vrcontent/MOSAIC-VR/ValidationRuns/csv-gc-optimization-20260919')
    parser.add_argument('--timeout', type=int, default=300)
    args = parser.parse_args()
    out = Path(args.output).resolve() / ('smoke-' + datetime.datetime.now().strftime('%Y%m%d-%H%M%S'))
    project = out / 'AnalysisProject'
    assets = project / 'Assets/Harness'
    assets.mkdir(parents=True)
    paths = [
        'Assets/GameScripts/Runtime/Recording/CsvFormatting.cs',
        'Assets/GameScripts/Runtime/OVR/Gaze/GazeDataSaver.cs',
        'Assets/GameScripts/Runtime/OVR/Gaze/EyeGeometrySample.cs',
        'Assets/GameScripts/Runtime/OVR/Hand/HandRigidPoseCsvWriter.cs',
        'Assets/GameScripts/Runtime/OVR/Hand/HandRigidPoseSample.cs',
        'Assets/GameScripts/Runtime/Network/PerformanceMonitor/NetworkPerformanceMonitor.Recording.cs',
        'Assets/GameScripts/Runtime/Network/PerformanceMonitor/NetworkPerformanceMonitor.Data.cs',
    ]
    # CsvLineBuffer may share CsvFormatting.cs or live in its own source.
    line_buffer = REPO / 'Assets/GameScripts/Runtime/Recording/CsvLineBuffer.cs'
    if line_buffer.exists(): paths.append(line_buffer.relative_to(REPO).as_posix())
    manifest = []
    def legacy(path):
        return subprocess.check_output([args.git, '-C', str(REPO), 'show', args.baseline + ':' + path]).decode('utf-8-sig')
    for relative in paths:
        source = REPO / relative
        target = assets / source.name
        target.write_text(expose(source.read_text(encoding='utf-8-sig')), encoding='utf-8')
        manifest.append({'original': str(source), 'sha256': sha(source), 'copy': str(target), 'copy_transform': 'private-to-internal visibility only'})
    baseline_manifest = []
    names = [('GazeDataSaver', paths[1]), ('HandRigidPoseCsvWriter', paths[3]),
             ('NetworkPerformanceMonitor', paths[5]), ('NetworkPerformanceMonitor', paths[6])]
    for name, relative in names:
        original = legacy(relative)
        content = expose(original).replace(name, 'Legacy' + name)
        if name == 'GazeDataSaver': content = content.replace('EyeGeometryCodec', 'LegacyEyeGeometryCodec')
        if name == 'HandRigidPoseCsvWriter': content = content.replace('HandRigidPoseRecordingResult', 'LegacyHandRigidPoseRecordingResult')
        target = assets / ('Legacy' + Path(relative).name)
        target.write_text(content, encoding='utf-8')
        baseline_manifest.append({'git_path': relative, 'baseline': args.baseline, 'original_sha256': hashlib.sha256(original.encode('utf-8')).hexdigest(), 'copy': str(target)})
    geometry = legacy(paths[2])
    baseline_manifest.append({'git_path': paths[2], 'baseline': args.baseline, 'original_sha256': hashlib.sha256(geometry.encode('utf-8')).hexdigest(), 'copy': str(assets / 'LegacyEyeGeometryCodec.cs')})
    start = geometry.index('    public static class EyeGeometryCodec')
    geometry = 'using System;\nusing System.Globalization;\nusing System.Runtime.InteropServices;\nusing System.Text;\nusing UnityEngine;\nnamespace GameLogic\n{\n' + geometry[start:]
    (assets / 'LegacyEyeGeometryCodec.cs').write_text(expose(geometry.replace('EyeGeometryCodec', 'LegacyEyeGeometryCodec')), encoding='utf-8')
    for name in ['SmokeTests.cs', 'HostAdapters.cs', 'UnityEntryPoint.cs']:
        source = HERE / name
        target = project / 'Assets/Editor/UnityEntryPoint.cs' if name == 'UnityEntryPoint.cs' else assets / name
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(source, target)
        manifest.append({'original': str(source), 'sha256': sha(source), 'copy': str(target), 'copy_transform': 'none'})
    (project / 'Packages').mkdir()
    (project / 'Packages/manifest.json').write_text('{"dependencies":{}}', encoding='utf-8')
    (project / 'ProjectSettings').mkdir()
    shutil.copy2(REPO / 'ProjectSettings/ProjectVersion.txt', project / 'ProjectSettings/ProjectVersion.txt')
    (out / 'input-manifest.json').write_text(json.dumps({'production': manifest, 'baseline': baseline_manifest}, ensure_ascii=False, indent=2), encoding='utf-8')
    env = os.environ.copy()
    env['CSV_SMOKE_OUTPUT'] = str(out)
    command = [args.unity, '-batchmode', '-nographics', '-projectPath', str(project), '-executeMethod', 'CsvSmokeUnityEntryPoint.Run', '-logFile', str(out / 'unity-smoke.log')]
    startup = None
    if os.name == 'nt':
        startup = subprocess.STARTUPINFO()
        startup.dwFlags |= subprocess.STARTF_USESHOWWINDOW
        startup.wShowWindow = subprocess.SW_HIDE
    print('CSV_SMOKE_OUTPUT=' + str(out), flush=True)
    process = subprocess.Popen(command, env=env, startupinfo=startup, creationflags=subprocess.CREATE_NO_WINDOW if os.name == 'nt' else 0)
    (out / 'helper-pid.txt').write_text(str(process.pid), encoding='ascii')
    try: status = process.wait(timeout=args.timeout)
    except subprocess.TimeoutExpired:
        # Terminate only the isolated helper created by this invocation.
        process.kill(); process.wait(); raise
    unchanged = [{'path': x['original'], 'unchanged': sha(Path(x['original'])) == x['sha256']} for x in manifest]
    result = {'output': str(out), 'helper_exit_code': status, 'input_files_unchanged': all(x['unchanged'] for x in unchanged), 'inputs': unchanged, 'command': command}
    (out / 'execution.json').write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding='utf-8')
    print(json.dumps(result, ensure_ascii=False, indent=2))
    return status

if __name__ == '__main__': raise SystemExit(main())
