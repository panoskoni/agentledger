using AgentLedger.Common.Abstractions;
using AgentLedger.CommonTests.Fakes;
using AgentLedger.CommonTests.Workflows;
using AgentLedger.Core.Options;
using AgentLedger.Hosting.Extensions;
using AgentLedger.Hosting.Options;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace AgentLedger.Core.Tests.Hosting.Options;

// The options of the runner and the resumer in a generic host, which is where the checks at startup
// run. The sections are bound by the source generator, as in a host that is trimmed.
public class HostOptionsTests
{
    private const string RunnerSection = "AgentLedger:Runner";
    private const string ResumerSection = "AgentLedger:Resumer";

    private static readonly DateTimeOffset s_startTime = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);

    // Every call passes the test's token, so a cancelled test run stops quickly.
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    #region Configure

    // A property that the binder skips keeps its default without an error, so a host would believe in
    // a setting that does nothing. Every property is checked, also one that is added later.
    [Fact]
    public void Configure_GivenASectionWithEveryRunnerOption_ShouldBindAllOfThem()
    {
        // Arrange
        using var host = CreateHost(new()
        {
            [$"{RunnerSection}:Owner"] = "host-a",
            [$"{RunnerSection}:LeaseDuration"] = "00:01:00",
            [$"{RunnerSection}:HeartbeatInterval"] = "00:00:20"
        });

        // Act
        var options = host.Services.GetRequiredService<IOptions<WorkflowRunnerOptions>>().Value;

        // Assert
        options.Owner.ShouldBe("host-a");
        options.LeaseDuration.ShouldBe(TimeSpan.FromMinutes(1));
        options.HeartbeatInterval.ShouldBe(TimeSpan.FromSeconds(20));
        typeof(WorkflowRunnerOptions).GetProperties().Length.ShouldBe(3);
    }

    // The same for the resumer.
    [Fact]
    public void Configure_GivenASectionWithEveryResumerOption_ShouldBindAllOfThem()
    {
        // Arrange
        using var host = CreateHost(new()
        {
            [$"{ResumerSection}:PollInterval"] = "00:00:05",
            [$"{ResumerSection}:MaxRunsPerPoll"] = "7",
            [$"{ResumerSection}:MaxConcurrentRuns"] = "8"
        });

        // Act
        var options = host.Services.GetRequiredService<IOptions<ResumerOptions>>().Value;

        // Assert
        options.PollInterval.ShouldBe(TimeSpan.FromSeconds(5));
        options.MaxRunsPerPoll.ShouldBe(7);
        options.MaxConcurrentRuns.ShouldBe(8);
        typeof(ResumerOptions).GetProperties().Length.ShouldBe(3);
    }

    // Bound options are worth nothing when the runner does not use them; the lease in the store shows
    // whose they are.
    [Fact]
    public async Task Configure_GivenRunnerOptions_ShouldReachTheLeasesOfTheRunner()
    {
        // Arrange
        using var host = CreateHost(new() { [$"{RunnerSection}:Owner"] = "host-a", [$"{RunnerSection}:LeaseDuration"] = "00:02:00" });
        var runner = host.Services.GetRequiredService<Core.Services.WorkflowRunner>();
        await runner.EnqueueAsync(host.Services.GetRequiredService<CountingWorkflow>(), 1, TestToken);
        var before = TimeProvider.System.GetUtcNow();

        // Act
        var lease = (await runner.ClaimRunsAsync(maxCount: 1, TestToken)).ShouldHaveSingleItem();

        // Assert
        lease.Owner.ShouldBe("host-a");
        lease.ExpiresAt.ShouldBeInRange(before.AddMinutes(2), before.AddMinutes(3));
    }

    #endregion

    #region Start

    // A wrong value must stop the start and say what is wrong. Found later, it would show as runs that
    // nobody executes. "30" is the mistake a configuration file invites: it reads as 30 days.
    [Theory]
    [InlineData($"{RunnerSection}:Owner", " ", nameof(WorkflowRunnerOptions.Owner))]
    [InlineData($"{RunnerSection}:LeaseDuration", "30", nameof(WorkflowRunnerOptions.LeaseDuration))]
    [InlineData($"{RunnerSection}:LeaseDuration", "00:00:00", nameof(WorkflowRunnerOptions.LeaseDuration))]
    [InlineData($"{RunnerSection}:HeartbeatInterval", "00:00:16", nameof(WorkflowRunnerOptions.HeartbeatInterval))]
    [InlineData($"{RunnerSection}:HeartbeatInterval", "00:00:00", nameof(WorkflowRunnerOptions.HeartbeatInterval))]
    [InlineData($"{ResumerSection}:PollInterval", "10", nameof(ResumerOptions.PollInterval))]
    [InlineData($"{ResumerSection}:PollInterval", "00:00:00", nameof(ResumerOptions.PollInterval))]
    [InlineData($"{ResumerSection}:MaxRunsPerPoll", "0", nameof(ResumerOptions.MaxRunsPerPoll))]
    [InlineData($"{ResumerSection}:MaxConcurrentRuns", "0", nameof(ResumerOptions.MaxConcurrentRuns))]
    public async Task Start_GivenAnOptionOutOfRange_ShouldFail(string key, string value, string option)
    {
        // Arrange
        using var host = CreateHost(new() { [key] = value });

        // Act
        var exception = await Should.ThrowAsync<OptionsValidationException>(() => host.StartAsync(TestToken));

        // Assert
        exception.Failures.ShouldHaveSingleItem().ShouldStartWith(option);
    }

    // 0.1.0 read its options from a service of their type. Such a registration still compiles, and a
    // host that is upgraded would run with the defaults without a word.
    [Fact]
    public async Task Start_GivenRunnerOptionsRegisteredTheOldWay_ShouldFail()
    {
        // Arrange
        using var host = CreateHost([], services => services.AddSingleton(new WorkflowRunnerOptions { Owner = "host-a" }));

        // Act
        var exception = await Should.ThrowAsync<OptionsValidationException>(() => host.StartAsync(TestToken));

        // Assert
        exception.Message.ShouldContain("services.Configure<WorkflowRunnerOptions>(...)");
    }

    // The same for the options of the resumer, of which 0.1.0 kept an instance that was registered
    // first.
    [Fact]
    public async Task Start_GivenResumerOptionsRegisteredTheOldWay_ShouldFail()
    {
        // Arrange
        using var host = CreateHost([], services => services.AddSingleton(new ResumerOptions { MaxConcurrentRuns = 1 }));

        // Act
        var exception = await Should.ThrowAsync<OptionsValidationException>(() => host.StartAsync(TestToken));

        // Assert
        exception.Message.ShouldContain("services.Configure<ResumerOptions>(...)");
    }

    // A host that changes nothing must start, and its resumer must execute an enqueued run.
    [Fact]
    public async Task Start_GivenNoOptions_ShouldStartWithTheDefaults()
    {
        // Arrange
        using var host = CreateHost([]);
        var runner = host.Services.GetRequiredService<IWorkflowRunner>();
        var runId = await runner.EnqueueAsync(host.Services.GetRequiredService<CountingWorkflow>(), 2, Guid.CreateVersion7(s_startTime), TestToken);

        // Act
        await host.StartAsync(TestToken);
        for (var attempt = 0; attempt < 500 && (await runner.GetRunAsync(runId, TestToken))?.OutputJson is null; attempt++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20), TestToken);
        }

        await host.StopAsync(TestToken);

        // Assert
        (await runner.GetRunAsync(runId, TestToken)).ShouldNotBeNull().OutputJson.ShouldBe("3");
    }

    #endregion

    // A host without the files and variables of the machine, with AgentLedger and its resumer and the
    // sections bound as the documentation shows.
    private static IHost CreateHost(Dictionary<string, string?> settings, Action<IServiceCollection>? configure = null)
    {
        var builder = new HostApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(settings);
        configure?.Invoke(builder.Services);
        builder.Services.AddSingleton(new StepCounter());
        builder.Services.AddSingleton(CrashPlan.Never);
        builder.Services.Configure<WorkflowRunnerOptions>(builder.Configuration.GetSection(RunnerSection));
        builder.Services.Configure<ResumerOptions>(builder.Configuration.GetSection(ResumerSection));
        builder.Services.AddAgentLedger();
        builder.Services.AddAgentLedgerResumer();
        builder.Services.AddAgentLedgerWorkflow<CountingWorkflow>();

        return builder.Build();
    }
}
