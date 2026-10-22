# Fixed research layouts, catalog version 2

The active catalog contains **A1, A2, B1, B2, C1, C2** and an authored-scene restore. The retired S/M/H generator, PC selector, request API and golden configuration were removed on 2026-10-22. Historical recordings remain readable from their stored placement snapshots; replay does not need a retired generation algorithm. Version 1 metadata remains valid for original restoration and existing recordings.

`FixedProductLayoutCatalog.Research.cs` exposes `TryBuildResearch(materialSet, round, configs, out snapshot, out error)`. Its snapshots keep `LayoutVersion=2`, `Difficulty="research"`, rounds 1/2 and the six previously released hashes. A/B/C are counterbalanced material sets, not validated difficulty levels.

## Placement rules

- Each layout permutes the four complete cells within each shelf height and attempts at most two safe internal display-group exchanges per cell. No cross-height movement is allowed.
- Sixty-five explicit display groups cover all 206 product IDs, preserving same-SKU copies, front/back rows and vertical stacks. Every original Y and rotation is retained. Grouping is placement metadata only; products remain independently pickable with original prefab physics.
- Between A1/A2, B1/B2 and C1/C2, all five target SKUs change rack, with acceptable copy counts unchanged. Tests compare actual SKU position sets, not just internal IDs.
- Exchanges retain the original cell envelope, do not increase shelf overhang and introduce no additional solid-collider AABB penetration. Unsafe candidates are skipped. Accepted internal movement counts differ (72 or 84 products); safety is not weakened to force equal counts.
- Whole-cell translation uses measured shelf support centers. Final X/Z arithmetic uses double intermediates and one float conversion for consistent Mono/.NET hashes. The baseline/geometry signatures, 128 geometry dependencies and six research outputs are unchanged by legacy removal.
- Generation runs only on an explicit PC request, with no frame loop, runtime RNG, camera/shader mutation or physics-state modification. PC and Quest receive the same placements through the existing spawn/synchronization path.

See [research-geometry-review.md](research-geometry-review.md) for target rack, shelf, copy count, centroid/spread and material-level summaries. These describe geometric constraints and remaining differences, **not proof of equal difficulty**. Counterbalance material sets against visual conditions and validate starting distance/visibility in the actual study.

## PC workflow

Expand **Config > Fixed Layout**, choose **Material A/B/C** and **Round 1/2**, then use **Load / New Round**. **Restart Current Round** reloads the applied research layout, rather than an unapplied GUI selection. **Restore Original Scene** restores authored positions and exits research mode. The full five-item list, quantity 1 each, free collection order and manual round switching are retained.

See [ResearchProductLayouts-20261021.md](../../Documentation/ResearchProductLayouts-20261021.md) for shopping counts, Quest acknowledgements, failure handling and recording semantics.

## Real-data regression

From this directory:

```powershell
python read_geometry.py
dotnet run -c Release -- .
```

The extractor reads the actual Luban inventory, product MeshCollider/BoxCollider geometry and shelf support boards. The .NET test compiles the production C# catalog. It verifies all six locked hashes, original restoration, product identity, cell bijection, unchanged Y/rotation, complete display groups, shelf support, exhaustive product-pair overlap, target rack changes, deterministic culture/order behavior and invalid/mutated input rejection. S/M/H are explicitly rejected as research materials.

Snapshots are written under ignored `output/placements.json`. Only when intentionally authoring a separately versioned catalog, review geometry and regenerate its research golden/report with `--write-research-golden --write-research-review`; never silently replace a released layout hash. The old `--write-golden` S/M/H authoring path has been removed.

Verified after removal on 2026-10-22: geometry extraction passed for 206 products and 128 dependencies; the production catalog passed **143,998 assertions**, including all six unchanged hashes. This is static verification, not a Quest dynamic interaction or live synchronization acceptance test.

## Unity validation and player compilation

In the Editor, **Tools > Codex > Validate Fixed Product Layouts** compares frozen bounds with actual loaded Unity collider meshes and checks all six research golden hashes and original restoration. It does not enter Play Mode or alter the scene.

For each target, use a separate Unity process with `-buildTarget Android` or `-buildTarget Win64` and:

```text
-executeMethod Codex.Editor.CodexFixedProductLayoutValidation.ValidateAndCompileActiveTarget
```

This calls `PlayerBuildInterface.CompilePlayerScripts`, captures errors and requires `GameLogic`, `GameMain.Runtime` and `GameProto` in both the returned assembly set and output directory. Results are saved to `Build/FixedLayouts/PlayerCompile-{target}/validation.txt`. These target builds are separate from the .NET regression above.

The retired implementation and its historical verification are documented in [FixedProductLayouts-20261019.md](../../Documentation/FixedProductLayouts-20261019.md) and Git history; that document is not the current operator guide.
