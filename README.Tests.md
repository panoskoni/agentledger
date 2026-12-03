# Tests

How the tests are organised, named and run.

## Table of contents
- [Test projects](#test-projects)
- [Libraries](#libraries)
- [Running the tests](#running-the-tests)
- [Conventions](#conventions)

## Test projects
| Project | What it covers |
|---------|----------------|
| `AgentLedger.Core.Tests` | The runner, the step replay and the in-memory store: a stop at the start of every step of a run (`ResumeAsync_GivenAStopAtTheStartOfEachStep_ShouldRunEveryStepExactlyOnce`), a record lost between a step and the journal, a store that fails to write, a host that stops before or during a step, a caught step failure on both attempts and two callers for one run. Also the hosting registration with a scope per execution, the dependency rules between the projects (`ProjectDependenciesTests`) and the error code register (`ErrorCodesTests`). |
| `AgentLedger.Core.IntegrationTests` | From #4: the PostgreSQL store and the background resumer against a real database in Testcontainers. |
| `AgentLedger.CommonTests` | Shared helpers: `CountingWorkflow`, `DelegateWorkflow`, `CrashPlan` (stops the host at the start of a chosen step), `FaultyJournalStore` (fails a chosen write once, the way a database fails for a moment), `StepCounter` and `DictionaryWorkflowCatalog`. It contains no tests, so the scripts skip it. |

The folders inside a test project mirror the folders of the project under test.

## Libraries
- **xUnit v3** for the tests. The test projects are built on Microsoft.Testing.Platform, and the .NET 10 SDK runs such projects with `dotnet test` only when `global.json` names it as the test runner.
- **Shouldly** for the assertions.
- **`Microsoft.Extensions.TimeProvider.Testing`** (`FakeTimeProvider`) for anything that depends on time.
- **NSubstitute** for substitutes.
- **Microsoft.Testing.Extensions.TrxReport and CodeCoverage** for the TRX report and the Cobertura coverage file of every test project.
- **Testcontainers** for PostgreSQL in the integration tests, from #4.

## Running the tests
```powershell
./run-tests.ps1
./run-tests.ps1 -Configuration Release
```

- The scripts build the solution and start each test assembly through the dotnet host. That also works on machines whose security policy blocks new executables, where `dotnet test` cannot start the test executable.
- The scripts fail when they find no test project, so a renamed folder cannot turn into a green run with zero tests.
- Every test project writes a TRX report and a Cobertura coverage file to `TestResults/<project>`; CI uploads the folder of every job, also after a failure.
- `dotnet test --solution AgentLedger.slnx` runs the same tests where the test executables are allowed to start.
- CI runs `run-tests.sh` on Linux and `run-tests.ps1` on Windows, each in Debug and Release. Debug treats compiler, analyzer and code style warnings as errors, so a new warning fails the pipeline.

## Conventions
- Name a test `Method_GivenCondition_ShouldOutcome`, or `Method_ShouldOutcome` when there is no condition. `When...` and `After...` are fine in the middle segment.
- Write a one-line comment above each test that says why the case matters.
- Mark the sections with `// Arrange`, `// Act` and `// Assert`, or `// Act & Assert` when they cannot be separated.
- Group the tests of one method in `#region <Method>` and keep the private helpers at the bottom of the class.
- Build the substitutes and the system under test (`_sut`) in the constructor, with a comment on every default stub.
- Pin GUIDs and dates as `static readonly` fields, and use `FakeTimeProvider` instead of the system clock.
- Assert with Shouldly; check calls with `Received(1)` and `Arg.Is`.
- Pass `TestContext.Current.CancellationToken` to every call that takes a token; the xUnit analyzer enforces it.
- Ship every bug fix with a test that fails without the fix.
