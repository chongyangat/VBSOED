# Fixed research layouts, catalog version 3

The active catalog contains **A1–A3, B1–B3, C1–C3** and an original-scene restore using the same reviewed safety baseline. The retired S/M/H generator, PC selector, request API and golden configuration were removed on 2026-10-22. Historical recordings remain readable from their stored placement snapshots; replay does not need a retired generation algorithm. Version 1 remains valid for unreviewed original inventories and existing recordings.

`FixedProductLayoutCatalog.Research.cs` exposes `TryBuildResearch(materialSet, round, configs, out snapshot, out error)`. Current snapshots use `LayoutVersion=3`, `Difficulty="research"` and rounds 1/2/3. A/B/C are counterbalanced material sets, not validated difficulty levels. Version 3 corrects only instance 132's initial tilt and height to match upright instance 131. For the original six layouts, all X/Z slots and all other product poses remain identical to version 2; third rounds are append-only new arrangements using that same safety baseline. Its collider bottom now clears the support board by approximately 0.94 mm, instead of penetrating it by 12.13 mm. The correction applies only to the exact reviewed inventory signature.

## Placement rules

- Each layout permutes the four complete cells within each shelf height and attempts at most two safe internal display-group exchanges per cell. No cross-height movement is allowed.
- Sixty-five explicit display groups cover all 206 product IDs, preserving same-SKU copies, front/back rows and vertical stacks. Layouts retain each reviewed baseline Y and rotation, including the one-time instance 132 safety correction. Grouping is placement metadata only; products remain independently pickable with original prefab physics.
- Within A1/A2/A3, B1/B2/B3 and C1/C2/C3, **all 65 display groups** occupy three distinct same-height rack cells. This covers every possible target SKU and all its interchangeable copies, rather than only the previous shopping list. Tests compare actual position sets, not just internal IDs. Shopping-task definitions are versioned separately; changing them never changes the placement algorithm.
- The expansion is append-only: the original six rack-shift rows and internal-swap seeds remain at their original indices. A3/B3/C3 append new deterministic seeds 107/108/109 and a third rack shift. `expected-research-v3-six-layout-hashes.json` independently preserves the six released hashes; `expected-research-hashes.json` now includes all nine.
- Exchanges retain the original cell envelope, do not increase shelf overhang and introduce no additional solid-collider AABB penetration. Unsafe candidates are skipped. Accepted internal movement counts differ (72 or 84 products); safety is not weakened to force equal counts.
- Whole-cell translation uses measured shelf support centers. Final X/Z arithmetic uses double intermediates and one float conversion for consistent Mono/.NET hashes. The input baseline signature and 128 geometry dependencies are unchanged; the corrected output poses have new version 3 hashes. Bounds for instance 132 use its corrected rotation.
- Generation runs only on an explicit PC request, with no frame loop, runtime RNG, camera/shader mutation or physics-state modification. PC and Quest receive the same placements through the existing spawn/synchronization path.

`research-shopping-targets.json` independently fixes the five target display-group IDs per layout, in task-slot order: BaiChun, canned drink, bagged Lay's, QDi cake and Oriental Leaf tea. All three materials use the same fifteen SKUs once each across their three rounds. The geometric report uses this assignment; task smoke separately checks actual production list/scoring rules.

See [research-geometry-review.md](research-geometry-review.md) for target rack, shelf, copy count, centroid/spread and material-level summaries. These describe geometric constraints and remaining differences, **not proof of equal difficulty**. Counterbalance material sets against visual conditions and validate starting distance/visibility in the actual study.

## PC workflow

Expand **Config > Fixed Layout**, choose **Material A/B/C** and **Round 1/2/3**, then use **Load / New Round**. **Restart Current Round** reloads the applied research layout, rather than an unapplied GUI selection. **Restore Original Scene** restores the reviewed safety baseline and exits research mode. The full five-item list, quantity 1 each, free collection order and manual round switching are retained.

