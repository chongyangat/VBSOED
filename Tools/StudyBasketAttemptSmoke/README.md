# Study basket attempt routing smoke check

Run from the Unity project root with .NET SDK 9:

```powershell
dotnet run --project Tools/StudyBasketAttemptSmoke/StudyBasketAttemptSmoke.csproj
```

This isolated console fixture links the **real production** `ShoppingBasket.cs` and `CashRegister.cs` directly. It does not define `MANAGER_SERVER`, so it exercises the Quest branch, including actual scanner event subscriptions, `AddGood`, `RemoveProduct`, accounting, scan receipts and reset methods. It never starts or controls Unity and can run while an editor build is in progress.

The host substitutes Unity components, product data, event storage and **TaskSystem**. The TaskSystem collaborator captures the exact basket request and supplies configurable acceptance, stale-context rejection, pending/reused-product rejection and immediate acknowledgement. These cases test how the real basket/register route and respond to those outcomes; they are not tests of the production TaskSystem gate itself.

Coverage:

- Correct and wrong items both automatically call the unified attempt entry with their actual product ID.
- Scanning alone does not settle, and an unscanned item cannot submit.
- Basket requests retain their scan-time round token/task ID; a later cue or round cannot relabel an old scan.
- The basket stores its reference before submitting. Synchronous acknowledgement can clear both basket/register without a later refill.
- Pending/reused-product rejections remove the staged basket reference and do not prevent a fresh valid request.
- Duplicate trigger/exit events do not re-submit or emit legacy decrements for ordered study attempts.
- All five legacy research targets retain their progress events and multiple-copy accounting.
- Input readiness prevents both scanning and basket submission.

Server status transitions and authoritative SyncList callbacks are covered separately by `Assets/Editor/CodexStudyQueueValidation.cs`. This fixture does **not** validate Mirror weaving/transport, Unity physics callbacks, PC/Quest UI rendering, CSV recording, builds or headset behavior.
