using System.Reflection;
using AgentLedger.Common.Exceptions;
using AgentLedger.Hosting.Extensions;

namespace AgentLedger.Core.Tests.Architecture;

public class ProjectDependenciesTests
{
    #region AgentLedger.Common

    // Tool authors and store implementers reference only the contract, so it must not pull the
    // engine or any host into their projects.
    [Fact]
    public void Common_ShouldNotReferenceAnyOtherAgentLedgerProject()
    {
        // Arrange
        var assembly = typeof(AgentLedgerException).Assembly;

        // Act
        var references = GetReferencedAssemblyNames(assembly);

        // Assert
        references.ShouldNotContain(name => name.StartsWith("AgentLedger.", StringComparison.Ordinal));
    }

    #endregion

    #region AgentLedger.Core

    // The engine runs inside any process, including a console app or a test, so it must not
    // depend on the hosting project or on ASP.NET Core.
    [Fact]
    public void Core_ShouldNotReferenceHostingOrAspNetCore()
    {
        // Arrange
        var assembly = Assembly.Load("AgentLedger.Core");

        // Act
        var references = GetReferencedAssemblyNames(assembly);

        // Assert
        references.ShouldNotContain("AgentLedger.Hosting");
        references.ShouldNotContain(name => name.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal));
    }

    #endregion

    #region AgentLedger.Hosting

    // The hosting project serves worker services as well as web hosts, so it must not depend on
    // ASP.NET Core.
    [Fact]
    public void Hosting_ShouldNotReferenceAspNetCore()
    {
        // Arrange
        var assembly = typeof(ServiceCollectionExtensions).Assembly;

        // Act
        var references = GetReferencedAssemblyNames(assembly);

        // Assert
        references.ShouldNotContain(name => name.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal));
    }

    #endregion

    private static string[] GetReferencedAssemblyNames(Assembly assembly)
    {
        return [.. assembly.GetReferencedAssemblies().Select(reference => reference.Name ?? string.Empty)];
    }
}
