namespace AgentLedger.CommonTests.Tools;

/// <summary>
/// How <see cref="FakePaymentTool"/> fails, the way a payment API fails.
/// </summary>
public enum PaymentFailure
{
    /// <summary>
    /// The charge goes through and the answer arrives.
    /// </summary>
    None,

    /// <summary>
    /// The API declines the charge with a 4xx answer.
    /// </summary>
    Reject,

    /// <summary>
    /// The request never reaches the API, and the client times out.
    /// </summary>
    TimeOutBeforeCharging,

    /// <summary>
    /// The API charges the card, and the answer is lost on the way back.
    /// </summary>
    TimeOutAfterCharging,

    /// <summary>
    /// The API never answers; only the timeout of the budget ends the call.
    /// </summary>
    Hang,

    /// <summary>
    /// The API charges the card and then never answers; only the timeout of the budget ends the
    /// call.
    /// </summary>
    HangAfterCharging
}
