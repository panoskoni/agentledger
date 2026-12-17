using AgentLedger.Core.Options;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace AgentLedger.Hosting.Options;

/// <summary>
/// Checks the options of the runner when the host starts, so a wrong value stops the start instead of
/// the first run.
/// </summary>
/// <param name="services">Tells whether an options object is registered the way 0.1.0 read it; <c>null</c> in a container that cannot tell.</param>
internal sealed class WorkflowRunnerOptionsValidator(IServiceProviderIsService? services = null) : IValidateOptions<WorkflowRunnerOptions>
{
    // A lease of a day or more would block the runs of a crashed host for that long. The usual cause
    // is a number without a unit in a configuration file: "30" reads as 30 days.
    private static readonly TimeSpan s_leaseLimit = TimeSpan.FromDays(1);

    public ValidateOptionsResult Validate(string? name, WorkflowRunnerOptions options)
    {
        List<string> failures = [.. UnreadOptions.Find<WorkflowRunnerOptions>(services)];

        if (options.Owner is not null && string.IsNullOrWhiteSpace(options.Owner))
        {
            failures.Add($"{nameof(options.Owner)} must not be blank; leave it out for a generated name.");
        }

        if (options.LeaseDuration <= TimeSpan.Zero || options.LeaseDuration >= s_leaseLimit)
        {
            failures.Add($"{nameof(options.LeaseDuration)} must be positive and below one day, but it is {options.LeaseDuration}; a number without a unit reads as days.");
        }
        else if (options.HeartbeatInterval <= TimeSpan.Zero || options.HeartbeatInterval > options.LeaseDuration / 2)
        {
            failures.Add($"{nameof(options.HeartbeatInterval)} must be positive and at most half of {nameof(options.LeaseDuration)}, which is {options.LeaseDuration}, but it is {options.HeartbeatInterval}.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
