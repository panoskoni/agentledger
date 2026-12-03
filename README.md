# AgentLedger

AgentLedger records every step of an AI agent workflow in a journal, so a run that stops halfway (a crash, a deployment, a timeout) resumes where it stopped instead of starting again. Model calls and tool calls are steps like any other: a finished step is never executed again, and a step that was interrupted in the middle of a call that is not safe to repeat is checked instead of called a second time. The library targets .NET 10. It is at milestone #1: the solution, the build settings and CI exist, and the engine arrives with the next milestones (see [TODOs](#todos)).

## Table of contents
- [Prerequisites](#prerequisites)
- [Installation](#installation)
- [Local development](#local-development)
- [Testing](#testing)
- [Conventions](#conventions)
- [Container build](#container-build)
- [TODOs](#todos)
- [How this project is built](#how-this-project-is-built)

## Prerequisites
- .NET SDK 10.0.401 or a later 10.0 feature band; `global.json` pins the version.
- Docker, for the PostgreSQL integration tests (from #4).
- PowerShell 5.1 or later, or Bash, for the test scripts.

## Installation
The packages are not published yet. Version `0.1.0` is planned with #5; until then, reference the projects directly.

## Local development
```powershell
git clone https://github.com/panoskoni/agentledger.git
cd agentledger
dotnet build AgentLedger.slnx
dotnet run --project AgentLedger.Samples.RefundAgent --urls http://localhost:5000
```

The sample host then answers on `http://localhost:5000/health` with its status and the time of the check.

| Project | Purpose |
|---------|---------|
| `AgentLedger.Common` | The contract: abstractions, models, error codes and `AgentLedgerException`. Tool authors and store implementers reference only this project. |
| `AgentLedger.Core` | The engine: the step journal, run resume and the retry rules for model and tool calls. |
| `AgentLedger.Hosting` | Registration in a .NET host through `AddAgentLedger()`, and the background resumer from #4. |
| `AgentLedger.Samples.RefundAgent` | An ASP.NET Core host that shows the library on a refund workflow. |
| `AgentLedger.Core.Tests` | Unit tests, the dependency rules between the projects and the error code checks. |

`docs/DESIGN.md` explains why the projects are split this way and which alternatives were rejected.

## Testing
```powershell
./run-tests.ps1
```

The script builds the solution and runs every test project. `README.Tests.md` describes the test projects, the naming rules and the other ways to run the tests.

## Conventions
- Keep the projects flat at the repository root and name them `AgentLedger.<Part>`.
- Pin every package version in its project file; the version of the library itself lives in `Directory.Build.props`.
- Fix every warning: Debug builds treat compiler, analyzer and code style warnings as errors.
- Use `Guid.CreateVersion7()` and `TimeProvider`; `BannedSymbols.txt` rejects the alternatives outside the test projects.
- Return normal outcomes as closed records; throw `AgentLedgerException` with a code from `ErrorCodes.json` for failures.
- Never retry a call that is not idempotent; record a timeout as an unknown outcome and check it.
- Explain every timeout value in a comment.
- Write commit subjects in the imperative, without a type prefix, and end the body with the issue reference.
- Update `CHANGELOG.md` in its own commit.

## Container build
Not available yet: the sample host gets a Dockerfile together with the crash demo in #5.

## TODOs
- [ ] #1 Solution skeleton, build settings and CI
- [ ] #2 Durable step journal and run resume
- [ ] #3 Model calls, tool safety and retry budgets
- [ ] #4 PostgreSQL store, background resumer and approvals
- [ ] #5 Tracing, the refund agent sample and release 0.1.0

## How this project is built
I designed AgentLedger and made every architecture decision; `docs/DESIGN.md` records the decisions and the alternatives I rejected. The implementation is written with agentic AI tooling under my direction, and every change reaches `develop` through a pull request that I review and merge.
