using AgentLedger.Common.Abstractions;
using Microsoft.Extensions.Hosting;

namespace AgentLedger.Hosting.Services;

/// <summary>
/// Makes the catalog learn the names of the registered workflows when the host starts, so two
/// workflows with one name fail the start with <c>AGLC0101-03</c> instead of the first resume.
/// </summary>
internal sealed class WorkflowCatalogValidator(IWorkflowCatalog catalog) : IHostedService
{
    // A name no workflow can have, because step and workflow names starting with this prefix are
    // reserved; looking it up makes the catalog map every registered workflow first.
    private const string ProbeName = "agentledger:startup-check";

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await catalog.FindWorkflowTypeAsync(ProbeName, cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }
}
