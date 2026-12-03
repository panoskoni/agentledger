using AgentLedger.Common.Abstractions;
using AgentLedger.Common.Exceptions;
using AgentLedger.Core.Helpers;
using AgentLedger.Core.Options;
using AgentLedger.Core.Services;
using AgentLedger.Core.Stores;
using AgentLedger.Hosting.Models;
using AgentLedger.Hosting.Options;
using AgentLedger.Hosting.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace AgentLedger.Hosting.Extensions;

/// <summary>
/// Registers AgentLedger in a host's service collection.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Adds the services every AgentLedger host needs: the clock, the journal store, the workflow
    /// catalog and the runner.
    /// </summary>
    /// <remarks>
    /// - Registers <see cref="TimeProvider.System"/> only when the host has not registered a
    ///   <see cref="TimeProvider"/> yet, so a fake clock registered before this call is kept.
    /// - A fake clock registered after this call with <c>AddSingleton</c> or <c>Replace</c> is the
    ///   one that gets resolved, because the last registration wins. <c>TryAddSingleton</c> after
    ///   this call is skipped, and <c>IEnumerable&lt;TimeProvider&gt;</c> contains every clock that
    ///   was registered.
    /// - The journal store is the in-memory store unless the host registered another one first;
    ///   the in-memory store loses every run when the process ends.
    /// - Logging comes from the host when it registers it, as a generic host and a web host do;
    ///   without it the runner logs nothing.
    /// - The runner uses a <see cref="WorkflowRunnerOptions"/> the host registered, or the defaults.
    /// - A generic host checks the names of the registered workflows when it starts, so a
    ///   duplicated name fails the start with <c>AGLC0101-03</c>.
    /// </remarks>
    /// <param name="services">The host's service collection.</param>
    /// <returns>The same service collection, so calls can be chained.</returns>
    public static IServiceCollection AddAgentLedger(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IJournalStore, InMemoryJournalStore>();
        services.TryAddSingleton<IWorkflowCatalog, ServiceProviderWorkflowCatalog>();
        services.TryAddSingleton<WorkflowRunner>();
        services.TryAddSingleton<IWorkflowRunner>(provider => provider.GetRequiredService<WorkflowRunner>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, WorkflowCatalogValidator>());

        return services;
    }

    /// <summary>
    /// Adds the background resumer, which picks up the runs that need a host on a timer: runs whose
    /// host crashed, enqueued, decided or settled runs, and waiting runs whose deadline passed.
    /// </summary>
    /// <remarks>
    /// - The resumer needs <see cref="AddAgentLedger"/> and a generic host or a web host, which
    ///   starts and stops it.
    /// - With the in-memory store it resumes only the runs of this process; with the PostgreSQL
    ///   store every host that shares the database can take over the runs of a host that crashed.
    /// </remarks>
    /// <param name="services">The host's service collection.</param>
    /// <param name="options">How often the resumer looks and how many runs it executes at once; <c>null</c> for the defaults.</param>
    /// <returns>The same service collection, so calls can be chained.</returns>
    public static IServiceCollection AddAgentLedgerResumer(this IServiceCollection services, ResumerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var resumerOptions = options ?? new ResumerOptions();
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(resumerOptions.PollInterval, TimeSpan.Zero, nameof(options));
        ArgumentOutOfRangeException.ThrowIfLessThan(resumerOptions.MaxRunsPerPoll, 1, nameof(options));
        ArgumentOutOfRangeException.ThrowIfLessThan(resumerOptions.MaxConcurrentRuns, 1, nameof(options));

        services.TryAddSingleton(resumerOptions);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, WorkflowResumer>());

        return services;
    }

    /// <summary>
    /// Registers a workflow, so its runs can be started and resumed by name.
    /// </summary>
    /// <remarks>
    /// - Every resume creates the workflow in a new service scope and disposes the scope when the
    ///   execution ends, so a workflow can depend on scoped services such as a <c>DbContext</c>.
    /// - The workflow is registered as a transient service. A class that the host registered before
    ///   this call keeps its own lifetime; a singleton or scoped workflow would share its fields
    ///   between runs, so keep workflows transient.
    /// - The catalog creates every registered workflow once, on first use, to learn its name, and
    ///   fails with <c>AGLC0101-03</c> when two workflows share a name.
    /// </remarks>
    /// <typeparam name="TWorkflow">A class that implements <see cref="IWorkflow{TInput, TOutput}"/>.</typeparam>
    /// <param name="services">The host's service collection.</param>
    /// <returns>The same service collection, so calls can be chained.</returns>
    /// <exception cref="AgentLedgerException">
    /// <c>AGLC0101-02</c> when <typeparamref name="TWorkflow"/> does not implement
    /// <see cref="IWorkflow{TInput, TOutput}"/> exactly once.
    /// </exception>
    public static IServiceCollection AddAgentLedgerWorkflow<TWorkflow>(this IServiceCollection services)
        where TWorkflow : class
    {
        ArgumentNullException.ThrowIfNull(services);

        WorkflowTypes.GetWorkflowInterface(typeof(TWorkflow));

        services.TryAddTransient<TWorkflow>();
        services.AddSingleton(new WorkflowRegistration(typeof(TWorkflow)));

        return services;
    }
}
