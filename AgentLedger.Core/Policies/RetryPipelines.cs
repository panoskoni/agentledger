using AgentLedger.Common.Constants;
using AgentLedger.Common.Exceptions;
using AgentLedger.Common.Models;
using AgentLedger.Core.Diagnostics;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.Retry;

namespace AgentLedger.Core.Policies;

/// <summary>
/// Builds the Polly pipeline of a retry budget: retries with an exponential, jittered wait around a
/// timeout for every attempt.
/// </summary>
internal static class RetryPipelines
{
    // The limits Polly sets for a timeout and a delay; a budget outside them is refused with its own
    // code before it reaches Polly, which would throw a validation exception instead.
    private static readonly TimeSpan s_minimumTimeout = TimeSpan.FromMilliseconds(10);
    private static readonly TimeSpan s_maximumDuration = TimeSpan.FromDays(1);

    /// <exception cref="AgentLedgerException"><c>AGLC0401-01</c> when the budget cannot be applied.</exception>
    public static void Validate(RetryBudget? budget, string description)
    {
        if (budget is null
            || budget.MaxAttempts < 1
            || budget.AttemptTimeout < s_minimumTimeout
            || budget.AttemptTimeout > s_maximumDuration
            || budget.BaseDelay < TimeSpan.Zero
            || budget.BaseDelay > s_maximumDuration)
        {
            throw new AgentLedgerException(
                ErrorCodes.ToolPolicyInvalid,
                $"{description} cannot be applied: it needs at least one attempt, a timeout between 10 milliseconds and 1 day and a delay between 0 and 1 day, but it is {budget?.ToString() ?? "missing"}.");
        }
    }

    /// <param name="budget">A budget that passed <see cref="Validate"/>.</param>
    /// <param name="timeProvider">The clock of the waits and timeouts, so tests can use a fake one.</param>
    /// <param name="shouldRetry">Whether a failed attempt may be tried again; an attempt stopped by its caller never is.</param>
    /// <param name="logger">Logs every failed attempt that is retried.</param>
    /// <param name="description">What is tried, for the log, for example "step 'charge' of run ...".</param>
    public static ResiliencePipeline Create(RetryBudget budget, TimeProvider timeProvider, Func<Exception, bool> shouldRetry, ILogger logger, string description)
    {
        var builder = new ResiliencePipelineBuilder { TimeProvider = timeProvider };
        if (budget.MaxAttempts > 1)
        {
            builder.AddRetry(new RetryStrategyOptions
            {
                MaxRetryAttempts = budget.MaxAttempts - 1,
                Delay = budget.BaseDelay,
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                ShouldHandle = arguments => ValueTask.FromResult(
                    arguments.Outcome.Exception is { } exception
                    && !arguments.Context.CancellationToken.IsCancellationRequested
                    && shouldRetry(exception)),
                OnRetry = arguments =>
                {
                    RunTelemetry.AddRetryEvent(arguments.AttemptNumber + 1, arguments.Outcome.Exception, arguments.RetryDelay);
                    logger.LogWarning(
                        arguments.Outcome.Exception,
                        "Attempt {Attempt} of {Description} failed; the next attempt starts in {Delay}.",
                        arguments.AttemptNumber + 1,
                        description,
                        arguments.RetryDelay);
                    return ValueTask.CompletedTask;
                }
            });
        }

        return builder.AddTimeout(budget.AttemptTimeout).Build();
    }
}
