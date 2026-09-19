# Passive Quest room entry smoke tests

Run from the VBSOED repository with .NET 9:

```powershell
dotnet run --project Tools/RoomEntrySmoke
dotnet run --project Tools/RoomEntrySmoke -p:DebugLoginForm=true
```

Links the actual `LoginForm.cs`. Minimal host substitutes provide Unity lifecycle calls,
buttons, the existing ready-event dispatcher, and Mirror local room-player state. The
ready-handler substitute follows the unchanged `MainLogicSystem.OnUserReadyChange`
ownership check and records commands without simulating a synchronous acknowledgment.

Checks passive UI, connection/scene/readiness prerequisites, delayed player spawn,
local ownership, exactly-once readiness, reentrant event delivery, disconnect/reconnect,
close cancellation, return-to-room/reopen, already-ready state, and absence of the
DEBUG_LOGIN_FORM Q-key path. Static checks guard the PC late-open ready snapshot,
unchanged safety-notice text, and the `Waiting to start` prefab label.

This is not a real Unity player, Mirror Weaver/transport, PC scene-load integration,
Quest rendering or device test. Researcher scene selection still needs a PC/Quest
integration check after the updated package is deployed.