See [ResearchProductLayouts-20261021.md](../../Documentation/ResearchProductLayouts-20261021.md) for shopping counts, Quest acknowledgements, failure handling and recording semantics.

## Real-data regression

From this directory:

```powershell
python read_geometry.py
dotnet run -c Release -- .
```

The extractor reads the actual Luban inventory, product MeshCollider/BoxCollider geometry and shelf support boards. It preserves raw authored poses separately from the reviewed safety poses. The .NET test compiles the production C# catalog and passes raw configurations to it. It verifies all nine locked hashes and the six archived unchanged hashes, original restoration, product identity, cell bijection, reviewed Y/rotation, complete display groups, shelf support, exhaustive product-pair overlap, three-way rack changes for every display group, deterministic culture/order behavior and invalid/mutated input rejection. S/M/H are explicitly rejected as research materials. Additional tests check the yellow bags' support clearance and footprint in all ten outputs, and reject correction of an unrelated partial inventory.

`expected-research-v2-hashes.json` archives the released version 2 hashes. Reverting only instance 132's Y/rotation in each of the original six version 3 outputs must reproduce its archived version 2 hash exactly. Historical recording playback continues to use stored actual poses, including the old tilt when it was recorded; the catalog correction is never applied to replay data.

Snapshots are written under ignored `output/placements.json`. Only when intentionally authoring a separately versioned catalog, review geometry and regenerate its research golden/report with `--write-research-golden --write-research-review`; never silently replace a released layout hash. The old `--write-golden` S/M/H authoring path has been removed.

Historical verification on 2026-10-22: geometry extraction passed for 206 products and 128 dependencies; the production catalog passed **144,489 assertions**, including all six new hashes, archived version 2 comparisons, and the same inventory with safety correction disabled for another scene. Runtime callers enable the correction only for `SupermarketForZBLib2`. This is static verification, not a Quest dynamic interaction or live synchronization acceptance test.

## Unity validation and player compilation

In the Editor, **Tools > Codex > Validate Fixed Product Layouts** compares frozen bounds with actual loaded Unity collider meshes and checks all nine research golden hashes and original restoration. It does not enter Play Mode or alter the scene.

For each target, use a separate Unity process with `-buildTarget Android` or `-buildTarget Win64` and:

```text
-executeMethod Codex.Editor.CodexFixedProductLayoutValidation.ValidateAndCompileActiveTarget
```

This calls `PlayerBuildInterface.CompilePlayerScripts`, captures errors and requires `GameLogic`, `GameMain.Runtime` and `GameProto` in both the returned assembly set and output directory. Results are saved to `Build/FixedLayouts/PlayerCompile-{target}/validation.txt`. These target builds are separate from the .NET regression above.

The retired implementation and its historical verification are documented in [FixedProductLayouts-20261019.md](../../Documentation/FixedProductLayouts-20261019.md) and Git history; that document is not the current operator guide.


## Third-round expansion verification (2026-10-23)

After extracting the actual 206 products and 128 geometry dependencies again, the production catalog passes 217,197 assertions for nine layouts. A3/B3/C3 retain the same collider-envelope, shelf-support, pair-overlap, stack-order and deterministic-generation constraints as the earlier rounds. All six previously released hashes remain byte-for-byte identical. No scene, prefab, collider, rigidbody, grab or XR source was changed by this extension. Native Unity compilation/rendering and live Quest/PC synchronization remain separate acceptance steps.

The current nine-round report also reads the authored root `StartPos` (0.434, 0, 0.815 m) and reports straight-line X/Z centroid and nearest-copy distances to that reference. All rounds share shelf counts 0/0/1/2/2 (bottom to top). Product-pivot height differences within a target family are 0–3 mm; the material-level mean target height is 1.3294 m. Mean centroid reference distance differs: A 2.7676 m, B 2.8416 m, C 2.8233 m. Layout loading does not return the participant to StartPos, so these are static reference measurements, not actual approach distance, traveled path length, or evidence of equal search difficulty.
