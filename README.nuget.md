# AgentLedger

AgentLedger records every step of an AI agent workflow in a journal, so a run that stops halfway (a crash, a deployment, a timeout) resumes where it stopped instead of starting again. Model calls and tool calls are steps like any other: a finished step is never executed again, and a step that was interrupted in the middle of a call that is not safe to repeat is checked instead of called a second time. The library targets .NET 11; version 0.1.0 targets .NET 10.

The 0.x versions are previews: the API can change between minor versions. Give all AgentLedger packages the same version; packages of 0.1.0 do not run together with later ones.

## Packages
- `AgentLedger.Common`: the contract. Tool authors and store implementers reference only this package.
- `AgentLedger.Core`: the engine, the in-memory store, and the traces and metrics.
- `AgentLedger.Hosting`: registration in a .NET host and the background resumer.
- `AgentLedger.EntityFrameworkCore`: the PostgreSQL store.

## Getting started
A workflow is a class whose side effects run in named steps:

```csharp
public class OrderConfirmationWorkflow(IOrderService orders, IMailService mail) : IWorkflow<Guid, string>
{
    public string Name => "order-confirmation";

    public async Task<string> RunAsync(IWorkflowContext context, Guid orderId, CancellationToken cancellationToken = default)
    {
        var order = await context.StepAsync("look-up-order", token => orders.GetAsync(orderId, token), cancellationToken);
        await context.StepAsync("send-confirmation", token => mail.SendConfirmationAsync(order, token), cancellationToken);

        return order.Number;
    }
}
```

The host registers AgentLedger, the PostgreSQL store, the resumer and the workflow:

```csharp
services.AddAgentLedger();
services.AddAgentLedgerPostgreSql(connectionString);
services.AddAgentLedgerResumer();
services.AddAgentLedgerWorkflow<OrderConfirmationWorkflow>();
```

The usage guide of the repository covers installation, tools and their safety rules, model calls, approvals, telemetry and the refund agent sample with its crash demo: https://github.com/panoskoni/agentledger/blob/develop/docs/USAGE.md
