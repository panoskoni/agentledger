using AgentLedger.Common.Abstractions;
using AgentLedger.Common.Constants;
using AgentLedger.Common.Exceptions;
using AgentLedger.CommonTests.Fakes;
using AgentLedger.CommonTests.Workflows;
using AgentLedger.Core.Services;
using AgentLedger.Core.Stores;
using AgentLedger.Hosting.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace AgentLedger.Core.Tests.Hosting.Extensions;

public class ServiceCollectionExtensionsTests
{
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

    #endregion

    #region AddAgentLedgerWorkflow

    // A run is resumed by the name stored on it, so the catalog must find a registered workflow by
    // that name.
    [Fact]
    public void AddAgentLedgerWorkflow_GivenAWorkflow_ShouldLetTheCatalogFindItByName()
    {
        // Arrange
        var services = new ServiceCollection().AddLogging().AddAgentLedger();
        services.AddSingleton(new StepCounter());
        services.AddSingleton(CrashPlan.Never);

        // Act
        services.AddAgentLedgerWorkflow<CountingWorkflow>();

        // Assert
        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<IWorkflowCatalog>().FindWorkflow(CountingWorkflow.WorkflowName).ShouldBeOfType<CountingWorkflow>();
    }

    // A name that no workflow uses means "not registered", which the runner reports with its own code.
    [Fact]
    public void AddAgentLedgerWorkflow_GivenAnUnknownName_ShouldLetTheCatalogReturnNull()
    {
        // Arrange
        var services = new ServiceCollection().AddLogging().AddAgentLedger();
        services.AddSingleton(new StepCounter());
        services.AddSingleton(CrashPlan.Never);

        // Act
        services.AddAgentLedgerWorkflow<CountingWorkflow>();

        // Assert
        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<IWorkflowCatalog>().FindWorkflow("unknown").ShouldBeNull();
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

    // Two workflows under one name would make every resume a guess.
    [Fact]
    public void AddAgentLedgerWorkflow_GivenTwoWorkflowsWithOneName_ShouldLetTheCatalogThrowWorkflowNameDuplicated()
    {
        // Arrange
        var services = new ServiceCollection().AddLogging().AddAgentLedger();
        services.AddSingleton(new StepCounter());
        services.AddSingleton(CrashPlan.Never);

        // Act
        services.AddAgentLedgerWorkflow<CountingWorkflow>();
        services.AddAgentLedgerWorkflow<SecondCountingWorkflow>();

        // Assert
        using var provider = services.BuildServiceProvider();
        var exception = Should.Throw<AgentLedgerException>(() => provider.GetRequiredService<IWorkflowCatalog>().FindWorkflow(CountingWorkflow.WorkflowName));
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
