# Research shopping-task regression

Run from the capture project root:

```powershell
dotnet run --project Tools/ResearchTaskSmoke/ResearchTaskSmoke.csproj -c Release -- .
```

This compiles the production `TaskList`, generated task-table deserializers and Luban `ByteBuf`. Stubs supply only Mirror collections/attributes, logging and integer clamp; this is not a network or headset test.

Checks cover the five group `10002` tasks requiring one item each, unchanged allowed product IDs and all unrelated task rows, exact comma-separated ID matching (`1` must not match `101`), complete-list matches, empty-scope compatibility, progress/reversal through the production update method, and zero-allocation matching after warmup in .NET.

The production `ResearchShoppingRoundRules` is also compiled. Tests reject missing/duplicate tasks and incorrect scope/group/count definitions; verify fresh copies preserve display and target metadata while clearing progress, score and completed/archived status; and verify deterministic SHA-256 acknowledgments across list order and culture. A partial list or any changed progress/status/score/identity field cannot match the fresh-round hash. Hash comparison must be combined with `IsValid`, not used as a standalone list validator.

`GetTargetTaskId` is checked against every permitted product instance and neighboring/non-target IDs. Basket accounting can use this mapping to credit only the first instance of a SKU entering the basket and remove credit only when its last instance leaves; the mapping itself does not change task progress.

The real `ShoppingBasket.cs` is compiled without `MANAGER_SERVER`, so the Quest-side progress-event branch executes. Tests inject a register and invoke the private removal callback, then pass emitted progress through the real `TaskList`: two same-SKU copies credit once, removing one preserves credit, removing the last debits once; five SKUs can be completed in arbitrary order. Research clear/reference cleanup preserve objects and emit no debits, closed input gates block additions/removals, and legacy per-object events/destructive clearing are retained. Unity objects, scanner events, the register, and the external `MainLogicSystem` input gate are minimal test substitutes: these tests do not exercise collider triggers, real destruction, the network transition state machine, or a headset.

## Authoring source limitation

`Assets/GameScripts/Editor/NodePath/EditorTools/LubanTools.cs` points to the external `../../../Config/Luban/Datas/` source directory. That directory and the source workbook are absent from this checkout/environment. Therefore this change updates only `RequiredCounts` for task IDs `5` and `6` in the versioned `tbsupermakettasks.bytes` (byte offsets 342 and 400, `2` to `1`). Tasks `7`, `8`, and `9` already require one. Generated C# data structures are untouched.

When the external workbook is restored, set the `RequiredCounts` cells for IDs `5` and `6`, group `10002`, to `1` before running Luban. Run this regression after regeneration to catch accidental reintroduction of two-item requirements. The snapshot of other groups is test-only baseline data, not a replacement configuration source.
