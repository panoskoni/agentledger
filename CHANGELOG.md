# Changelog

## vNext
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
