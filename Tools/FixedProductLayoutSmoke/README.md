# Fixed supermarket condition library

`Assets/Resources/ProductLayouts/S1.json` through `H3.json` are reviewed,
reproducible snapshots for the supermarket scene. Each snapshot contains all 206
stable product IDs, position and rotation, the source/target grid, and a stack group.
`FixedProductLayoutLibrary` loads only one of these files; no random seed or runtime
shuffling is involved.

The authoring script reads the checked-in Luban product table and verifies:

* all configured IDs occur exactly once;
* coordinates are finite and rotations are unchanged from the product table;
* the baseline configuration signature and layout hash are correct;
* only cells in the same shelf row with identical stack signatures exchange;
* every vertical stack stays an atomic group.

Run from the VBSOED project directory:

```powershell
python Tools/FixedProductLayoutSmoke/generate_layouts.py
python Tools/FixedProductLayoutSmoke/generate_layouts.py --write
```

`--write` is an authoring operation and should be followed by the validation-only
run. S1 is the authored baseline. S2/S3 use progressively more compatible-cell and
within-cell group permutations; M and H use wider deterministic permutations. These
labels are structural pilot conditions and should be calibrated against pilot
performance before making a psychometric claim about difficulty.

The snapshot metadata uses supermarket scene `10001`, task set `10102`, and layout
schema/version `1`. If the product table changes, regeneration intentionally fails
the runtime baseline signature check until the conditions are reviewed again.
