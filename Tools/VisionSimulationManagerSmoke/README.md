# Vision simulation PC lifecycle smoke test

Run `dotnet run --project Tools/VisionSimulationManagerSmoke` from the capture repository.
Uses the already restored Unity Newtonsoft package DLL in `Library/PackageCache`.

Links the actual profile protocol and PC manager. Covers frozen settings, monotonic revisions,
stale acknowledgments, hash mismatch, baseline/no-render acceptance, heartbeat-only operation,
confirmation timeout, connection replacement, multiple remote clients, explicit stop, Normal,
13-point task exclusion, finite-value validation and independent event files.
Also checks that disabling the component ends pending control and unregisters its callback.

Unity clock/JSON and Mirror delivery are host substitutes. This does not verify native Unity UI,
shader compilation, Mirror Weaver, Quest GPU performance or device rendering.
