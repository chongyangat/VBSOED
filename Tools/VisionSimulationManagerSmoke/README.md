# Vision simulation PC lifecycle smoke test

Run `dotnet run --project Tools/VisionSimulationManagerSmoke` from the capture repository.
Uses the already restored Unity Newtonsoft package DLL in `Library/PackageCache`.

Links the actual profile protocol and PC manager. Covers frozen settings, monotonic revisions,
stale acknowledgments, hash mismatch, no-render acceptance, heartbeat-only operation,
confirmation timeout, connection replacement, multiple remote clients, explicit stop, Normal,
13-point task exclusion, finite-value validation and independent event files.
Also checks server-start registration before any Apply, safe receipt with no optional manager,
re-registration after Mirror Shutdown, and safe disposal of unsolicited or late status after
the component is disabled/destroyed. The static receiver must remain registered for the server
lifetime. Unknown-message delivery throws instead of silently hiding a Mirror disconnect.
Version 2 Apply/profile/event records must contain the explicit `ManualContinuous` policy;
old versions or an unknown policy are rejected before any network send.

Unity clock/JSON and Mirror delivery are host substitutes. This does not verify native Unity UI,
shader compilation, Mirror Weaver, Quest GPU performance or device rendering.
