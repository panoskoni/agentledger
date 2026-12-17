namespace AgentLedger.Samples.FakePayments.Options;

/// <summary>
/// How often the fake payment API answers too late, how late, and for which orders it stays silent.
/// </summary>
public sealed class FakePaymentsOptions
{
    public const string SectionName = "FakePayments";

    /// <summary>
    /// The share of charges that are recorded but answered too late, between 0 and 1. 0.3 by default.
    /// </summary>
    // Often enough that a few refunds show the check of an unknown outcome, rarely enough that most
    // refunds show the plain path.
    public double LateAnswerProbability { get; init; } = 0.3;

    /// <summary>
    /// How long a late answer waits after the charge was recorded. 15 seconds by default.
    /// </summary>
    // Longer than the 5-second timeout of the refund agent's payment tool, so the agent gives up
    // on the answer of a charge that took effect, which is the case the check exists for.
    public TimeSpan LateAnswerDelay { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Orders whose charges are always answered on time. The compose file names the order of the
    /// crash demo, so the agent always gets the answer it crashes after.
    /// </summary>
    public string[] OnTimeOrders { get; init; } = [];

    /// <summary>
    /// Orders whose charges are always answered late and cannot be looked up during
    /// <see cref="LookupOutage"/>, also when <see cref="OnTimeOrders"/> names them. The payment of such
    /// an order took effect, and the refund agent cannot find that out, so its outcome stays unknown
    /// until a person settles it. The compose file names <c>order-1004</c>.
    /// </summary>
    public string[] UnansweredOrders { get; init; } = [];

    /// <summary>
    /// How long after a charge of <see cref="UnansweredOrders"/> every lookup that would return it is
    /// answered with 503. 60 seconds by default.
    /// </summary>
    // The refund agent gives up after about 10 seconds, 5 for the charge and the rest for its checks,
    // so a minute leaves room for a slow machine and is over soon enough for whoever settles it.
    public TimeSpan LookupOutage { get; init; } = TimeSpan.FromSeconds(60);
}
