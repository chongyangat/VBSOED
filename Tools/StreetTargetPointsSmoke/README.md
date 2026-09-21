# Street target-point smoke tests

Run from the VBSOED repository with .NET 9:

```powershell
dotnet run --project Tools/StreetTargetPointsSmoke
dotnet run --project Tools/StreetTargetPointsSmoke -p:ManagerServer=true
```

The project links the real `TargetPointsManager.cs`, `TargetPoint.cs` and
`TaskSystem.cs`, compiling
both the Quest/client branch and `MANAGER_SERVER` branch. Small Unity, Mirror and
event substitutes provide explicit lifecycle/event delivery, fake task snapshots,
and a controllable delayed-Invoke clock. Progress commands are recorded without an
immediate server acknowledgment, so stale snapshots and duplicate callbacks can
be checked separately from a later `OP_SET`.

Checks cover absent/empty task data followed by a late snapshot, batched events,
single-current-point reconciliation, correct task IDs, unrelated updates,
completion/abandonment/removal, enable/disable subscription recovery, ownership
and PC-host rejection, local dwell timing, exit/disable cancellation, multiple
colliders, delayed permission loss, exactly-once completion, pending-acknowledgment
redisplay prevention, and reuse with a genuinely new task ID. TaskSystem coverage
includes another UI binding the initial snapshot first, deferred exactly-once
binding notification, ADD/INSERT/SET/REMOVE/CLEAR routing, and unsubscribe on
teardown. The SyncList substitute invokes CLEAR before clearing, matching the
checked-in Mirror behavior and exercising deferred manager reconciliation.
Queued next-frame teleport delivery is exercised both before and after the server
acknowledgment. Manager completion-follow tests check exactly one visual teleport,
no progress submission, no teleport for uncompleted/abandoned states, duplicate
OP_SET idempotence, and the helper's absence of side effects in the client branch.

This is not a Unity PlayMode, physics, Mirror Weaver/transport, build/deployment,
Quest rendering or device test. It intentionally does not reproduce engine
collision generation, real network latency or scene-asset loading. A PC/Quest
integration run must still verify the first point remains visible without automatic
advancement, actual local entry advances once after 1.5 seconds, and loading/reentry
and later points remain correct.
