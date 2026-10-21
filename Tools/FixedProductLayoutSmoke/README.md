# Fixed supermarket conditions, version 1

## Research materials added in catalog version 2

`FixedProductLayoutCatalog.Research.cs` adds **A1, A2, B1, B2, C1, C2** independently of the nine released S/M/H conditions. The public entry point is `TryBuildResearch(materialSet, round, configs, out snapshot, out error)`. Its snapshot uses `LayoutVersion=2`, `Difficulty="research"`, and a round number of 1 or 2. Version 1 placement algorithms, reviewed baseline/geometry signatures and golden hashes remain unchanged. A/B/C are counterbalanced material sets, not validated difficulty levels.

- Every research layout uses the same rule: permute the four complete cells within each shelf height and attempt at most two safe internal display-group exchanges per cell. Changing the row permutation changes positions without changing the support height. No cross-height move is allowed.
- Sixty-five explicit display groups cover all 206 product IDs. Each group preserves all same-SKU copies, including front/back rows, adjacent identical copies and any vertical stacks. Their relative positions, authored Y and rotation remain intact. The catalog only returns placements: each product remains independently pickable, using the original prefab and physics components.
- Between A1/A2, B1/B2 and C1/C2, **all five target SKUs change rack**, with their number of acceptable copies unchanged. Comparing actual SKU position sets, rather than only instance IDs, rules out a false shuffle that merely exchanges two identical cans.
- All six layouts share the original conservative cell-envelope, shelf-overhang and no-new-AABB-penetration checks. A rejected internal exchange is skipped. Accepted internal movement counts can differ (72 or 84 products in the current catalog); the code never forces equal counts by weakening safety.
- `expected-research-hashes.json` locks the six reviewed outputs. The Unity validator checks both the nine old and six new hashes using actual prefab geometry. The regression compiles the production catalog, verifies every pair of products and all 65 complete merchandising units, and tests culture/order determinism and invalid inputs.
- [`research-geometry-review.md`](research-geometry-review.md) records every target's rack, shelf, copy count, position centroid and spread, plus pair-level material summaries. These describe geometric constraints and remaining differences, **not proof of equal difficulty**. Target height and display shape are matched; rack/X distributions still differ and must be counterbalanced across visual conditions. Actual participant start distance and visibility need study-specific checks.

Normal regression:

```powershell
python read_geometry.py
dotnet run -c Release -- .
```

Only when intentionally authoring a new, separately versioned research catalog, review the output and regenerate its golden file/report with `--write-research-golden --write-research-review`. Do not use `--write-golden` for research changes: that option belongs to the released S/M/H catalog. Automatic production layout generation has no random seed, runtime RNG or per-frame work; all six fixed variants are reproducible from the reviewed baseline.

Verified in this change: the real-asset geometry extractor and production-catalog regression passed **350,997 assertions**, including the nine unchanged legacy hashes and all six research hashes. This is static geometry verification, not a Quest dynamic interaction or two-device acceptance test.

The source catalog is `Assets/GameScripts/HotFix/GameLogic/Server/Supermarket/FixedProductLayoutCatalog.cs`. It generates deterministic placements only on the PC when requested. It uses no frame loop, Unity physics operations, device rendering state, or runtime RNG. The existing server spawn path applies the same positions to PC and Quest.

## Condition definitions

| Condition | Cell movement | Within each cell |
| --- | --- | --- |
| S1–S3 | Keep every cell on its original rack and shelf | At most one accepted exchange of two stack groups |
| M1–M3 | Rotate all four racks by 1/2/3 columns; retain shelf height | At most two accepted exchanges |
| H1–H3 | Independently rotate each shelf row across four racks | At most five accepted exchanges |

These labels describe increasing rearrangement of the authored layout. They are pilot conditions; visual-search difficulty must be established by experiment. This first version does **not** exchange shelf heights. The original shelves have different vertical clearances, so cross-height movement needs a separately reviewed catalog.

Each number has fixed integer-ranked candidate swaps and a locked SHA-256 output in `expected-hashes.json`. Input dictionary ordering, current culture, repeated loads, and the previous active layout do not affect the result. All conditions are generated from the initial configuration, never from the current displaced products. There are 206 products and 20 cells.

Final X/Z translation explicitly uses double arithmetic and a single conversion to float. Validation found that an implicit three-term float sum differed by one ULP for one M3 coordinate between modern .NET and Unity Mono; the explicit arithmetic removes that difference without changing authored Y/rotation or any accepted swap. All nine outputs must match the same golden hashes in both runtimes. Dependency hashes use the same ASCII-escaped JSON canonicalization in Python and Unity, including Chinese mesh paths.

## Placement safety

