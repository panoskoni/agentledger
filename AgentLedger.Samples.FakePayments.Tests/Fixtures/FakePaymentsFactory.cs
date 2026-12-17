using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AgentLedger.Samples.FakePayments.Tests.Fixtures;

/// <summary>
/// The fake payment API in the test process, on a fake clock.
/// </summary>
/// <param name="lateAnswerProbability">
/// The share of charges that are answered late. Only 0 and 1 make sense in a test, because anything
/// between them is decided by chance.
/// </param>
internal sealed class FakePaymentsFactory(int lateAnswerProbability) : WebApplicationFactory<Program>
{
    private static readonly DateTimeOffset s_startTime = new(2026, 12, 17, 9, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// An order the API is configured to answer on time, like the one of the crash demo.
    /// </summary>
    public const string OnTimeOrderId = "order-1002";

    /// <summary>
    /// An order the API is configured to leave without an answer, like the one of the settlement demo.
    /// </summary>
    public const string UnansweredOrderId = "order-1004";

    public SignallingTimeProvider TimeProvider { get; } = new(s_startTime);

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // Over the level of appsettings.json, so the output of a test run shows only what went wrong.
        builder.UseSetting("Logging:LogLevel:Default", nameof(LogLevel.Warning));

        // Through the keys compose and appsettings.json set, so a renamed key or a broken binding
        // fails the tests. The delay stays the one of appsettings.json, the outage the default.
        builder.UseSetting("FakePayments:LateAnswerProbability", $"{lateAnswerProbability}");
        builder.UseSetting("FakePayments:OnTimeOrders:0", OnTimeOrderId);
        builder.UseSetting("FakePayments:UnansweredOrders:0", UnansweredOrderId);
        builder.ConfigureTestServices(services => services.AddSingleton<TimeProvider>(TimeProvider));
    }
}
