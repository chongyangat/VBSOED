"""Import reviewed display meshes without changing existing collision assets.

plan writes the shared manifest; apply writes only new meshes/metas and the
listed MeshFilter fields; verify checks every resulting byte and runtime SKU.
Requires Git, Python 3.9+, and the existing read_geometry.py inventory reader.
"""
from pathlib import Path
import argparse
import hashlib
import importlib.util
import json
import re
import subprocess
import sys
import uuid

sys.dont_write_bytecode = True
ROOT = Path(__file__).resolve().parents[2]
MANIFEST = Path(__file__).with_name("manifest.json")
SOURCE = "410c0d8dce7c5f7647d81c5c8f3ee429aa63d189"
BASELINE = "37d796794b974adeaa9aa7f478ab7cd0b4fe802d"
PRODUCTS = "Assets/AssetRaw/Actor/Products/"
DESTINATION = PRODUCTS + "VisualMeshes_410c0d8d"
REF_PATTERN = r"\{fileID: (-?\d+), guid: ([0-9a-f]{32}), type: (\d+)\}"


def git(*args):
    return subprocess.check_output(["git", "-C", str(ROOT), *args])


def blob(commit, path):
    return git("show", commit + ":" + path)


def sha(data):
    return hashlib.sha256(data).hexdigest()


def guid_for(path):
    return uuid.uuid5(uuid.NAMESPACE_URL, "mosaic-vr/display-mesh/" + SOURCE + "/" + path).hex


def asset_guid(data):
    return re.search(rb"^guid: ([0-9a-f]{32})\r?$", data, re.M)[1].decode()


def reference(text):
    match = re.fullmatch(REF_PATTERN, text)
    assert match, text
    return dict(file_id=int(match[1]), guid=match[2], type=int(match[3]))


def ref_text(ref):
    return "{fileID: %s, guid: %s, type: %s}" % (ref["file_id"], ref["guid"], ref["type"])


def filters(data):
    text = data.decode("utf-8-sig")
    result = []
    for block in re.split(r"(?=^--- !u!)", text, flags=re.M):
        header = re.match(r"--- !u!33 &(-?\d+)\r?\nMeshFilter:", block)
        if header:
            mesh = re.search(r"^  m_Mesh: (" + REF_PATTERN + r")\r?$", block, re.M)
            assert mesh, "MeshFilter has no mesh"
            result.append((int(header[1]), reference(mesh[1])))
    return result


def replace_filter(data, component_id, previous, replacement):
    # Only the component's m_Mesh value is replaced; all other bytes survive.
    text = data.decode("utf-8")
    pattern = (r"(^--- !u!33 &" + str(component_id) + r"\r?\nMeshFilter:"
               r"(?:(?!^--- !u!).)*?^  m_Mesh: )" + re.escape(ref_text(previous)))
    result, count = re.subn(pattern, lambda match: match[1] + ref_text(replacement),
                            text, flags=re.M | re.S)
    assert count == 1, (component_id, count)
    return result.encode("utf-8")


def inventory():
    spec = importlib.util.spec_from_file_location(
        "product_geometry_reader", ROOT / "Tools/FixedProductLayoutSmoke/read_geometry.py")
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module.inventory()


def mesh_meta(mesh):
    source = blob(SOURCE, mesh["source_path"] + ".meta")
    return re.sub(rb"(?m)^guid: [0-9a-f]{32}", b"guid: " + mesh["new_guid"].encode(), source)


def folder_meta():
    return ("fileFormatVersion: 2\n"
            "guid: " + guid_for(DESTINATION + "/") + "\n"
            "folderAsset: yes\nDefaultImporter:\n  externalObjects: {}\n"
            "  userData: \n  assetBundleName: \n  assetBundleVariant: \n").encode()


