using AgentLedger.Common.Abstractions;
using AgentLedger.Core.Services;
using Microsoft.Extensions.Hosting;

namespace AgentLedger.Hosting.Services;

/// <summary>
/// Makes the catalog learn the names of the registered workflows when the host starts, so two
/// workflows with one name fail the start with <c>AGLC0101-03</c> instead of the first resume.
/// </summary>
internal sealed class WorkflowCatalogValidator : IHostedService
{
    // A name no workflow can have, because step and workflow names starting with this prefix are
    // reserved; looking it up makes the catalog map every registered workflow first.
    private const string ProbeName = "agentledger:startup-check";

    private readonly IWorkflowCatalog _catalog;

    /// <param name="catalog">The catalog to check.</param>
    /// <param name="runner">Not used. Asking for it makes the container build the runner and its store at startup, so a host without a resumer that misses a part of the store, such as its data source, fails here and not at its first request.</param>
    public WorkflowCatalogValidator(IWorkflowCatalog catalog, WorkflowRunner runner)
    {
        ArgumentNullException.ThrowIfNull(runner);

        _catalog = catalog;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await _catalog.FindWorkflowTypeAsync(ProbeName, cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }
}
