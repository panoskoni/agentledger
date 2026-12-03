namespace AgentLedger.Common.Models;

/// <summary>
/// How often a call may be tried, how long each attempt may take and how long to wait between two
/// attempts.
/// </summary>
/// <remarks>
/// - <see cref="MaxAttempts"/> counts the first attempt, so 1 means that a failed call is not
///   retried.
/// - The wait grows exponentially from <see cref="BaseDelay"/>, with random jitter, so runs that
///   fail together do not retry together.
/// - The timeout applies to every attempt. It cancels the token of the call and ends the wait for
///   it, also when the call ignores its token; such a call keeps running in the background.
/// - The timeout must be between 10 milliseconds and 1 day, and the delay between 0 and 1 day.
/// </remarks>
/// <param name="MaxAttempts">The number of attempts, including the first one.</param>
/// <param name="AttemptTimeout">How long one attempt may take.</param>
/// <param name="BaseDelay">The wait before the first retry; every further retry waits about twice as long.</param>
public sealed record RetryBudget(int MaxAttempts, TimeSpan AttemptTimeout, TimeSpan BaseDelay)
{
    /// <summary>
    /// The budget of a model call: 3 attempts of up to 100 seconds, the first retry after about 2
    /// seconds.
    /// </summary>
    // 100 seconds is the default timeout of HttpClient, so the library never cuts a long completion
    // of a large model shorter than the client itself would. 2 seconds is enough for most rate
    // limits of model providers to clear.
    public static RetryBudget ModelCall { get; } = new(MaxAttempts: 3, AttemptTimeout: TimeSpan.FromSeconds(100), BaseDelay: TimeSpan.FromSeconds(2));

    /// <summary>
    /// The budget of a tool that is safe to retry: 3 attempts of up to 30 seconds, the first retry
    /// after about 1 second.
    /// </summary>
    // 30 seconds is far longer than a healthy read or deduplicated write takes, so a call that
    // reaches it hangs and is better tried again.
    public static RetryBudget SafeToRetryTool { get; } = new(MaxAttempts: 3, AttemptTimeout: TimeSpan.FromSeconds(30), BaseDelay: TimeSpan.FromSeconds(1));

    /// <summary>
    /// The budget of a tool that is not safe to retry: one attempt of up to 30 seconds.
    /// </summary>
    // One attempt, because the call must not be repeated. 30 seconds is long enough for a payment
    // API, whose slowest calls take a few seconds, and short enough that a call that hangs becomes
    // an unknown outcome while the run is still being watched.
    public static RetryBudget SingleAttempt { get; } = new(MaxAttempts: 1, AttemptTimeout: TimeSpan.FromSeconds(30), BaseDelay: TimeSpan.Zero);

    /// <summary>
    /// The budget of a check: 3 attempts of up to 10 seconds, the first retry after about 1 second.
    /// </summary>
    // A check is a read, so it is retried. 10 seconds is ample for one lookup by idempotency key.
    public static RetryBudget Check { get; } = new(MaxAttempts: 3, AttemptTimeout: TimeSpan.FromSeconds(10), BaseDelay: TimeSpan.FromSeconds(1));
}
