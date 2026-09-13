# Quest visual simulation controller lifecycle checks

Run `dotnet run --project Tools/VisionSimulationQuestSmoke/VisionSimulationQuestSmoke.csproj` from the capture repository.

This harness compiles the **actual production** `QuestVisionSimulation.cs`, `VisionSimulationProtocol.cs` and `VisionSimulationBudgetGuard.cs`. Deterministic adapters replace Unity lifecycle/time/object discovery, Mirror delivery, OVR events and the rendering bridge. It exercises authority/revision handling, idempotency, heartbeat expiration, disconnection, source identity, immediate manual activation, fixed-quality monitoring, calibration/focus transitions and event cleanup. Legacy protocol/profile versions and JSON without the explicit manual policy must be rejected.

Every test also checks that disabling this optional module leaves unrelated gaze, scene, validation, recenter and network subscribers working. Raw eye samples retain their source sequence and SDK time. Reconnection cases model Mirror `Shutdown` clearing its handler table, including a same-frame shutdown/restart without a controller `Update` or `OnEnable`; the real `RegisterNetworkHandler` startup entry point restores only this module's handler before the first Apply.

Startup regression cases require no unsolicited status during initial scene switches, no
send attempts while `active` but not `isConnected`, and no old-session status on a replacement
connection before the controller Update. Explicit pre-Apply Query/rejection replies remain
correlated with the request; an applied session still sends Off on a scene change. The host
adapter counts even rejected send attempts so catching an exception cannot hide a bad send.

Severe FPS/GPU pressure is tested through the actual controller observation loop: both quality tiers apply immediately and remain fixed during startup and sustained 36 FPS / 25 ms GPU load, reporting performance telemetry/warnings without budget suspension. Moderate pressure cannot downgrade either tier. Calibration and focus still pause the effect but resume without a new baseline, including under severe load; explicit Stop remains effective. The independent global quality adapter is not linked into this harness.

This is a host logic test. It does **not** validate native Unity lifecycle scheduling, Mirror serialization/transport, XR cameras, HLSL output, Quest GPU timing, device thermal behavior or real frame rate. Production compilation and separate Unity shader checks are required; Quest hardware profiling is still required before claiming a frame-rate guarantee.
