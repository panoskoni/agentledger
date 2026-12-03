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
    ///   <see cref="TimeProvider"/> yet, so a fake clock registered before this call is kept.
    /// - A fake clock registered after this call with <c>AddSingleton</c> or <c>Replace</c> is the
    ///   one that gets resolved, because the last registration wins. <c>TryAddSingleton</c> after
    ///   this call is skipped, and <c>IEnumerable&lt;TimeProvider&gt;</c> contains every clock that
    ///   was registered.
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
