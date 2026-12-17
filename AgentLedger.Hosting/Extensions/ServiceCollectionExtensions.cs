using System.Diagnostics.Metrics;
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
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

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
    /// - <c>services.Configure&lt;WorkflowRunnerOptions&gt;(...)</c>, before or after this call, changes
    ///   the lease settings of the runner.
    /// - A generic host checks the options and the names of the registered workflows when it starts:
    ///   a wrong value fails the start with an <see cref="OptionsValidationException"/>, and a
    ///   duplicated name with <c>AGLC0101-03</c>.
    /// </remarks>
    /// <param name="services">The host's service collection.</param>
    /// <returns>The same service collection, so calls can be chained.</returns>
    public static IServiceCollection AddAgentLedger(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IJournalStore, InMemoryJournalStore>();
        services.TryAddSingleton<IWorkflowCatalog, ServiceProviderWorkflowCatalog>();
        services.AddOptions<WorkflowRunnerOptions>().ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<WorkflowRunnerOptions>, WorkflowRunnerOptionsValidator>());
        services.TryAddSingleton(CreateRunner);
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
    /// - <c>services.Configure&lt;ResumerOptions&gt;(...)</c>, before or after this call, changes how often
    ///   it looks and how many runs it executes at once. A wrong value fails the start of the host
    ///   with an <see cref="OptionsValidationException"/>.
    /// </remarks>
    /// <param name="services">The host's service collection.</param>
    /// <returns>The same service collection, so calls can be chained.</returns>
    public static IServiceCollection AddAgentLedgerResumer(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddOptions<ResumerOptions>().ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<ResumerOptions>, ResumerOptionsValidator>());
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

    // Built here, because the constructor takes the options themselves: a runner also works without a
    // host, and AgentLedger.Core should not ask such a caller for an IOptions.
    private static WorkflowRunner CreateRunner(IServiceProvider services)
    {
        return new WorkflowRunner(
            services.GetRequiredService<IJournalStore>(),
            services.GetRequiredService<IWorkflowCatalog>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetService<ILogger<WorkflowRunner>>(),
            services.GetRequiredService<IOptions<WorkflowRunnerOptions>>().Value,
            services.GetService<IMeterFactory>());
    }
}
