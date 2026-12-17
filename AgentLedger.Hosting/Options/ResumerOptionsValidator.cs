using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace AgentLedger.Hosting.Options;

/// <summary>
/// Checks the options of the resumer when the host starts.
/// </summary>
/// <param name="services">Tells whether an options object is registered the way 0.1.0 read it; <c>null</c> in a container that cannot tell.</param>
internal sealed class ResumerOptionsValidator(IServiceProviderIsService? services = null) : IValidateOptions<ResumerOptions>
{
    // A resumer that looks once a day or less leaves enqueued runs lying. The usual cause is a number
    // without a unit in a configuration file: "10" reads as 10 days.
    private static readonly TimeSpan s_pollLimit = TimeSpan.FromDays(1);

    public ValidateOptionsResult Validate(string? name, ResumerOptions options)
    {
        List<string> failures = [.. UnreadOptions.Find<ResumerOptions>(services)];

        if (options.PollInterval <= TimeSpan.Zero || options.PollInterval >= s_pollLimit)
        {
            failures.Add($"{nameof(options.PollInterval)} must be positive and below one day, but it is {options.PollInterval}; a number without a unit reads as days.");
        }

        if (options.MaxRunsPerPoll < 1)
        {
            failures.Add($"{nameof(options.MaxRunsPerPoll)} must be at least 1, but it is {options.MaxRunsPerPoll}.");
        }

        if (options.MaxConcurrentRuns < 1)
        {
            failures.Add($"{nameof(options.MaxConcurrentRuns)} must be at least 1, but it is {options.MaxConcurrentRuns}.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
