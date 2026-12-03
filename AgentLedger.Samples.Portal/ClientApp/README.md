# Refund portal (client app)

The React app of `AgentLedger.Samples.Portal`. It talks only to the BFF host on its own origin:
the BFF keeps the tokens on the server, and the app sends the session cookie and the `X-CSRF: 1`
header with every call to `/bff` and `/api`.

## Pages

| Path              | What it shows                                                                                             |
| ----------------- | --------------------------------------------------------------------------------------------------------- |
| `/`               | What AgentLedger does, the public counts of the latest refunds and the sign-in.                           |
| `/refunds`        | The refunds of the signed-in user and the form to file a new one, with the three demo orders as examples. |
| `/refunds/:runId` | The status, result and steps of one refund; it polls every 2 seconds while the run is running or waiting. |
| `/approvals`      | The refunds that wait for an approval, for approvers only.                                                |

## Scripts

Node 24 is required.

```powershell
npm ci
npm run dev     # Vite on http://localhost:5173, forwarding /bff, /api and the sign-in callbacks to the BFF on 8082
npm run check   # typecheck, tests, lint, format check and build
npm run format  # formats the sources and sorts the imports
```

`dotnet run` in `AgentLedger.Samples.Portal` starts the dev server on its own.

## Tests

- The component tests run on Vitest with Testing Library, and MSW answers the BFF calls. They live
  next to the code they cover; `src/test` holds the server, the fixtures and the render helper.
- Name a test `Subject_GivenCondition_ShouldOutcome`, with a one-line comment above it that says
  why the case matters, and mark the `// Arrange`, `// Act` and `// Assert` sections.

## Walkthrough

`e2e/demo.spec.ts` drives the live system with Playwright and records a video: Alice files the
refunds of order-1001 and order-1003, Bob approves the second one, and Alice sees it completed.
It is not part of `check`. Start the system, then:

```powershell
npx playwright install chromium
$env:DEMO_USER_ALICE = '...'; $env:DEMO_PASSWORD_ALICE = '...'
$env:DEMO_USER_BOB = '...'; $env:DEMO_PASSWORD_BOB = '...'
npm run e2e
```

`PORTAL_URL` (default `http://localhost:8082`) and `DEMO_SLOW_MO` (milliseconds, default 400)
change the target and the pace. The videos land in `test-results`.
