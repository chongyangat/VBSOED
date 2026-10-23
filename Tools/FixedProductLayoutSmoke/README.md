# Fixed research layouts, catalog version 3

The active catalog contains **A1, A2, B1, B2, C1, C2** and an original-scene restore using the same reviewed safety baseline. The retired S/M/H generator, PC selector, request API and golden configuration were removed on 2026-10-22. Historical recordings remain readable from their stored placement snapshots; replay does not need a retired generation algorithm. Version 1 remains valid for unreviewed original inventories and existing recordings.

`FixedProductLayoutCatalog.Research.cs` exposes `TryBuildResearch(materialSet, round, configs, out snapshot, out error)`. Current snapshots use `LayoutVersion=3`, `Difficulty="research"` and rounds 1/2. A/B/C are counterbalanced material sets, not validated difficulty levels. Version 3 corrects only instance 132's initial tilt and height to match upright instance 131; all X/Z slots and all other product poses remain identical to version 2. Its collider bottom now clears the support board by approximately 0.94 mm, instead of penetrating it by 12.13 mm. The correction applies only to the exact reviewed inventory signature.

## Placement rules

- Each layout permutes the four complete cells within each shelf height and attempts at most two safe internal display-group exchanges per cell. No cross-height movement is allowed.
- Sixty-five explicit display groups cover all 206 product IDs, preserving same-SKU copies, front/back rows and vertical stacks. Layouts retain each reviewed baseline Y and rotation, including the one-time instance 132 safety correction. Grouping is placement metadata only; products remain independently pickable with original prefab physics.
- Between A1/A2, B1/B2 and C1/C2, the four repeated targets and all three candidate tea SKUs change rack, with acceptable copy counts unchanged. Shopping catalog v1 chooses white tea for A1/C2, Pu'er for A2/B1 and black oolong for B2/C1; a pair no longer repeats all five targets. Tests compare actual SKU position sets, not just internal IDs. The report summarizes the five targets actually assigned to each layout.
- Exchanges retain the original cell envelope, do not increase shelf overhang and introduce no additional solid-collider AABB penetration. Unsafe candidates are skipped. Accepted internal movement counts differ (72 or 84 products); safety is not weakened to force equal counts.
- Whole-cell translation uses measured shelf support centers. Final X/Z arithmetic uses double intermediates and one float conversion for consistent Mono/.NET hashes. The input baseline signature and 128 geometry dependencies are unchanged; the corrected output poses have new version 3 hashes. Bounds for instance 132 use its corrected rotation.
- Generation runs only on an explicit PC request, with no frame loop, runtime RNG, camera/shader mutation or physics-state modification. PC and Quest receive the same placements through the existing spawn/synchronization path.

See [research-geometry-review.md](research-geometry-review.md) for target rack, shelf, copy count, centroid/spread and material-level summaries. These describe geometric constraints and remaining differences, **not proof of equal difficulty**. Counterbalance material sets against visual conditions and validate starting distance/visibility in the actual study.

## PC workflow

Expand **Config > Fixed Layout**, choose **Material A/B/C** and **Round 1/2**, then use **Load / New Round**. **Restart Current Round** reloads the applied research layout, rather than an unapplied GUI selection. **Restore Original Scene** restores the reviewed safety baseline and exits research mode. The full five-item list, quantity 1 each, free collection order and manual round switching are retained.

See [ResearchProductLayouts-20261021.md](../../Documentation/ResearchProductLayouts-20261021.md) for shopping counts, Quest acknowledgements, failure handling and recording semantics.

## Real-data regression

From this directory:

```powershell
python read_geometry.py
dotnet run -c Release -- .
```

The extractor reads the actual Luban inventory, product MeshCollider/BoxCollider geometry and shelf support boards. It preserves raw authored poses separately from the reviewed safety poses. The .NET test compiles the production C# catalog and passes raw configurations to it. It verifies all six locked hashes, original restoration, product identity, cell bijection, reviewed Y/rotation, complete display groups, shelf support, exhaustive product-pair overlap, target rack changes, deterministic culture/order behavior and invalid/mutated input rejection. S/M/H are explicitly rejected as research materials. Additional tests check the yellow bags' support clearance and footprint in all seven outputs, and reject correction of an unrelated partial inventory.

`expected-research-v2-hashes.json` archives the released version 2 hashes. Reverting only instance 132's Y/rotation in each version 3 output must reproduce its archived version 2 hash exactly. Historical recording playback continues to use stored actual poses, including the old tilt when it was recorded; the catalog correction is never applied to replay data.

Snapshots are written under ignored `output/placements.json`. Only when intentionally authoring a separately versioned catalog, review geometry and regenerate its research golden/report with `--write-research-golden --write-research-review`; never silently replace a released layout hash. The old `--write-golden` S/M/H authoring path has been removed.

Verified on 2026-10-22: geometry extraction passed for 206 products and 128 dependencies; the production catalog passed **144,489 assertions**, including all six new hashes, archived version 2 comparisons, and the same inventory with safety correction disabled for another scene. Runtime callers enable the correction only for `SupermarketForZBLib2`. This is static verification, not a Quest dynamic interaction or live synchronization acceptance test.

## Unity validation and player compilation

In the Editor, **Tools > Codex > Validate Fixed Product Layouts** compares frozen bounds with actual loaded Unity collider meshes and checks all six research golden hashes and original restoration. It does not enter Play Mode or alter the scene.

For each target, use a separate Unity process with `-buildTarget Android` or `-buildTarget Win64` and:

```text
-executeMethod Codex.Editor.CodexFixedProductLayoutValidation.ValidateAndCompileActiveTarget
```

This calls `PlayerBuildInterface.CompilePlayerScripts`, captures errors and requires `GameLogic`, `GameMain.Runtime` and `GameProto` in both the returned assembly set and output directory. Results are saved to `Build/FixedLayouts/PlayerCompile-{target}/validation.txt`. These target builds are separate from the .NET regression above.

The retired implementation and its historical verification are documented in [FixedProductLayouts-20261019.md](../../Documentation/FixedProductLayouts-20261019.md) and Git history; that document is not the current operator guide.
