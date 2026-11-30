# Agentic workflow: Inventory Reservations

This document records the workflow actually used for this challenge. The project-specific requirements remain in [`README.md`](../../README.md) and [`.github/copilot-instructions.md`](../../.github/copilot-instructions.md); the custom role definitions remain in [`.github/agents/`](../../.github/agents/). Those source files were preserved.

## Orchestration and delegation

Before any code edits, the coordinator read the README and both original tests, checked the worktree, and preserved the tracked pre-edit scaffold. The first baseline command could not resolve the pinned .NET 8 SDK. SDK 8.0.410 was then installed without changing `global.json`; the untouched snapshot's baseline run completed with five passing tests and the concurrency test failing after observing 12 reservation successes against stock of 10.

The four requested specialist agents were launched in parallel after the original evidence was secured:

| Agent | Assigned work | Actual contribution |
|---|---|---|
| Scaffold Auditor | Read-only original-code audit | Reported five source-backed defects and separated TODOs from defects. |
| Concurrency Specialist | Read-only state and race analysis | Traced synchronization, expiry, aliasing, and transition races; recommended a shared gate and defensive copies. |
| Implementer | Production changes only | Implemented service transitions, synchronization, expiry, cancellation propagation, controller mappings, and hosted expiry processing. |
| QA Reviewer | New tests only | Authored `InventoryReservationRegressionTests.cs`; did not edit either original acceptance test. |

The coordinator relayed the scaffold's confirmed-release rule to implementation and QA before those decisions were tested. The agent-defined Orchestrator role was not launched as a fifth agent; the coordinating assistant managed sequencing and evidence directly. In the final independent review, the coordinator tightened the confirm/release race assertions, made the expiry test use a manual clock rather than direct cache mutation, added missing-`productId` validation coverage, and configured string enum JSON output.

Detailed defect evidence, the division between defects and missing features, agent contributions, and exact final test outputs are maintained in [`CHALLENGE-NOTES.md`](../../CHALLENGE-NOTES.md) to avoid duplicating them here.

## Independent verification and quality gates

The coordinator reviewed the current diff and the new regression tests, then checked the five original defect citations against `git show HEAD:<path>`. The README's general release description was compared with the original `ReleaseAsync` TODO and the original acceptance tests. The TODO explicitly permits release from `Active` or `Confirmed`; the original tests contain no release-after-confirm case. The implementation therefore preserves that scaffold contract, and a regression test asserts exactly-once restoration.

Verification gates completed:

1. Confirmed `dotnet --version` resolves to 8.0.410 while `global.json` remains unchanged.
2. Built the solution with zero warnings and zero errors, then ran the complete suite successfully.
3. Repeated the original `ConcurrencyTests` five times in a fail-fast loop; all executions passed. A detailed logger run confirmed the filtered test's full name and execution.
4. Compared the original test files' Git blob IDs with their worktree content; both are byte-for-byte unchanged.
5. Ran `git diff --check`; reviewed new documentation for duplicated results, unsupported claims, sensitive data, and absolute machine-local paths.

Exact commands, counts, blob IDs, and the five findings are recorded in the quality-gate notes.

## Human decisions and guardrails

The user explicitly requested the four specialist roles, required preserving original tests and scaffold evidence, and prohibited commits and pushes. Work proceeded autonomously within those boundaries; no human confirmation or remote operation was needed.

The confirmed-release behavior was not treated as an unresolved human choice: the original TODO explicitly specifies it, and neither the README nor the original acceptance tests forbids it. The chosen behavior and its evidence are recorded in the quality-gate notes.

The custom agent definitions and repository instructions were left unchanged. Existing untracked repository files were preserved. No production or test files were changed during this documentation-only submission-preparation step.