- Products sharing the original X/Z position within 1 cm form one stack. The complete stack moves with one X/Z translation; every original Y and rotation is retained. Scale and all physical components remain on the original prefab.
- Whole-cell exchange uses the actual support-board centers from `SupermarketForZBLib2.unity`. The three rack spacings are approximately 0.709, 0.701, and 0.703 m, with small Z offsets. A rounded 0.7 m step would alter support at the edges.
- Candidate internal exchanges must remain within the original cell's collider envelope, must not increase any item's original overhang beyond a support board, and must not introduce additional pairwise solid-collider AABB intersection. Unsupported candidates are skipped; there is no unsafe fallback.
- Solid-collider bounds include the prefab's root scale and each product's original rotation. The frozen geometry contains 128 hashed dependencies: product prefabs, collision meshes, the shelf prefab, and the authored scene. Configuration changes fail closed. Geometry asset changes fail the authoring/Unity validation and require intentional re-review.
- These checks preserve known authored support and conservatively rule out new bounding-box penetration. They do not claim to replace a headset interaction test or a full dynamic physics simulation.

## Run real-data tests

From this directory:

```powershell
python read_geometry.py
dotnet run -c Release -- .
```

`read_geometry.py` parses the real Luban binary inventory, prefab MeshCollider/BoxCollider geometry, and transformed shelf support boards. It checks that the reviewed production geometry is unchanged, then writes an ignored input fixture. The .NET test compiles the **production C# catalog**, not a second layout implementation.

The tests check all nine unique golden layouts, exact product identity, cell bijection, unchanged Y/rotation, intact stack offsets, cell envelope/board support, every product pair's overlap, original restoration, culture/order determinism, invalid condition rejection, and changed/missing configuration rejection. Generated snapshots for inspection are written to ignored `output/placements.json`.

An intentional authoring update uses `python read_geometry.py --write-reviewed-geometry`, then `dotnet run -c Release -- . --write-golden`. Changing a released condition requires increasing `LayoutVersion` and documenting the new catalog; never silently regenerate an existing version.

## Unity validation and player compilation

In the Editor, `Tools > Codex > Validate Fixed Product Layouts` compares the frozen bounds to actual loaded Unity collider meshes and checks all nine golden hashes without entering Play Mode or changing the open scene.

For each target, start a separate Unity process with `-buildTarget Android` or `-buildTarget Win64` and run:

```text
-executeMethod Codex.Editor.CodexFixedProductLayoutValidation.ValidateAndCompileActiveTarget
```

This also calls native `PlayerBuildInterface.CompilePlayerScripts`, captures compile errors, and requires `GameLogic`, `GameMain.Runtime`, and `GameProto` in both the returned assembly set and the output directory. Results are in `Build/FixedLayouts/PlayerCompile-{target}/validation.txt`.

## Verified on 2026-10-19

- The real-data .NET test passed 207,214 assertions after the final explicit-double arithmetic change.
- Unity 2022.3.62f3 validated all 206 actual prefab collider bounds, all 128 geometry dependency hashes, the original restore and all nine golden conditions on both Android and Win64 build targets.
- Per-product exports confirmed that all nine conditions' 206 position/rotation vectors are bit-identical between modern .NET and Unity Mono, including the previously differing M3 coordinate. No hash tolerance was introduced.
- Native Android player script compilation passed with 119 assemblies and Unity exit code 0; log: `Build/FixedLayouts/unity-android-validation-6.log`.
- Native Win64 player script compilation passed with 118 assemblies and Unity exit code 0; log: `Build/FixedLayouts/unity-win64-validation.log`.
- These are asset validation and player-script compilation results. They do not constitute an APK build, Quest installation, live two-device network test or a headset interaction/visual acceptance test.

## Visual mesh import verified on 2026-10-20

The product visual import from `410c0d8d` uses separate mesh assets and changes only the 65 product prefabs' `MeshFilter.m_Mesh` references. The original collision meshes remain in place. Because dependency review hashes the entire prefab file, this intentional visual reference change updates `ReviewedGeometrySignature` to `3f27bc7c43f1396ccb1fa2176738fb777985e3b2b003ef28bb07d17aed5fa5b2`.

The complete parsed records of all 206 products (including original positions/rotations, collider bounds and scale), all 20 support boards, and all 14 multi-product stack groups are identical to the pre-import baseline. The dependency set still contains 128 files: only the 65 product prefab hashes changed; all 61 collision mesh hashes, the shelf prefab and the scene hash are unchanged.

`python read_geometry.py` passed without regenerating geometry rows. The production catalog's .NET regression passed all 207,214 assertions and all nine existing golden hashes. `LayoutVersion`, the baseline signature, geometry rows, shelf anchors/support rows, placement algorithm and golden file were retained. The only runtime catalog change is the reviewed dependency signature. Audit output is saved under ignored `Build/ProductVisualMeshes-20261020-1532/fixed-layout-geometry-audit.json`.

A visual-only import should follow this narrow dependency review when collider geometry and generated placements are unchanged; do not use `--write-reviewed-geometry` or `--write-golden` to accept an unreviewed collision or layout change. The tests above are static geometry and layout regression checks; Unity compilation and headset visual/interaction acceptance are separate checks.
