# Fixed supermarket conditions, version 1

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
