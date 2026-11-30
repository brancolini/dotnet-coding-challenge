# Inventory Reservations quality-gate notes

## Five original scaffold defects

The evidence below was verified against the original blobs with `git show HEAD:<path>`.

1. `src/dotnet.challenge.api/Services/InventoryService.cs:36–48` checked and decremented stock before separately inserting a reservation, while `src/dotnet.challenge.data/Cache/SimpleObjectCache.cs:7,21–24,33–38` used an unsynchronized `Dictionary`; concurrent requests could oversell or lose updates, so the complete service operation is now protected by one shared gate.
2. `src/dotnet.challenge.api/Models/CreateReservationRequest.cs:7–8` marked a non-nullable `Guid` as `[Required]`, which did not reject a missing `productId`; the service now rejects `Guid.Empty` and the controller reports invalid requests as 400.
3. `src/dotnet.challenge.api/Controllers/ReservationsController.cs:33–34` mapped insufficient stock to `200 OK`, reporting failure as success; it now returns `409 Conflict`.
4. `src/dotnet.challenge.api/Services/InventoryService.cs:50–57,96–99` created UTC expiry timestamps but compared them to local `DateTime.Now`, making expiry timezone-dependent; it now uses `TimeProvider` UTC and expires at `ExpiresAt <= now`.
5. `src/dotnet.challenge.api/Background/ReservationExpirySweeper.cs:20–44` started an untracked task with a blocking loop that ignored host shutdown; it is now an awaited `BackgroundService` with a cancellation-aware timer.

## Missing functionality, not counted above

`ConfirmAsync`, `ReleaseAsync`, and `SweepExpiredAsync` were explicit `NotImplementedException` TODOs in the original `InventoryService`; they are now implemented. GET operations reconcile elapsed reservations before returning product stock or reservation status. These omissions are documented separately from the five defects above.

## Architecture, semantics, and trade-offs

- One static `SemaphoreSlim` serializes every inventory operation across service instances. This keeps reserve/check/decrement/insert, transitions, expiry restoration, and relevant reads within one synchronization boundary, with simple lock ordering. It intentionally serializes unrelated products and is process-local, consistent with the in-memory, single-process scaffold.
- Service methods return copies of `Product` and `Reservation`; callers cannot mutate the service's stored entities through create, reserve, or GET results. Production code must continue accessing the registered caches through `InventoryService`; directly injecting and mutating a cache would bypass the service gate.
- Expiry reconciliation scans reservations while holding the gate before GETs and competing transitions. This is O(number of reservations) per operation, accepted for the small in-memory challenge in exchange for immediately observable expiry; the periodic sweeper remains as a background fallback.
- `TimeProvider` makes expiry deterministic in tests. Controller cancellation tokens reach service gate waits; once a state transition starts, cache writes are completed without cancellation interruption to avoid a partially applied mutation.
- The API serializes `ReservationStatus` as its documented string values. No package dependencies were added.

### Confirmed-reservation release decision

The README describes confirmation as finalizing a sale and release as returning stock, but it does not explicitly prohibit releasing a confirmed reservation. More decisively, the original release TODO says: “If Active or Confirmed: transition to Released and return the reserved quantity to Product.Stock” (`git show HEAD:src/dotnet.challenge.api/Services/InventoryService.cs`, lines 79–83). The original acceptance tests cover basic product and reservation paths plus concurrent reservation; they do not define release-after-confirm behavior. The implementation therefore preserves the explicit scaffold contract: releasing a confirmed reservation succeeds, returns stock once, and subsequent releases are idempotent. The added regression test `ConfirmedReservation_CanBeReleasedAndReturnsItsStockOnce` asserts this choice.

## Agent contributions

- **Scaffold Auditor:** read-only, source-backed identification of the five original defects; no file edits.
- **Concurrency Specialist:** read-only analysis of state races, expiry visibility, and the shared synchronization boundary; no file edits.
- **Implementer:** implemented the service, interface, controller, startup, and background-worker changes in the six production files listed below.
- **QA Reviewer:** authored `tests/dotnet.challenge.tests/InventoryReservationRegressionTests.cs`.
- **Coordinator:** added the JSON string-enum configuration and challenge findings; independently reviewed the test assertions, replaced cache mutation in the expiry test with a manual clock, tightened the confirm/release race expectations, and added missing-`productId` validation coverage.

## Final verification

Fresh results from this quality gate:

| Command | Result |
|---|---|
| `dotnet --version` | `8.0.410`; `global.json` remained unchanged. |
| `dotnet build dotnet-coding-challenge.sln --no-restore --verbosity minimal` | Build succeeded; 0 warnings, 0 errors. |
| `dotnet test dotnet-coding-challenge.sln --no-restore --verbosity minimal` | Passed: 18; failed: 0; skipped: 0. |
| `dotnet test tests\dotnet.challenge.tests\dotnet.challenge.tests.csproj --no-build --no-restore --filter 'FullyQualifiedName~dotnet.challenge.tests.ConcurrencyTests' --verbosity minimal` | Executed five times in a fail-fast PowerShell loop; all five passed (1 test each, 0 failures). The original test itself runs three concurrent iterations per execution. |
| Same concurrency command with `--logger 'console;verbosity=detailed'` | Passed `dotnet.challenge.tests.ConcurrencyTests.Reserve_UnderConcurrentLoad_NeverOversells` in 27 ms; confirms the filtered acceptance test was executed. |
| `git diff --exit-code HEAD -- tests/dotnet.challenge.tests/BasicTests.cs tests/dotnet.challenge.tests/ConcurrencyTests.cs` | Passed; both original acceptance-test blobs match `HEAD` byte-for-byte. |
| `git diff --check` | Passed with no whitespace errors. |

Original test blob IDs matched exactly:

- `BasicTests.cs`: `0190b74ef00752c2be39a4e8b96f3c0db1937d1d`
- `ConcurrencyTests.cs`: `0811593ef16b2b1c5e8c8589340aeca538b6d9b1`

## Changed files

- `CHALLENGE-NOTES.md`
- `docs/copilot/AGENTIC-WORKFLOW.md`
- `src/dotnet.challenge.api/Background/ReservationExpirySweeper.cs`
- `src/dotnet.challenge.api/Controllers/ProductsController.cs`
- `src/dotnet.challenge.api/Controllers/ReservationsController.cs`
- `src/dotnet.challenge.api/Services/IInventoryService.cs`
- `src/dotnet.challenge.api/Services/InventoryService.cs`
- `src/dotnet.challenge.api/Startup.cs`
- `tests/dotnet.challenge.tests/InventoryReservationRegressionTests.cs`

The pre-existing untracked `.github/` and `COPILOT-START.md` were not changed. No commit or push was made.
