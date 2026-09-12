# Visual simulation protocol and performance guard host checks

Run `dotnet run --project Tools/VisionSimulationSmoke/VisionSimulationSmoke.csproj -c Release` in the capture repository. Use `-p:CaptureProject=...` to select another production checkout. The linked source paths and SHA-256 hashes are saved with each result in `bin/Release/net9.0/results.json`.

The harness directly links current production protocol and budget guard code. It checks finite parameter boundaries for both eyes, presets and independent eye objects, deep cloning/hash changes, parser failure paths, disabled behavior, full-field filling rejection, baseline eligibility and headroom, missing GPU values, warmup, sustained pressure, downgrade/pause, recovery by explicit Begin, and disconnect Stop semantics.

Severe pressure (below 60 FPS or GPU time at least 16 ms) must pause the optional effect in the first eligible observation, including warmup and the interval immediately after a quality downgrade. Moderate pressure retains the two-tier behavior. These checks protect the ordering relative to the existing global quality adapter; they do not measure actual device timing or guarantee that any individual render frame cannot stall.

Only the Mirror `NetworkMessage` marker and Unity `JsonUtility` are host substitutes. The latter uses System.Text.Json with fields included and read-only properties ignored; this does not validate Unity's native JsonUtility, Mirror weaving/transport, the shader, XR stereo geometry, headset frame timing, or a full supermarket workload. Those require separate native/probe validation. No production settings or source files are changed by running this tool.
