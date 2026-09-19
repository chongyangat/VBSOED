"""Run real SDK/reader differential tests in an isolated Unity Mono project.

Only files under --output are written. The application project is read-only.
No native SDK client is instantiated; no running Unity process is stopped.
"""
from pathlib import Path
import argparse, datetime, hashlib, json, os, shutil, subprocess, sys

HERE=Path(__file__).resolve().parent
REPO=HERE.parent.parent
def sha(path):
    with path.open('rb') as f:return hashlib.file_digest(f,'sha256').hexdigest()
def main():
    parser=argparse.ArgumentParser()
    parser.add_argument('--unity',default='D:/Program Files/unity/2022.3.62f3/Editor/Unity.exe')
    parser.add_argument('--output',default='D:/vrcontent/MOSAIC-VR/ValidationRuns/mocap-gc-optimization-20260919')
    parser.add_argument('--timeout',type=int,default=300)
    args=parser.parse_args()
    out=Path(args.output).resolve()/('smoke-'+datetime.datetime.now().strftime('%Y%m%d-%H%M%S'))
    project=out/'AnalysisProject'
    sdkroot=REPO/'Assets/NokovMotionCapture/Nokov'
    source={
        'Assets/Editor/SmokeTests.cs':HERE/'SmokeTests.cs',
        'Assets/Editor/UnityEntryPoint.cs':HERE/'UnityEntryPoint.cs',
        'Assets/Editor/Client.cs':sdkroot/'Plugins/Managed/NokovSDKLib/Client.cs',
        'Assets/Editor/NokovFrameReader.cs':sdkroot/'Plugins/Managed/NokovSDKLib/NokovFrameReader.cs',
        'Assets/Plugins/CSNokovSDK.dll':sdkroot/'Plugins/x86_64/CSNokovSDK.dll',
    }
    missing=[str(p) for p in source.values() if not p.is_file()]
    if missing:raise SystemExit('Missing production inputs: '+repr(missing))
    out.mkdir(parents=True)
    manifest=[]
    for relative,original in source.items():
        target=project/relative;target.parent.mkdir(parents=True,exist_ok=True);shutil.copy2(original,target)
        manifest.append({'original':str(original),'copy':str(target),'sha256':sha(original)})
    (project/'Packages').mkdir();(project/'Packages/manifest.json').write_text('{"dependencies":{}}',encoding='utf-8')
    (project/'ProjectSettings').mkdir();shutil.copy2(REPO/'ProjectSettings/ProjectVersion.txt',project/'ProjectSettings/ProjectVersion.txt')
    (out/'input-manifest.json').write_text(json.dumps(manifest,ensure_ascii=False,indent=2),encoding='utf-8')
    env=os.environ.copy();env['NOKOV_SMOKE_OUTPUT']=str(out)
    command=[args.unity,'-batchmode','-nographics','-projectPath',str(project),'-executeMethod','NokovSmokeUnityEntryPoint.Run','-logFile',str(out/'unity-smoke.log')]
    startup=None
    if os.name=='nt':
        startup=subprocess.STARTUPINFO();startup.dwFlags|=subprocess.STARTF_USESHOWWINDOW;startup.wShowWindow=subprocess.SW_HIDE
    print('NOKOV_SMOKE_OUTPUT='+str(out),flush=True)
    process=subprocess.Popen(command,env=env,startupinfo=startup,creationflags=subprocess.CREATE_NO_WINDOW if os.name=='nt' else 0)
    (out/'helper-pid.txt').write_text(str(process.pid),encoding='ascii')
    try:status=process.wait(timeout=args.timeout)
    except subprocess.TimeoutExpired:
        # Only the helper created by this invocation is terminated.
        process.kill();process.wait();raise
    unchanged=[sha(Path(x['original']))==x['sha256'] for x in manifest]
    result={'output':str(out),'helper_exit_code':status,'input_files_unchanged':all(unchanged),'command':command}
    (out/'execution.json').write_text(json.dumps(result,ensure_ascii=False,indent=2),encoding='utf-8')
    print(json.dumps(result,ensure_ascii=False,indent=2))
    return status
if __name__=='__main__':raise SystemExit(main())
