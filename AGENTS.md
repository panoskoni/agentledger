# Agents

How a coding agent works in this repository: what the project guarantees, the commands, the rules a change follows, the decisions an agent leaves to the owner, and the pitfalls that caused rework. The owner designs AgentLedger and decides; an agent implements, verifies and opens pull requests.

[CONTRIBUTING.md](CONTRIBUTING.md), [README.Tests.md](README.Tests.md) and [docs/DESIGN.md](docs/DESIGN.md) are the sources of the conventions and the decisions; this file summarises what an agent needs from them and adds what they do not cover. When this file and another document disagree, the other document wins, and this file is corrected in the same pull request.

## Table of contents
- [The project in short](#the-project-in-short)
- [Commands](#commands)
- [Rules of the library](#rules-of-the-library)
- [Code style](#code-style)
- [Tests](#tests)
- [Documentation](#documentation)
- [Git and pull requests](#git-and-pull-requests)
- [Decisions that belong to the owner](#decisions-that-belong-to-the-owner)
- [Sign-ins and secrets](#sign-ins-and-secrets)
- [Known pitfalls](#known-pitfalls)
- [Done means](#done-means)

## The project in short
AgentLedger is durable execution for .NET AI agents: it journals every model call and tool call of a run in PostgreSQL, so a run that a crash or a deployment cuts off resumes where it stopped, and a side effect that already happened is never repeated.

- **The libraries:** `AgentLedger.Common` (the contract), `AgentLedger.Core` (the engine), `AgentLedger.Hosting` (registration and the background resumer) and `AgentLedger.EntityFrameworkCore` (the PostgreSQL store). They ship as packages, so their public API is a promise to the hosts that use them.
- **The samples:** `AgentLedger.Samples.RefundAgent`, `AgentLedger.Samples.FakePayments` and `AgentLedger.Samples.Portal`, a Duende BFF with the React app in `ClientApp`. They show the libraries and run locally; they are not products.
- **The tests:** `AgentLedger.Core.Tests`, `AgentLedger.Core.IntegrationTests`, `AgentLedger.Samples.RefundAgent.Tests`, `AgentLedger.Samples.FakePayments.Tests`, `AgentLedger.Samples.Portal.Tests` and the Vitest tests of `ClientApp`. `AgentLedger.CommonTests` holds shared fakes and no tests.

The table in [CONTRIBUTING.md](CONTRIBUTING.md#projects) describes every project; [docs/DESIGN.md](docs/DESIGN.md) explains why it is split this way.

## Commands
The commands run from the repository root, in PowerShell.

```powershell
dotnet build AgentLedger.slnx
```

```powershell
./run-tests.ps1
./run-tests.ps1 -Configuration Release
```

```powershell
dotnet AgentLedger.Core.Tests/bin/Debug/net11.0/AgentLedger.Core.Tests.dll --filter-method "*ShouldRunEveryStepExactlyOnce"
```

```powershell
npm ci --prefix AgentLedger.Samples.Portal/ClientApp
npm run check --prefix AgentLedger.Samples.Portal/ClientApp
```

```powershell
./demo/crash-demo.ps1
docker compose down --volumes
```

- **Build and test:** `run-tests.ps1` builds the solution and runs every test project through the dotnet host, with a TRX report and a coverage file in `TestResults/<project>`. `run-tests.sh` does the same in Bash and takes the configuration as its argument: `bash run-tests.sh Release`.
- **One test:** after a build, a test project runs on its own through the dotnet host, and `--filter-method` or `--filter-class` with a wildcard picks the tests. The full run decides whether a change is done.
- **Integration tests:** they need Docker with Linux containers. Without it, `$env:AGENTLEDGER_SKIP_INTEGRATION_TESTS = "true"` reports them as skipped; only `true` or `1` skips them. The variable stays set in that shell, so remove it with `Remove-Item Env:AGENTLEDGER_SKIP_INTEGRATION_TESTS` before a run that must include them, and state a skipped run in the pull request instead of calling it green.
- **The React app:** it needs Node.js 24. `npm run check` runs the check of the generated API types, the type check, Vitest, ESLint, the Prettier check and the build, as CI does. The Playwright walkthrough in `ClientApp/e2e` is not part of the check or of CI: it needs the live demo IdentityServer and a person's sign-in.
- **The API types:** the build of the refund agent writes `ClientApp/openapi/refund-agent.json`, and `npm run generateApi` writes `src/api/generated/refundAgent.ts` from it. After a change of the API, commit both and edit neither by hand.
- **The crash demo:** the script starts the services it needs, makes the refund agent crash after a payment, starts it again, and fails unless the payment API holds exactly one charge. It signs in at Duende's public demo IdentityServer, so it needs the internet. `docker compose up --detach --build --wait` starts the whole stack, the portal included; `docker compose down --volumes` removes the services and the journal.
- **Migrations:** `dotnet tool restore` installs `dotnet-ef` from `.config/dotnet-tools.json`. Each project with a `DbContext` has a design-time factory, so `dotnet ef migrations add <Name> --project <project>` needs no running host.
- **The public API:** a pack compares the public API of each library with the release that `AgentLedgerApiBaseline` in `Directory.Build.props` names, but only when that release's packages are in `artifacts/baseline`. CI downloads them in the step "Download the packages of the baseline release"; a local pack without them skips the comparison without a word, so leave the API check to CI or download the packages the same way.

## Rules of the library
A change that breaks one of these rules is wrong, even when the tests pass.

- **Never repeat a side effect blindly:** a tool that is not safe to retry gets a started record before its call; after an interruption it is checked or reported as an unknown outcome, never called again. Never add a retry to a call that is not idempotent.
- **Explain every timeout:** a timeout value comes with a comment that says why the number fits.
- **Time and ids:** use `TimeProvider` and `Guid.CreateVersion7()`; `BannedSymbols.txt` rejects `DateTime.Now`, `DateTimeOffset.UtcNow`, `Guid.NewGuid()` and the rest outside the test projects.
- **Determinism:** workflow code between steps reads no clock, no random value and no I/O; `context.GetUtcNowAsync()` and `context.NewIdAsync()` record them as steps.
- **Outcomes and errors:**
  - A normal outcome is a closed record that is returned.
  - A failure that the library names throws `AgentLedgerException` with a code registered in `ErrorCodes.json`: `AGLC####-##` for a caller mistake, `AGLS####-##` for an internal failure. `ErrorCodesTests` fails when the code and the register disagree.
  - A failed step, an unknown tool outcome, a run that waits for an approval and a rejected tool call keep their own types: `StepFailedException`, `ToolOutcomeUnknownException`, `WorkflowSuspendedException` and `ToolRejectedException`. An invalid argument throws the standard `ArgumentException` types.
- **Telemetry:** spans and metrics carry no inputs, outputs or exception messages, and metrics carry no run id.
- **The public API:** a change that package validation reports is a breaking change. A deliberate break goes into a `CompatibilitySuppressions.xml` of its project, gets a "Breaking" line in the changelog and a reason in `docs/DESIGN.md`, and needs the owner's approval first.
- **No internals between packages:** a library uses only the public API of another one; `InternalsVisibleTo` is for test projects, and `PublicSurfaceTests` fails otherwise.
- **Dependencies:** every package version is pinned exactly, in its project file, or in `Directory.Build.props` for the banned API analyzer of every project. The libraries stay on the lowest versions that work ([docs/DESIGN.md](docs/DESIGN.md#18-tracing-the-refund-agent-sample-and-release-010) section 18), so a host is not forced onto newer packages; raising a version or adding a package in a library needs the owner's approval.

## Code style
`.editorconfig` and the analyzers enforce most of the style. A Debug build fails on any compiler, analyzer or code style warning, so build in Debug before every commit; a NuGet security advisory (NU1901 to NU1904) stays a warning and is fixed in its own change.

- **Layout:** projects sit flat at the root and are named `AgentLedger.<Part>`; test folders mirror the folders of the project under test.
- **C#:** file-scoped namespaces, `var`, Allman braces, block bodies for methods, primary constructors for services, collection expressions, switch expressions and patterns. Fields are `_camelCase`, static fields `s_camelCase`, constants PascalCase.
- **Async:** methods end in `Async`, and `CancellationToken cancellationToken = default` is the last parameter and is always passed on.
- **Options:** `public sealed` classes with documented defaults. The options of a library have settable properties, come from `services.Configure<T>(...)` and are checked at startup by an `IValidateOptions<T>`; a setter and not `init`, because the source generator of the configuration binder skips `init` without an error. A sample has `init` properties and binds them with a `SectionName` constant and `GetSection(...).Get<T>()`.
- **Registration:** grouped extension methods such as `AddAgentLedger()`, each ending in `return services;`.
- **Endpoints of the samples:** minimal APIs and one handler class per resource. Every endpoint that a sample answers itself has an XML comment with a `<response code>` for every status; the routes the portal forwards to the refund agent are the exception.
- **Logging:** `ILogger<T>` with structured templates, PascalCase placeholders and full sentences that end in a period.
- **Comments:** explain why, in full sentences. A comment that repeats the code is noise; a constant that is not obvious gets one line of justification.
- **The React app:** TypeScript with the strict ESLint rules of `eslint.config.js`, Prettier, MUI and TanStack Query. Every call to the BFF goes through `bffFetch`, which sends `X-CSRF: 1`.

## Tests
[README.Tests.md](README.Tests.md#conventions) holds the conventions of the .NET tests and [ClientApp/README.md](AgentLedger.Samples.Portal/ClientApp/README.md#tests) those of the React app. The ones that are easy to miss:

- **Names:** `Method_GivenCondition_ShouldOutcome` in .NET, `Subject_GivenCondition_ShouldOutcome` in the React app.
- **Shape:** a one-line comment above each test that says why the case matters, `// Arrange`, `// Act` and `// Assert`, the tests of one method in `#region <Method>`, and the helpers at the bottom.
- **Libraries:** xUnit v3, Shouldly, NSubstitute, `FakeTimeProvider` for anything with time, Testcontainers for PostgreSQL, and `TestContext.Current.CancellationToken` for every call that takes a token.
- **Bug fixes:** ship with a test that fails without the fix; run it once against the old code to see it fail.
- **Guarantees:** a change to the runner, the store, the leases or the tool calls needs a test that proves the guarantee, such as "every step runs exactly once" or "a payment whose answer was lost is checked, not charged again", not only a test of the happy path.

## Documentation
- **Voice:** impersonal, present tense, declarative, plain words. No marketing adjectives and no em dashes; exact numbers, identifiers in backticks, and a plain statement of what is not done. Bold lead-ins on bullets, prose for causes, tables for comparisons, commands in PowerShell blocks.
- **Where things go:** the overview and what the project demonstrates in `README.md`; using the library and running the samples in `docs/USAGE.md`; building, testing and the conventions in `CONTRIBUTING.md`; the portal tour in `docs/WALKTHROUGH.md`; every decision with its rejected alternatives in `docs/DESIGN.md`.
- **The changelog:** a change to the libraries, the samples, the build or the release gets an entry under `## vNext` in `CHANGELOG.md`, in its own commit; a fix of the documentation alone needs none. An entry is third person present ("Adds", "Fixes"), ends with the issue link, and carries its details as nested bullets.
- **Mermaid:** GitHub renders the diagrams of the Markdown files, and a diagram that does not parse shows an error instead. A semicolon ends a statement, so the text of a note or a message holds none. A flowchart from left to right grows wider than the column and is scaled down until it cannot be read, so a large one runs from top to bottom. Look at every changed diagram on the branch on GitHub before the merge; when that is not possible, list the diagram in "How this was verified" as not checked.
- **Pictures:** screenshots and GIFs live in `docs/images`. A picture of the user interface is renewed when the interface changes.

## Git and pull requests
- **Issues:** every piece of work has an issue, and its branch, its commits and its pull request name it. When a task names no issue, open one or ask the owner for its number; never invent a number. A milestone has one issue and usually one pull request; a release adds the release branch and the merge back into `develop`.
- **Branches:** `feature/<issue>-Short-Title-Case-Summary` from `develop`, with a pull request into `develop`. `main` holds the releases and changes only through a release branch, `release/x.y.z`.
- **Before every commit:** run `git branch --show-current`, because the checkout can change between commands, and read `git diff --cached --stat`.
- **Commits:**
  - Small and focused, typically 1 to 9 files.
  - The subject is imperative and capitalised, without a type prefix or a trailing period, says what changes in behaviour, and stays under about 72 characters.
  - The body explains cause and effect in prose wrapped at 72 characters, and its last line is the issue reference alone, such as `#24`.
  - The changelog goes in its own commit, usually "Update Changelog", and a version change in its own commit.
- **Pull requests:**
  - The title is `#<issue> <Imperative sentence-case summary>`.
  - The body follows `.github/pull_request_template.md` in full, with the checklist ticked honestly. "How this was verified" names the suites with their test counts, the manual steps with their results, and what was not checked and why.
  - Before the merge, an agent that did not write the change reviews the diff and questions its correctness, its design, the conventions and anything that leaks information from outside the project. The findings go to the owner, and only the fixes the owner approves are pushed.
  - The pull request is merged from the GitHub web UI with a merge commit, never squashed or rebased, once the approved fixes are pushed, CI is green on the last commit and the description matches the whole change. An agent merges only when the owner has handed it that step.
- **Protected branches:** `main` and `develop` take no direct push; a change that must land at once still goes through a pull request. Every job of `.github/workflows/ci.yml` must pass; the ruleset requires seven checks today: `ubuntu-24.04 / Debug`, `ubuntu-24.04 / Release`, `windows-2025 / Debug`, `windows-2025 / Release`, `Pack the libraries`, `Crash demo` and `Check the portal`.
- **Releases:** only the owner creates a `v*` tag, and the publish job waits for the owner's approval. An agent prepares the release branch and the changelog and stops there.
- **Attribution:** commits, pull requests, issues and code comments name no AI tool, assistant or co-author, and carry no generated-by lines; when a tool adds such a line on its own, remove it before the commit or the pull request. The README section "How this project is built" and this file say how the code is written. A review by another agent is "a second review".

## Decisions that belong to the owner
An agent brings these to the owner as options with a recommendation, and waits:

- the design of a public API, and any breaking change;
- a new package or a higher package version in a library, or a new service in the compose file;
- anything that changes a guarantee of the library, such as when a tool is called again;
- a decision that `docs/DESIGN.md` records, which changes only through a pull request that updates the document;
- the repository settings, the rulesets, the release environment and the secrets, which an agent never changes, even with the access to do so;
- tags and releases.

An agent decides on its own the names of private members, the structure of a test, the wording of a comment and a fix that restores a documented behaviour.

## Sign-ins and secrets
- **The demo users:** the portal signs in at Duende's public demo IdentityServer as alice or bob. An agent never types a password into a sign-in page: a person signs in in the browser, and the agent carries on from there.
- **Published demo values:** the repository holds only values that are public on purpose: the client secret of Duende's demo client `interactive.confidential`, the passwords of alice and bob at the demo IdentityServer, and the password of the local compose database. No real secret belongs in the repository, in a log or in a pull request.
- **Tokens stay on the server:** the portal's tokens live in the server-side session; never move a token into the React app, browser storage or a URL.

## Known pitfalls
Each item below caused rework or a wrong result.

- **Windows PowerShell 5.1:** it has no `&&`; chain with `;` or `if ($?) { }`. Do not redirect the stderr of a native command (`2>&1`, `*>&1`): Docker and git write progress to stderr, and PowerShell turns every line into an error.
- **Line endings:** `.gitattributes` normalises text files, keeps CRLF for `*.ps1` and `*.slnx` and LF for `*.sh`; `ClientApp/.gitattributes` keeps LF for every file of the React app, because the Prettier check fails on CRLF. A partial staging with a hand-built patch can drop lines silently, so stage whole files.
- **`dotnet ef`:** it needs the `runtimeconfig.json` of the project it loads. `AgentLedger.EntityFrameworkCore` keeps that file in `bin` and out of the package with the target `LeaveRuntimeConfigOutOfPackage`; turning off `GenerateRuntimeConfigurationFiles` breaks `dotnet ef`.
- **Hosts left running:** a `dotnet run` started for a check keeps its port and locks its `bin` folder; stop it when the check is done, and run `docker compose down` when the compose stack is no longer needed.
- **Windows CI:** the Windows runners cannot start Linux containers, so the Windows jobs skip the integration tests that need PostgreSQL; the check that the migrations match the model still runs there. A change to the store is proven by the Linux jobs or by a local run with Docker.
- **The demo IdentityServer:** the portal, the crash demo and its CI job depend on it. When it is down, they fail for a reason outside the change; say so instead of retrying blindly.
- **Mermaid:** see [Documentation](#documentation); a semicolon in a note and a wide flowchart both made a diagram unreadable on GitHub.

## Done means
- The change builds in Debug without a warning, and `./run-tests.ps1` passes, with the integration tests run or their skip stated.
- `npm run check` passes when `ClientApp` changed. The crash demo passes when the runner, the store, the refund agent, the payment API, a Dockerfile, the compose file or the demo script changed.
- The tests prove the behaviour, including the guarantee the change touches.
- `CHANGELOG.md`, the README, `docs/USAGE.md` and `docs/DESIGN.md` say what the code now does.
- The pull request follows the template, its description matches the whole change as of the last commit, and CI is green on that commit.
