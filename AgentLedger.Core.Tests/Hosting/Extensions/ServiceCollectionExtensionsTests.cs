using System.Diagnostics.Metrics;
using AgentLedger.Common.Abstractions;
using AgentLedger.Common.Constants;
using AgentLedger.Common.Exceptions;
using AgentLedger.Common.Models;
using AgentLedger.CommonTests.Fakes;
using AgentLedger.CommonTests.Workflows;
using AgentLedger.Core.Services;
using AgentLedger.Core.Stores;
using AgentLedger.Hosting.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace AgentLedger.Core.Tests.Hosting.Extensions;

public class ServiceCollectionExtensionsTests
{
    private static readonly DateTimeOffset s_startTime = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);

    // Every call passes the test's token, so a cancelled test run stops quickly.
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    #region AddAgentLedger

    // A host that registers nothing still needs a clock, because expiry and timeouts read it.
    [Fact]
    public void AddAgentLedger_GivenNoClockRegistered_ShouldResolveTheSystemClock()
    {
        // Arrange
        var services = new ServiceCollection();

        // Act
        services.AddAgentLedger();

        // Assert
        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<TimeProvider>().ShouldBeSameAs(TimeProvider.System);
    }

    // A test that registers its fake clock first must keep it, and the system clock must not be
    // registered next to it.
    [Fact]
    public void AddAgentLedger_GivenAClockRegisteredBefore_ShouldKeepThatClock()
    {
        // Arrange
        var fakeClock = new FakeTimeProvider();
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(fakeClock);

        // Act
        services.AddAgentLedger();

        // Assert
        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<TimeProvider>().ShouldBeSameAs(fakeClock);
        services.Count(descriptor => descriptor.ServiceType == typeof(TimeProvider)).ShouldBe(1);
    }

    // A test that registers its fake clock after the call must get it, because the last
    // registration is the one that gets resolved.
    [Fact]
    public void AddAgentLedger_GivenAClockRegisteredAfter_ShouldResolveThatClock()
    {
        // Arrange
        var fakeClock = new FakeTimeProvider();
        var services = new ServiceCollection();

        // Act
        services.AddAgentLedger();
        services.AddSingleton<TimeProvider>(fakeClock);

        // Assert
        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<TimeProvider>().ShouldBeSameAs(fakeClock);
    }

    // TryAddSingleton after the call is skipped. The documentation warns about it, and this test
    // keeps the warning true.
    [Fact]
    public void AddAgentLedger_WhenAClockIsTryAddedAfter_ShouldKeepTheSystemClock()
    {
        // Arrange
        var fakeClock = new FakeTimeProvider();
        var services = new ServiceCollection();

        // Act
        services.AddAgentLedger();
        services.TryAddSingleton<TimeProvider>(fakeClock);

        // Assert
        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<TimeProvider>().ShouldBeSameAs(TimeProvider.System);
    }

    // A missing service collection is a caller mistake and must fail at the call, not later.
    [Fact]
    public void AddAgentLedger_GivenNullServices_ShouldThrowArgumentNullException()
    {
        // Arrange
        IServiceCollection services = null!;

        // Act & Assert
        Should.Throw<ArgumentNullException>(() => services.AddAgentLedger());
    }

    // A host that adds AgentLedger and nothing else must be able to run a workflow right away.
    [Fact]
    public void AddAgentLedger_GivenNoOtherRegistration_ShouldRegisterTheRunnerTheCatalogAndTheInMemoryStore()
    {
        // Arrange
        var services = new ServiceCollection().AddLogging();

        // Act
        services.AddAgentLedger();

        // Assert
        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<IWorkflowRunner>().ShouldBeOfType<WorkflowRunner>();
        provider.GetRequiredService<IJournalStore>().ShouldBeOfType<InMemoryJournalStore>();
        provider.GetRequiredService<IWorkflowCatalog>().ShouldNotBeNull();
    }

    // A host without logging, such as a small console tool, must still get a runner.
    [Fact]
    public void AddAgentLedger_GivenNoLoggingRegistered_ShouldResolveTheRunner()
    {
        // Arrange
        var services = new ServiceCollection();

        // Act
        services.AddAgentLedger();

        // Assert
        using var provider = services.BuildServiceProvider(validateScopes: true);
        provider.GetRequiredService<IWorkflowRunner>().ShouldBeOfType<WorkflowRunner>();
    }

    // A host that brings its own store, such as the PostgreSQL store, must keep it.
    [Fact]
    public void AddAgentLedger_GivenAStoreRegisteredBefore_ShouldKeepThatStore()
    {
        // Arrange
        var store = Substitute.For<IJournalStore>();
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton(store);

        // Act
        services.AddAgentLedger();

        // Assert
        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<IJournalStore>().ShouldBeSameAs(store);
    }

    // A host owns its meters through its meter factory, and its metric pipeline listens there; the
    // runner of the container must record its metrics on that factory, not on a meter of its own.
    [Fact]
    public async Task AddAgentLedger_GivenAHostWithMetrics_ShouldRecordTheMetricsOfTheRunnerOnItsMeterFactory()
    {
        // Arrange
        var services = new ServiceCollection().AddMetrics();
        services.AddSingleton(new StepCounter());
        services.AddSingleton(CrashPlan.Never);
        services.AddAgentLedger();
        services.AddAgentLedgerWorkflow<CountingWorkflow>();
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        using var runDurations = new MetricCollector<double>(provider.GetRequiredService<IMeterFactory>(), AgentLedgerDiagnostics.MeterName, "agentledger.run.duration");

        // Act
        await provider.GetRequiredService<IWorkflowRunner>().StartAsync(provider.GetRequiredService<CountingWorkflow>(), 2, TestToken);

        // Assert
        runDurations.GetMeasurementSnapshot().ShouldHaveSingleItem().Tags["agentledger.workflow.name"].ShouldBe(CountingWorkflow.WorkflowName);
    }

    #endregion

    #region AddAgentLedgerWorkflow

    // A run is resumed by the name stored on it, so the catalog must find a registered workflow by
    // that name.
    [Fact]
    public async Task AddAgentLedgerWorkflow_GivenAWorkflow_ShouldLetTheCatalogFindItByName()
    {
        // Arrange
        var services = new ServiceCollection().AddLogging().AddAgentLedger();
        services.AddSingleton(new StepCounter());
        services.AddSingleton(CrashPlan.Never);

        // Act
        services.AddAgentLedgerWorkflow<CountingWorkflow>();

        // Assert
        await using var provider = services.BuildServiceProvider();
        var catalog = provider.GetRequiredService<IWorkflowCatalog>();
        (await catalog.FindWorkflowTypeAsync(CountingWorkflow.WorkflowName, TestToken)).ShouldBe(typeof(CountingWorkflow));
        await using var workflowScope = (await catalog.CreateWorkflowScopeAsync(CountingWorkflow.WorkflowName, TestToken)).ShouldNotBeNull();
        workflowScope.Workflow.ShouldBeOfType<CountingWorkflow>();
    }

    // A name that no workflow uses means "not registered", which the runner reports with its own code.
    [Fact]
    public async Task AddAgentLedgerWorkflow_GivenAnUnknownName_ShouldLetTheCatalogReturnNull()
    {
        // Arrange
        var services = new ServiceCollection().AddLogging().AddAgentLedger();
        services.AddSingleton(new StepCounter());
        services.AddSingleton(CrashPlan.Never);

        // Act
        services.AddAgentLedgerWorkflow<CountingWorkflow>();

        // Assert
        await using var provider = services.BuildServiceProvider();
        (await provider.GetRequiredService<IWorkflowCatalog>().CreateWorkflowScopeAsync("unknown", TestToken)).ShouldBeNull();
    }

    // A workflow usually depends on scoped services such as a DbContext. Every resume must create it
    // in its own scope and dispose the scope afterwards, or the dependencies pile up in the root
    // container for the life of the host.
    [Fact]
    public async Task AddAgentLedgerWorkflow_GivenAScopedDependency_ShouldResumeTheRunAndDisposeTheDependency()
    {
        // Arrange
        var lifetimes = new DependencyLifetimes();
        var services = new ServiceCollection().AddAgentLedger();
        services.AddSingleton(lifetimes);
        services.AddScoped<ScopedDependency>();
        services.AddAgentLedgerWorkflow<ScopedWorkflow>();
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var runId = Guid.CreateVersion7(s_startTime);
        await provider.GetRequiredService<IJournalStore>().CreateRunAsync(
            new WorkflowRun { RunId = runId, WorkflowName = ScopedWorkflow.WorkflowName, InputJson = "1", Status = RunStatus.Running, CreatedAt = s_startTime, UpdatedAt = s_startTime },
            cancellationToken: TestToken);

        // Act
        var run = await provider.GetRequiredService<IWorkflowRunner>().ResumeAsync(runId, TestToken);

        // Assert
        run.Status.ShouldBe(RunStatus.Completed);
        run.OutputJson.ShouldBe("1");
        lifetimes.Created.ShouldBeGreaterThan(0);
        lifetimes.Disposed.ShouldBe(lifetimes.Created);
    }

    // A class that is not a workflow could never be resumed, so the registration itself must fail.
    [Fact]
    public void AddAgentLedgerWorkflow_GivenATypeThatIsNotAWorkflow_ShouldThrowWorkflowTypeInvalid()
    {
        // Arrange
        var services = new ServiceCollection();

        // Act & Assert
        var exception = Should.Throw<AgentLedgerException>(() => services.AddAgentLedgerWorkflow<StepCounter>());
        exception.ErrorCode.ShouldBe(ErrorCodes.WorkflowTypeInvalid);
    }

    // A class that implements the interface twice could be resumed through the wrong one, with an
    // input of another type, so the registration must refuse it.
    [Fact]
    public void AddAgentLedgerWorkflow_GivenAClassThatImplementsTwoWorkflows_ShouldThrowWorkflowTypeInvalid()
    {
        // Arrange
        var services = new ServiceCollection();

        // Act & Assert
        var exception = Should.Throw<AgentLedgerException>(() => services.AddAgentLedgerWorkflow<DoubleWorkflow>());
        exception.ErrorCode.ShouldBe(ErrorCodes.WorkflowTypeInvalid);
    }

    // A duplicated name must stop the host from starting, not surface at the first resume, which
    // could be hours later.
    [Fact]
    public async Task AddAgentLedger_GivenTwoWorkflowsWithOneName_ShouldFailTheHostStart()
    {
        // Arrange
        var services = new ServiceCollection().AddAgentLedger();
        services.AddSingleton(new StepCounter());
        services.AddSingleton(CrashPlan.Never);
        services.AddAgentLedgerWorkflow<CountingWorkflow>();
        services.AddAgentLedgerWorkflow<SecondCountingWorkflow>();
        await using var provider = services.BuildServiceProvider();
        var validator = provider.GetServices<IHostedService>().ShouldHaveSingleItem();

        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => validator.StartAsync(TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.WorkflowNameDuplicated);
    }

    // Two workflows under one name would make every resume a guess.
    [Fact]
    public async Task AddAgentLedgerWorkflow_GivenTwoWorkflowsWithOneName_ShouldLetTheCatalogThrowWorkflowNameDuplicated()
    {
        // Arrange
        var services = new ServiceCollection().AddLogging().AddAgentLedger();
        services.AddSingleton(new StepCounter());
        services.AddSingleton(CrashPlan.Never);

        // Act
        services.AddAgentLedgerWorkflow<CountingWorkflow>();
        services.AddAgentLedgerWorkflow<SecondCountingWorkflow>();

        // Assert
        await using var provider = services.BuildServiceProvider();
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => provider.GetRequiredService<IWorkflowCatalog>().CreateWorkflowScopeAsync(CountingWorkflow.WorkflowName, TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.WorkflowNameDuplicated);
    }

    #endregion

    // A second workflow class that reuses the name of CountingWorkflow.
    private sealed class SecondCountingWorkflow : IWorkflow<int, int>
    {
        public string Name => CountingWorkflow.WorkflowName;

        public Task<int> RunAsync(IWorkflowContext context, int input, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(input);
        }
    }

    // Counts how many scoped dependencies were created and disposed.
    private sealed class DependencyLifetimes
    {
        public int Created;
        public int Disposed;
    }

    // A scoped dependency, the way a DbContext is registered.
    private sealed class ScopedDependency : IDisposable
    {
        private readonly DependencyLifetimes _lifetimes;

        public ScopedDependency(DependencyLifetimes lifetimes)
        {
            _lifetimes = lifetimes;
            Interlocked.Increment(ref _lifetimes.Created);
        }

        public bool IsDisposed { get; private set; }

        public void Dispose()
        {
            IsDisposed = true;
            Interlocked.Increment(ref _lifetimes.Disposed);
        }
    }

    // A workflow that depends on a scoped service and returns its input only while the service is
    // still usable.
    private sealed class ScopedWorkflow(ScopedDependency dependency) : IWorkflow<int, int>
    {
        public const string WorkflowName = "scoped";

        public string Name => WorkflowName;

        public async Task<int> RunAsync(IWorkflowContext context, int input, CancellationToken cancellationToken = default)
        {
            return await context.StepAsync("use-dependency", _ => Task.FromResult(dependency.IsDisposed ? 0 : input), cancellationToken);
        }
    }

    // A class that implements the workflow interface for two pairs of input and output types.
    private sealed class DoubleWorkflow : IWorkflow<int, int>, IWorkflow<string, string>
    {
        public string Name => "double";

        public Task<int> RunAsync(IWorkflowContext context, int input, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(input);
        }

        public Task<string> RunAsync(IWorkflowContext context, string input, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(input);
        }
    }
}
