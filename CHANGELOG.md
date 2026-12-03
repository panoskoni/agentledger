# Changelog

## vNext
- Adds the solution skeleton, the shared build settings and the CI workflow. ([#1](https://github.com/panoskoni/agentledger/issues/1))
  - `AgentLedger.Common`, `AgentLedger.Core`, `AgentLedger.Hosting`, the refund agent sample host and `AgentLedger.Core.Tests`.
  - Debug builds treat compiler, analyzer and code style warnings as errors; a new package advisory stays a warning.
  - `BannedSymbols.txt` rejects `Guid.NewGuid()` and the system clock outside the projects whose name ends in `Tests`.
  - `ErrorCodes.json` lists every error code; `ErrorCodesTests` keeps it in line with the source. `AgentLedgerException` is created by the library only.
  - `ProjectDependenciesTests` checks what restore resolved for each project, including transitive packages and shared frameworks.
  - `run-tests.ps1` and `run-tests.sh` build the solution and run every test project, and fail when they find none. CI runs both on Linux and Windows, in Debug and Release.
  - `docs/DESIGN.md` records the decisions and the rejected alternatives, including the write-ahead record for tools that are not safe to retry and the leases on runs.
