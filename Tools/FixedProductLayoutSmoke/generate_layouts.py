"""Offline authoring and validation of the committed supermarket condition library.

Run --write after intentionally reviewing configuration changes; the default checks
that committed snapshots exactly match this recipe. No runtime random generation.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import math
from pathlib import Path
import struct

ROOT = Path(__file__).resolve().parents[2]
CONFIG = ROOT / "Assets/AssetRaw/Configs/bytes"
OUTPUT = ROOT / "Assets/Resources/ProductLayouts"


class Reader:
    def __init__(self, path):
        self.data = path.read_bytes()
        self.offset = 0

    def integer(self):
        h = self.data[self.offset]
        self.offset += 1
        if h < 0x80:
            return h
        size, mask = (1, 0x3f) if h < 0xc0 else ((2, 0x1f) if h < 0xe0 else ((3, 0xf) if h < 0xf0 else (4, 0)))
        result = h & mask
        for _ in range(size):
            result = (result << 8) | self.data[self.offset]
            self.offset += 1
        return result if result < 2**31 else result - 2**32

    def number(self):
        value = struct.unpack_from("<f", self.data, self.offset)[0]
        self.offset += 4
        return value

    def vector(self):
        return dict(zip("xyz", [self.number() for _ in range(3)]))

    def string(self):
        size = self.integer()
        value = self.data[self.offset:self.offset + size].decode("utf-8")
        self.offset += size
        return value

    def finish(self):
        assert self.offset == len(self.data), (self.offset, len(self.data))


def inventory():
    reader = Reader(CONFIG / "tbproductslist.bytes")
    products = []
    for _ in range(reader.integer()):
        products.append(dict(productId=reader.integer(), groupId=reader.integer(),
            productName=reader.string(), prefabPath=reader.string(),
            position=reader.vector(), rotation=reader.vector(), price=reader.number()))
    reader.finish()
    return products


def config_signature(products):
    parts = []
    for item in sorted(products, key=lambda x: x["productId"]):
        values = [item["productId"], item["productName"], item["prefabPath"]]
        values += [f"{item['position'][axis]:.6f}" for axis in "xyz"]
        values += [f"{item['rotation'][axis]:.6f}" for axis in "xyz"]
        parts.append("|".join(map(str, values)))
    return hashlib.sha256("\n".join(parts).encode()).hexdigest()


def cells(products):
    result = {}
    for item in products:
        column = sum(item["position"]["x"] >= b for b in [-.7, 0, .7])
        row = sum(item["position"]["y"] >= b for b in [.3, .7, 1., 1.4])
        result.setdefault((column, row), []).append(item)
    return result


def stack_groups(items):
    groups = []
    for item in sorted(items, key=lambda p: p["productId"]):
        group = next((g for g in groups if abs(item["position"]["x"] - g[0]["position"]["x"]) <= .01
                      and abs(item["position"]["z"] - g[0]["position"]["z"]) <= .01), None)
        if group is None:
            group = []
            groups.append(group)
        group.append(item)
    return [sorted(group, key=lambda p: (p["position"]["y"], p["productId"])) for group in groups]


def average(group):
    return {axis: sum(x["position"][axis] for x in group) / len(group) for axis in "xyz"}


def layout(products, difficulty, ordinal):
    """Build one deterministic condition from the authored stack-safe recipe.

    A condition only exchanges cells in the same row whose stack signatures match;
    each stack remains an atomic unit. S uses short rotations, M larger rotations,
    and H combines the largest cell permutation with an in-cell stack permutation.
    These are structural pilot levels, not a claim of psychometric validation.
    """
    grid = cells(products)
    keys = sorted(grid)
    groups = {key: stack_groups(grid[key]) for key in keys}
    by_class = {}
    for key in keys:
        signature = (key[1], tuple(sorted(len(g) for g in groups[key])))
        by_class.setdefault(signature, []).append(key)
    if difficulty == "S":
        # S1 is the authored baseline. S2 exchanges compatible cells; S3 also
        # changes the order of the (atomic) groups inside those cells.
        shift = 0 if ordinal == 1 else 1
        internal = 0 if ordinal < 3 else 1
    elif difficulty == "M":
        shift = 1
        internal = 2 * ordinal
    else:
        shift = 1
        internal = 2 * ordinal + 5
    destination = {}
    for class_keys in by_class.values():
        for i, source in enumerate(class_keys):
            destination[source] = class_keys[(i + shift) % len(class_keys)]
    placements = []
    for source in keys:
        target = destination[source]
        source_groups = groups[source]
        target_groups = groups[target]
        # Both groups have the same sorted size signature by construction.
        for index, source_group in enumerate(source_groups):
            target_group = target_groups[(index + internal) % len(target_groups)]
            source_anchor, target_anchor = average(source_group), average(target_group)
            for item in source_group:
                position = {axis: item["position"][axis] + target_anchor[axis] - source_anchor[axis]
                            for axis in "xyz"}
                placements.append({
                    "productId": item["productId"],
                    "productName": item["productName"],
                    "position": position,
                    "rotation": dict(item["rotation"]),
                    "sourceCell": f"{source[0]}-{source[1]}",
                    "targetCell": f"{target[0]}-{target[1]}",
                    "stackGroup": index,
                })
    return sorted(placements, key=lambda x: x["productId"])


def write_assets(products):
    OUTPUT.mkdir(parents=True, exist_ok=True)
    baseline = config_signature(products)
    for difficulty in "SMH":
        for ordinal in range(1, 4):
            placements = layout(products, difficulty, ordinal)
            canonical = "\n".join(
                f"{p['productId']}|{p['position']['x']:.6f}|{p['position']['y']:.6f}|{p['position']['z']:.6f}|"
                f"{p['rotation']['x']:.6f}|{p['rotation']['y']:.6f}|{p['rotation']['z']:.6f}"
                for p in placements)
            asset_id = f"{difficulty}{ordinal}"
            document = {
                "schemaVersion": 1,
                "layoutVersion": 1,
                "layoutId": asset_id,
                "difficulty": difficulty,
                "layoutNumber": ordinal,
                "sceneId": 10001,
                "scenePath": "Assets/AssetRaw/Scenes/Supermarket/SupermarketForZBLib2.unity",
                "taskSetId": 10102,
                "baselineSignature": baseline,
                "layoutHash": hashlib.sha256(canonical.encode()).hexdigest(),
                "placements": placements,
            }
            (OUTPUT / f"{asset_id}.json").write_text(json.dumps(document, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


def validate_assets(products):
    baseline = config_signature(products)
    expected = {x["productId"]: x for x in products}
    for path in sorted(OUTPUT.glob("[SMH][123].json")):
        doc = json.loads(path.read_text(encoding="utf-8"))
        assert doc["baselineSignature"] == baseline, path
        seen = {p["productId"]: p for p in doc["placements"]}
        assert set(seen) == set(expected), (path, len(seen), len(expected))
        assert len(seen) == len(doc["placements"])
        for product_id, placement in seen.items():
            assert all(math.isfinite(placement["position"][axis]) for axis in "xyz")
            assert all(math.isfinite(placement["rotation"][axis]) for axis in "xyz")
            for axis in "xyz":
                assert abs(placement["rotation"][axis] - expected[product_id]["rotation"][axis]) < 1e-5
        print(path.name, len(seen), doc["layoutHash"])


def scenes():
    reader = Reader(CONFIG / "tbscenes.bytes")
    result = []
    for _ in range(reader.integer()):
        scene_id = reader.integer()
        entries = [(reader.string(), reader.integer()) for _ in range(reader.integer())]
        result.append((scene_id, entries, reader.integer()))
    reader.finish()
    return result


def task_sets():
    reader = Reader(CONFIG / "tbsupermakettasks.bytes")
    tasks = []
    for _ in range(reader.integer()):
        task_id, group_id = reader.integer(), reader.integer()
        ids = [reader.integer() for _ in range(reader.integer())]
        tasks.append(dict(taskId=task_id, groupId=group_id, productIds=ids,
                          imagePath=reader.string(), requiredCount=reader.integer()))
    reader.finish()
    return tasks


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--write", action="store_true", help="write the nine reviewed JSON snapshots")
    args = parser.parse_args()
    products = inventory()
    if args.write:
        write_assets(products)
    validate_assets(products)
