# Changelog

## vNext
- Adds the solution skeleton, the shared build settings and the CI workflow. ([#1](https://github.com/panoskoni/agentledger/issues/1))
  - `AgentLedger.Common`, `AgentLedger.Core`, `AgentLedger.Hosting`, the refund agent sample host and `AgentLedger.Core.Tests`.
  - `BannedSymbols.txt` rejects `Guid.NewGuid()` and the system clock outside the test projects.
  - `ErrorCodes.json` lists every error code; `ErrorCodesTests` keeps it in line with the source.
  - `run-tests.ps1` and `run-tests.sh` build the solution and run every test project, locally and in GitHub Actions.
