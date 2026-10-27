"""Audit the serialized visual-simulation contract in the final Unity 2022.3 APK.

Requires UnityPy (pass --unitypy-path when installed in a local verification folder).
This verifies build content, not native XR rendering or headset performance.
"""
import argparse
import hashlib
import json
from pathlib import Path
import struct
import sys
import zipfile


def read_asset(archive, name):
    if name in archive.namelist():
        return archive.read(name)
    prefix = name + ".split"
    chunks = sorted((item for item in archive.namelist() if item.startswith(prefix)),
                    key=lambda item: int(item[len(prefix):]))
    if not chunks:
        raise ValueError("Missing serialized file: " + name)
    if [int(item[len(prefix):]) for item in chunks] != list(range(len(chunks))):
        raise ValueError("Noncontiguous serialized file chunks: " + name)
    return b"".join(archive.read(item) for item in chunks)


def behaviour(obj, objects):
    # Type trees are stripped in this project's player. Unity 2022.3's serialized
    # MonoBehaviour base is GameObject PPtr, enabled+pads, script PPtr, name.
    raw = obj.get_raw_data()
    script_file, script_id = struct.unpack_from("<iq", raw, 16)
    if script_file != 0 or script_id not in objects:
        return None
    script = objects[script_id]
    if script.type.name != "MonoScript":
        raise ValueError("Invalid MonoBehaviour script reference")
    script_info = script.read_typetree()
    length = struct.unpack_from("<I", raw, 28)[0]
    if length > len(raw) - 32:
        raise ValueError("Invalid MonoBehaviour name length")
    return {"path_id": obj.path_id, "name": raw[32:32 + length].decode("utf-8"),
            "class": script_info["m_ClassName"], "namespace": script_info["m_Namespace"],
            "assembly": script_info["m_AssemblyName"], "raw": raw,
            "body": (32 + length + 3) & ~3}


def inspect_apk(apk):
    import UnityPy
    with zipfile.ZipFile(apk) as archive:
        assets = UnityPy.load(read_asset(archive, "assets/bin/Data/globalgamemanagers.assets"))
        versions = sorted({str(item.unity_version) for item in assets.files.values()})
        if not versions or any(not version.startswith("2022.3.") for version in versions):
            raise ValueError("Binary field layout has only been audited for Unity 2022.3: " + str(versions))
        objects = {obj.path_id: obj for obj in assets.objects}
        behaviours = [behaviour(obj, objects) for obj in objects.values() if obj.type.name == "MonoBehaviour"]
        behaviours = [item for item in behaviours if item is not None]
        settings = [item for item in behaviours if item["class"] == "OpenXRSettings"
                    and item["namespace"] == "UnityEngine.XR.OpenXR" and item["name"] == "Android"]
        if len(settings) != 1:
            raise ValueError("Expected exactly one serialized Android OpenXRSettings")
        settings = settings[0]
        count = struct.unpack_from("<i", settings["raw"], settings["body"])[0]
        if not 0 <= count < 1000:
            raise ValueError("Invalid OpenXR feature count")
        mode_offset = settings["body"] + 4 + count * 12
        mode = struct.unpack_from("<i", settings["raw"], mode_offset)[0]
        if mode not in (0, 1):
            raise ValueError("Unknown OpenXR render mode: " + str(mode))
        features = [item for item in behaviours if item["class"] == "VisionSimulationRendererFeature"
                    and item["namespace"] == "GameMain"]
        feature_info = [{"path_id": item["path_id"], "name": item["name"],
                         "active": bool(struct.unpack_from("<i", item["raw"], item["body"])[0])}
                        for item in features]
        active_ids = {item["path_id"] for item in feature_info if item["active"]}
        renderer_info = []
        for item in behaviours:
            if item["class"] != "UniversalRendererData":
                continue
            # ScriptableRendererData: two DebugShaders PPtrs, then feature PPtr list.
            offset = item["body"] + 24
            count = struct.unpack_from("<i", item["raw"], offset)[0]
            if not 0 <= count < 1000:
                raise ValueError("Invalid renderer feature count")
            refs = [struct.unpack_from("<iq", item["raw"], offset + 4 + index * 12) for index in range(count)]
            renderer_info.append({"path_id": item["path_id"], "name": item["name"],
                                  "active_vision_feature": any(file_id == 0 and path_id in active_ids for file_id, path_id in refs)})
        globals_env = UnityPy.load(read_asset(archive, "assets/bin/Data/globalgamemanagers"))
        resources = []
        for obj in globals_env.objects:
            if obj.type.name == "ResourceManager":
                resources.extend(name for name, _ in obj.read_typetree()["m_Container"]
                                 if name.lower() == "mosaicvisionsimulation")
        performant = [item for item in renderer_info if item["name"] == "Performant URP Renderer Config"]
        checks = {"android_openxr_multipass": mode == 0,
                  "active_vision_renderer_feature": bool(active_ids),
                  "performant_renderer_references_active_vision_feature": len(performant) == 1 and performant[0]["active_vision_feature"],
                  "vision_shader_resource_present": bool(resources)}
        return {"unity_versions": versions, "openxr_settings_path_id": settings["path_id"],
                "render_mode": mode, "render_mode_name": "MultiPass" if mode == 0 else "SinglePassInstanced",
                "render_mode_byte_offset": mode_offset, "vision_features": feature_info,
                "renderers": renderer_info, "shader_resources": resources, "checks": checks,
                "passed": all(checks.values())}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--apk", required=True, type=Path)
    parser.add_argument("--unitypy-path", type=Path)
    parser.add_argument("--output", type=Path)
    args = parser.parse_args()
    if args.unitypy_path:
        sys.path.insert(0, str(args.unitypy_path.resolve()))
    report = {"apk": str(args.apk.resolve()), "scope": "Serialized APK content only; no native XR/GPU validation."}
    try:
        with args.apk.open("rb") as source:
            digest = hashlib.sha256()
            for block in iter(lambda: source.read(4 * 1024 * 1024), b""):
                digest.update(block)
        report["apk_sha256"] = digest.hexdigest()
        report.update(inspect_apk(args.apk))
    except Exception as error:
        report.update({"passed": False, "error": str(error)})
    payload = json.dumps(report, ensure_ascii=False, indent=2)
    if args.output:
        args.output.parent.mkdir(parents=True, exist_ok=True)
        args.output.write_text(payload + "\n", encoding="utf-8")
    print(payload)
    return 0 if report["passed"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
