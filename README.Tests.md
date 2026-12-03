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
| `AgentLedger.Core.Tests` | Unit tests for the engine, the dependency rules between the projects (`ProjectDependenciesTests`) and the error code register (`ErrorCodesTests`). |
| `AgentLedger.Core.IntegrationTests` | From #4: the PostgreSQL store and the background resumer against a real database in Testcontainers. |
| `AgentLedger.CommonTests` | From #2: shared helpers such as the fake chat client, fake tools and builders. It contains no tests, so the scripts skip it. |

The folders inside a test project mirror the folders of the project under test.

## Libraries
- **xUnit v3** for the tests, on Microsoft.Testing.Platform; `global.json` enables it for `dotnet test`.
- **Shouldly** for the assertions.
- **NSubstitute** for substitutes, from #2.
- **`Microsoft.Extensions.TimeProvider.Testing`** for anything that depends on time, from #4.
- **Testcontainers** for PostgreSQL in the integration tests, from #4.

## Running the tests
```powershell
./run-tests.ps1
./run-tests.ps1 -Configuration Release
```

- The scripts build the solution and start each test assembly through the dotnet host. That also works on machines whose security policy blocks new executables, where `dotnet test` cannot start the test executable.
- `dotnet test --solution AgentLedger.slnx` runs the same tests where the test executables are allowed to start.
- CI runs `run-tests.sh` in Debug, where warnings are errors, so a new warning fails the pipeline.

## Conventions
- Name a test `Method_GivenCondition_ShouldOutcome`, or `Method_ShouldOutcome` when there is no condition. `When...` and `After...` are fine in the middle segment.
- Write a one-line comment above each test that says why the case matters.
- Mark the sections with `// Arrange`, `// Act` and `// Assert`, or `// Act & Assert` when they cannot be separated.
- Group the tests of one method in `#region <Method>` and keep the private helpers at the bottom of the class.
- Build the substitutes and the system under test (`_sut`) in the constructor, with a comment on every default stub.
- Pin GUIDs and dates as `static readonly` fields, and use `FakeTimeProvider` instead of the system clock.
- Assert with Shouldly; check calls with `Received(1)` and `Arg.Is`.
- Ship every bug fix with a test that fails without the fix.
