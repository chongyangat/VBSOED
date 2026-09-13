# Quest visual simulation controller lifecycle checks

Run `dotnet run --project Tools/VisionSimulationQuestSmoke/VisionSimulationQuestSmoke.csproj` from the capture repository.

This harness compiles the **actual production** `QuestVisionSimulation.cs`, `VisionSimulationProtocol.cs` and `VisionSimulationBudgetGuard.cs`. Deterministic adapters replace Unity lifecycle/time/object discovery, Mirror delivery, OVR events and the rendering bridge. It exercises authority/revision handling, idempotency, heartbeat expiration, disconnection, source identity, baseline protection, calibration/focus transitions and event cleanup.

Every test also checks that disabling this optional module leaves unrelated gaze, scene, validation, recenter and network subscribers working. Raw eye samples retain their source sequence and SDK time. Reconnection cases model Mirror `Shutdown` clearing its handler table, including a same-frame shutdown/restart without a controller `Update` or `OnEnable`; the real `RegisterNetworkHandler` startup entry point restores only this module's handler before the first Apply.

Startup regression cases require no unsolicited status during initial scene switches, no
send attempts while `active` but not `isConnected`, and no old-session status on a replacement
connection before the controller Update. Explicit pre-Apply Query/rejection replies remain
correlated with the request; an applied session still sends Off on a scene change. The host
adapter counts even rejected send attempts so catching an exception cannot hide a bad send.

Severe FPS/GPU pressure is also tested through the actual controller observation loop: a new severe load pauses the optional effect within its first approximately 0.5-second window, including initial warmup, before the existing global quality adapter's 1.5-second low-FPS delay. Moderate 66-FPS pressure still downgrades Balanced to Economy and then suspends if pressure persists. The global quality adapter itself is not linked into this harness.

This is a host logic test. It does **not** validate native Unity lifecycle scheduling, Mirror serialization/transport, XR cameras, HLSL output, Quest GPU timing, device thermal behavior or real frame rate. Production compilation and separate Unity shader checks are required; Quest hardware profiling is still required before claiming a frame-rate guarantee.
