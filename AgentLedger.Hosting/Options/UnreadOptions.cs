using Microsoft.Extensions.DependencyInjection;

namespace AgentLedger.Hosting.Options;

/// <summary>
/// Finds options that are registered as a service, where nothing reads them.
/// </summary>
/// <remarks>
/// Version 0.1.0 read its options from such a registration. It still compiles, so without this check
/// a host that is upgraded would run with the defaults and nobody would notice. It can go in 0.3.0.
/// </remarks>
internal static class UnreadOptions
{
    /// <summary>
    /// The failure to report when <typeparamref name="TOptions"/> itself is a service; none otherwise.
    /// </summary>
    public static IEnumerable<string> Find<TOptions>(IServiceProviderIsService? services)
    {
        var name = typeof(TOptions).Name;

        return services?.IsService(typeof(TOptions)) is true
            ? [$"{name} is registered as a service, which AgentLedger 0.1.0 read and this version does not. Replace the registration with services.Configure<{name}>(...)."]
            : [];
    }
}
