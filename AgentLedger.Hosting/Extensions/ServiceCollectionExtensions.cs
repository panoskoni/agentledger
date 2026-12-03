using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AgentLedger.Hosting.Extensions;

/// <summary>
/// Registers AgentLedger in a host's service collection.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Adds the services every AgentLedger host needs.
    /// </summary>
    /// <remarks>
    /// - Registers <see cref="TimeProvider.System"/> only when the host has not registered a
    ///   <see cref="TimeProvider"/> yet. A test that registers a fake clock after this call still
    ///   wins, because the last registration is the one that gets resolved.
    /// - The journal, the runner and the resumer are added here by later milestones.
    /// </remarks>
    /// <param name="services">The host's service collection.</param>
    /// <returns>The same service collection, so calls can be chained.</returns>
    public static IServiceCollection AddAgentLedger(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton(TimeProvider.System);

        return services;
    }
}
