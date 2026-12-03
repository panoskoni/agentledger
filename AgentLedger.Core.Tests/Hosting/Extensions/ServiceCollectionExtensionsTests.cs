using AgentLedger.Hosting.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;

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

    #endregion
}