def plan():
    changed = git("-c", "core.quotepath=false", "diff", "--name-only", "--diff-filter=M",
                  BASELINE, SOURCE, "--", PRODUCTS).decode().splitlines()
    paths = sorted(path for path in changed if path.endswith(".asset"))
    assert len(paths) == 65
    assert len({Path(path).name.casefold() for path in paths}) == 65
    mesh_list = []
    for path in paths:
        remote = blob(SOURCE, path)
        assert remote.startswith(b"%YAML") and b"--- !u!43 &4300000" in remote
        mesh = dict(source_path=path,
                    source_blob=git("rev-parse", SOURCE + ":" + path).decode().strip(),
                    source_sha256=sha(remote),
                    source_guid=asset_guid(blob(SOURCE, path + ".meta")),
                    source_file_id=4300000,
                    new_path=DESTINATION + "/" + Path(path).name,
                    new_guid=guid_for(path), new_file_id=4300000,
                    baseline_mesh_sha256=sha((ROOT / path).read_bytes()),
                    baseline_meta_sha256=sha((ROOT / (path + ".meta")).read_bytes()))
        mesh["new_meta_sha256"] = sha(mesh_meta(mesh))
        mesh_list.append(mesh)
    by_source = {mesh["source_guid"]: mesh for mesh in mesh_list}
    products = inventory()
    assert len(products) == 206
    prefab_rows = []
    for path in sorted({product["prefab"] for product in products}):
        current = (ROOT / path).read_bytes()
        assert current.replace(b"\r\n", b"\n") == blob(BASELINE, path).replace(b"\r\n", b"\n"), \
            "Unreviewed prefab edit: " + path
        old_filters, remote_filters = filters(current), filters(blob(SOURCE, path))
        assert len(old_filters) == len(remote_filters) == 1, path
        component, previous = old_filters[0]
        source_component, source_ref = remote_filters[0]
        assert component == source_component
        mesh = by_source[source_ref["guid"]]
        new_ref = dict(file_id=4300000, guid=mesh["new_guid"], type=2)
        after = replace_filter(current, component, previous, new_ref)
        prefab_rows.append(dict(
            path=path, prefab_guid=asset_guid((ROOT / (path + ".meta")).read_bytes()),
            component_file_id=component,
            product_ids=sorted(product["id"] for product in products if product["prefab"] == path),
            previous_ref=previous, source_ref=source_ref, new_ref=new_ref,
            source_mesh_path=mesh["source_path"], new_mesh_path=mesh["new_path"],
            before_sha256=sha(current), after_sha256=sha(after),
            meta_sha256=sha((ROOT / (path + ".meta")).read_bytes())))
    assert len(prefab_rows) == 65
    assert {row["source_mesh_path"] for row in prefab_rows} == set(paths)
    prefab_guids = {row["prefab_guid"] for row in prefab_rows}
    scene_refs = []
    for scene in (ROOT / "Assets/AssetRaw/Scenes").rglob("*.unity"):
        text = scene.read_text(encoding="utf-8-sig")
        for block in re.split(r"(?=^--- !u!)", text, flags=re.M):
            if not block.startswith("--- !u!1001 "):
                continue
            source = re.search(r"m_SourcePrefab: \{fileID: \d+, guid: (\w+)", block)
            if source and source[1] in prefab_guids:
                mesh_override = bool(re.search(r"propertyPath: m_Mesh(?:\r?\n|$)", block))
                scene_refs.append(dict(scene=scene.relative_to(ROOT).as_posix(),
                                       prefab_guid=source[1], mesh_override=mesh_override))
                assert not mesh_override, "Product scene overrides mesh: " + str(scene)
    entries = [dict(
        prefab_path=row["path"], prefab_guid=row["prefab_guid"],
        mesh_filter_file_id=row["component_file_id"], mesh_path=row["new_mesh_path"],
        new_guid=row["new_ref"]["guid"], new_file_id=row["new_ref"]["file_id"],
        old_guid=row["previous_ref"]["guid"], old_file_id=row["previous_ref"]["file_id"],
        old_ref_type=row["previous_ref"]["type"],
        source_mesh_path=row["source_mesh_path"], source_guid=row["source_ref"]["guid"],
        source_file_id=row["source_ref"]["file_id"], product_ids=row["product_ids"])
        for row in prefab_rows]
    report = dict(schema_version=1, source_commit=SOURCE, baseline_commit=BASELINE,
                  visual_directory=DESTINATION, folder_guid=guid_for(DESTINATION + "/"),
                  folder_meta_sha256=sha(folder_meta()),
                  runtime_inventory_path="Assets/AssetRaw/Configs/bytes/tbproductslist.bytes",
                  runtime_inventory_sha256=sha((ROOT / "Assets/AssetRaw/Configs/bytes/tbproductslist.bytes").read_bytes()),
                  runtime_product_count=206, runtime_prefab_count=65,
                  scene_product_instances=scene_refs, meshes=mesh_list,
                  prefabs=prefab_rows, entries=entries)
    encoded = (json.dumps(report, ensure_ascii=False, indent=2) + "\n").encode("utf-8")
    if MANIFEST.exists():
        assert MANIFEST.read_bytes() == encoded, "Existing import manifest differs"
    else:
        MANIFEST.write_bytes(encoded)
    print("Planned 65 independent visual meshes for 65 prefabs / 206 runtime products.")


