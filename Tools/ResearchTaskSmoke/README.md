# Research shopping-task regression

Run from the capture project root:

```powershell
dotnet run --project Tools/ResearchTaskSmoke/ResearchTaskSmoke.csproj -c Release -- .
```

This compiles the production `TaskList`, generated task-table deserializers and Luban `ByteBuf`. Stubs supply only Mirror collections/attributes, logging and integer clamp; this is not a network or headset test.

Checks cover the five group `10002` tasks requiring one item each, allowed product IDs and all unrelated task rows, exact comma-separated ID matching (`1` must not match `101`), complete-list matches, empty-scope compatibility, progress/reversal through the production update method, and zero-allocation matching after warmup in .NET. Task 9 now accepts actual shelf Chenpi white-tea copies 63–66, rather than black-oolong copies 71–74 advertised by an ordinary-oolong photo. Production product-table deserializers verify that all accepted IDs resolve to `DongFangBaicha.prefab`, the matching new icon exists, and old tea instances no longer complete the task.

The production `ResearchShoppingRoundRules` is also compiled. Tests reject missing/duplicate tasks and incorrect scope/group/count definitions; verify fresh copies preserve display and target metadata while clearing progress, score and completed/archived status; and verify deterministic SHA-256 acknowledgments across list order and culture. A partial list or any changed progress/status/score/identity field cannot match the fresh-round hash. Hash comparison must be combined with `IsValid`, not used as a standalone list validator.

`GetTargetTaskId` is checked against every permitted product instance and neighboring/non-target IDs. Basket accounting can use this mapping to credit only the first instance of a SKU entering the basket and remove credit only when its last instance leaves; the mapping itself does not change task progress.

The real `ShoppingBasket.cs` is compiled without `MANAGER_SERVER`, so the Quest-side progress-event branch executes. Tests inject a register and invoke the private removal callback, then pass emitted progress through the real `TaskList`: two same-SKU copies credit once, removing one preserves credit, removing the last debits once; five SKUs can be completed in arbitrary order. Research clear/reference cleanup preserve objects and emit no debits, closed input gates block additions/removals, and legacy per-object events/destructive clearing are retained. Unity objects, scanner events, the register, and the external `MainLogicSystem` input gate are minimal test substitutes: these tests do not exercise collider triggers, real destruction, the network transition state machine, or a headset.

## Authoring source limitation

`Assets/GameScripts/Editor/NodePath/EditorTools/LubanTools.cs` points to the external `../../../Config/Luban/Datas/` source directory. That directory and the source workbook are absent from this checkout/environment. The versioned `tbsupermakettasks.bytes` includes the earlier one-item requirements for task IDs `5` and `6` (offsets 342 and 400, `2` to `1`); tasks `7`, `8`, and `9` already require one. The 2026-10-23 task-9 replacement changes only offsets 530–533 (IDs 71–74 to 63–66) and 580–585 (`Wulong` to `Baicha` in the icon path). Generated C# data structures are untouched.

When the external workbook is restored, set the `RequiredCounts` cells for IDs `5` and `6`, group `10002`, to `1`; set task `9`'s `ProductIdsList` to `63,64,65,66` and `ProImgPath` to `Assets/AssetRaw/Actor/Products/Icons/DongFangBaicha.png` before running Luban. Run this regression after regeneration to catch old requirements or the old tea target. The snapshot of other groups is test-only baseline data, not a replacement configuration source. Deploy the updated shared runtime rules, task bytes and icon to both PC and Quest together.

## Shelf-matching tea cue

`Codex.Editor.CodexShoppingTeaIconTools.ExportCandidates` renders four views of the actual shelf prefab's mesh and package texture. Select the readable front label, then invoke `ExportConfirmedIcon` with `-codexTeaIconYaw 0|90|180|270`. Both require Unity graphics (omit `-nographics`). This authoring tool uses temporary built-in `Unlit/Texture` materials and copies the source texture binding and UV transform; it does not modify imported materials or instantiate physics/grab/network components. Unlit shading makes the list cue independent of the XR shader pipeline while preserving the modeled package. Missing textures, unsupported preview shaders and a magenta error-shader output fail instead of exporting an unusable icon. Source material shader/property and texture path are logged for inspection.

## Layout-bound shopping catalog (2026-10-23)

`ResearchShoppingRoundRules` catalog version 1 fixes task 9 to Chenpi white tea (63–66) in A1/C2, Qinggan Pu'er (67–70) in A2/B1, and black oolong (71–74) in B2/C1. ORIGINAL restores white tea. The other four tasks and every quantity (1) remain unchanged. Repeated Load/Restore Current reproduces the exact associated list; it is not a runtime random choice. The authoring table still supplies the ORIGINAL baseline and other four definitions.

Tests cover all six mappings and original restoration, unknown-layout rejection, unchanged common targets, progress resets, wrong-layout/scope/name/icon rejection, definition-hash stability across prior progress, and full-hash sensitivity to artwork/name/progress. `ComputeHash` retains the old encoding; `ComputeFullHash` (hash version 2) adds presentation metadata for protocol 3. The basket resolves targets from the live synchronized list; inactive tea variants cannot count, and equivalent active tea copies still count only once.

`IconLoadSmoke` executes the real `TaskShowerController.SetImage` with controlled asynchronous resource completions. It verifies a late prior-round icon cannot replace the current image, in-flight repeated URLs do not start duplicate requests, replaced/destroyed sprites are unloaded once, and destruction invalidates outstanding callbacks. This is a lifecycle regression with minimal Unity presentation/resource substitutes, not a rendered headset UI test. Protocol-3 network timing and actual icon rendering remain integration checks.
