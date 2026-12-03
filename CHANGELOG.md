# Changelog

## vNext
- Adds model calls, tool calls with safety rules and retry budgets. ([#3](https://github.com/panoskoni/agentledger/issues/3))
  - `IWorkflowContext.CallModelAsync` journals the response of an `IChatClient`, so a resumed run never asks the model again for a finished step; a client that invokes functions itself is refused with `AGLC0402-01`, and a 4xx other than 408 and 429 is not retried.
  - `IWorkflowContext.CallToolAsync` runs an `ITool` by its `ToolPolicy`: safe to retry, never retried or checkable. Every call gets the idempotency key `{runId}:{stepName}`.
  - A tool that is not safe to retry gets a started record before its one call. A call that ends without an answer, or whose output cannot be stored, is checked by an `ICheckableTool` on the token of the run, never made again, and an outcome that stays unknown stops the run with `RunStatus.OutcomeUnknown`, whatever the workflow does with the exception.
  - The timeout of a budget ends the wait for a call also when the call ignores its token.
  - Every step returns its value as the journal reads it back, so the first attempt sees the same types as a replay.
  - `IJournalStore.CompleteStepAsync` replaces a started step with its outcome, and fails with `AGLS0101-03` when another writer recorded it first.
  - `RetryBudget` sets attempts, the timeout of each attempt and the base delay; Polly runs it on the `TimeProvider` of the runner. A policy that cannot be applied fails with `AGLC0401-01` or `AGLC0401-02`.
  - `IWorkflowContext` gains `CallToolAsync` and `CallModelAsync`, and `IJournalStore` gains `CompleteStepAsync`; an implementation outside the library has to add them.
  - `AgentLedger.Common` references `Microsoft.Extensions.AI.Abstractions` 10.11.1, the .NET 10 band; `AgentLedger.Core` references `Polly.Core` 8.9.1.
- Adds durable workflow runs: journaled steps, resume after the last recorded step and the in-memory journal store. ([#2](https://github.com/panoskoni/agentledger/issues/2))
  - `IWorkflow<TInput, TOutput>`, `IWorkflowContext`, `IWorkflowRunner` and `IJournalStore` in `AgentLedger.Common`; `WorkflowRunner` and `InMemoryJournalStore` in `AgentLedger.Core`.
  - `AddAgentLedger()` registers the runner, the catalog and the in-memory store; `AddAgentLedgerWorkflow<TWorkflow>()` registers a workflow by its name, and every resume creates the workflow in its own service scope.
  - A resumed run replays every finished step from the journal and stops with `AGLC0201-01` when the code no longer matches it.
  - Only the code of a workflow fails a run. A store that fails to write (`AGLS0201-01`) and a host that stops leave the run running, and a failed step throws `StepFailedException` on the first attempt and on every replay.
  - `StartAsync` refuses a workflow that is not registered (`AGLC0101-01`), and a second caller for a run that is executing gets `AGLC0302-01`.
  - `GetUtcNowAsync()` and `NewIdAsync()` record the time and new ids, so a resumed run sees the values of its first attempt.
  - Every test project writes a TRX report and a Cobertura coverage file; CI uploads them and caches the NuGet packages.
- Adds the solution skeleton, the shared build settings and the CI workflow. ([#1](https://github.com/panoskoni/agentledger/issues/1))
  - `AgentLedger.Common`, `AgentLedger.Core`, `AgentLedger.Hosting`, the refund agent sample host and `AgentLedger.Core.Tests`.
  - Debug builds treat compiler, analyzer and code style warnings as errors; a new package advisory stays a warning.
  - `BannedSymbols.txt` rejects `Guid.NewGuid()` and the system clock outside the projects whose name ends in `Tests`.
  - `ErrorCodes.json` lists every error code; `ErrorCodesTests` keeps it in line with the source. `AgentLedgerException` is created by the library only.
  - `ProjectDependenciesTests` checks what restore resolved for each project, including transitive packages and shared frameworks.
  - `run-tests.ps1` and `run-tests.sh` build the solution and run every test project, and fail when they find none. CI runs both on Linux and Windows, in Debug and Release.
  - `docs/DESIGN.md` records the decisions and the rejected alternatives, including the write-ahead record for tools that are not safe to retry and the leases on runs.