def load_manifest():
    result = json.loads(MANIFEST.read_text(encoding="utf-8"))
    assert result["source_commit"] == SOURCE and result["baseline_commit"] == BASELINE
    assert result["visual_directory"] == DESTINATION
    return result


def verify_originals(manifest):
    for mesh in manifest["meshes"]:
        assert sha((ROOT / mesh["source_path"]).read_bytes()) == mesh["baseline_mesh_sha256"]
        assert sha((ROOT / (mesh["source_path"] + ".meta")).read_bytes()) == mesh["baseline_meta_sha256"]
    for row in manifest["prefabs"]:
        assert sha((ROOT / (row["path"] + ".meta")).read_bytes()) == row["meta_sha256"]
    assert sha((ROOT / manifest["runtime_inventory_path"]).read_bytes()) == manifest["runtime_inventory_sha256"]


def apply(manifest):
    verify_originals(manifest)
    writes = {}
    writes[DESTINATION + ".meta"] = folder_meta()
    for mesh in manifest["meshes"]:
        data = blob(SOURCE, mesh["source_path"])
        assert sha(data) == mesh["source_sha256"]
        writes[mesh["new_path"]] = data
        writes[mesh["new_path"] + ".meta"] = mesh_meta(mesh)
    # Preflight every path before any asset or prefab is written.
    for path, content in writes.items():
        if (ROOT / path).exists():
            assert (ROOT / path).read_bytes() == content, "Destination already differs: " + path
    for row in manifest["prefabs"]:
        current = (ROOT / row["path"]).read_bytes()
        assert sha(current) in (row["before_sha256"], row["after_sha256"]), row["path"]
        original = (current if sha(current) == row["before_sha256"] else
                    replace_filter(current, row["component_file_id"], row["new_ref"], row["previous_ref"]))
        after = replace_filter(original, row["component_file_id"], row["previous_ref"], row["new_ref"])
        assert sha(after) == row["after_sha256"]
        writes[row["path"]] = after
    existing_guids = {}
    new_guids = {mesh["new_guid"] for mesh in manifest["meshes"]} | {manifest["folder_guid"]}
    for path in (ROOT / "Assets").rglob("*.meta"):
        match = re.search(rb"(?m)^guid: ([0-9a-f]{32})", path.read_bytes())
        if match and match[1].decode() in new_guids:
            relative = path.relative_to(ROOT).as_posix()
            assert relative in writes, "GUID already in unrelated asset: " + relative
            existing_guids.setdefault(match[1].decode(), []).append(relative)
    assert all(len(paths) == 1 for paths in existing_guids.values())
    for relative, data in writes.items():
        path = ROOT / relative
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(data)
    verify(manifest)


def verify(manifest):
    verify_originals(manifest)
    assert sha((ROOT / (DESTINATION + ".meta")).read_bytes()) == manifest["folder_meta_sha256"]
    for mesh in manifest["meshes"]:
        assert sha((ROOT / mesh["new_path"]).read_bytes()) == mesh["source_sha256"]
        assert sha((ROOT / (mesh["new_path"] + ".meta")).read_bytes()) == mesh["new_meta_sha256"]
    for row in manifest["prefabs"]:
        current = (ROOT / row["path"]).read_bytes()
        assert sha(current) == row["after_sha256"], row["path"]
        restored = replace_filter(current, row["component_file_id"], row["new_ref"], row["previous_ref"])
        assert sha(restored) == row["before_sha256"], "Non-render prefab edit: " + row["path"]
    actual = {(product["id"], product["prefab"]) for product in inventory()}
    covered = {(product_id, row["path"]) for row in manifest["prefabs"] for product_id in row["product_ids"]}
    assert actual == covered and len(actual) == 206
    print("Verified 65 source-identical visual meshes, 65 MeshFilter-only edits, 206 products; original meshes/metas and all other prefab bytes preserved.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("operation", choices=("plan", "apply", "verify"))
    command = parser.parse_args().operation
    if command == "plan":
        plan()
    else:
        {"apply": apply, "verify": verify}[command](load_manifest())
