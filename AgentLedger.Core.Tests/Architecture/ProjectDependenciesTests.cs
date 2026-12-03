using System.Text.Json;

namespace AgentLedger.Core.Tests.Architecture;

// These tests read what restore resolved for each project (obj/project.assets.json), not the
// assembly metadata. The metadata lists only the assemblies that compiled code happens to use, so
// a reference that no code uses yet, or a framework reference, would pass unnoticed.
public class ProjectDependenciesTests
{
    private static readonly string[] s_analyzerPackages = ["Microsoft.CodeAnalysis.BannedApiAnalyzers"];

    #region AgentLedger.Common

    // Tool authors and store implementers reference only the contract, so it must not pull the
    // engine, a host or any package into their projects, apart from the abstractions of
    // Microsoft.Extensions.AI that model calls take.
    [Fact]
    public void Common_ShouldDependOnlyOnTheAiAbstractions()
    {
        // Arrange
        var dependencies = GetResolvedDependencies("AgentLedger.Common");

        // Act
        var unexpectedLibraries = dependencies.Libraries.Except(s_analyzerPackages).ToArray();

        // Assert
        unexpectedLibraries.ShouldBe(["Microsoft.Extensions.AI.Abstractions"]);
        dependencies.Frameworks.ShouldBe(["Microsoft.NETCore.App"]);
    }

    #endregion

    #region AgentLedger.Core

    // The engine is built on the contract. Without this check, an engine that references nothing
    // at all would pass every rule below.
    [Fact]
    public void Core_ShouldDependOnCommon()
    {
        // Arrange
        var dependencies = GetResolvedDependencies("AgentLedger.Core");

        // Act
        var libraries = dependencies.Libraries;

        // Assert
        libraries.ShouldContain("AgentLedger.Common");
    }

    // The engine runs inside any process, including a console app or a test, so it must not
    // depend on the hosting project, ASP.NET Core or Entity Framework Core, directly or through
    // another package.
    [Fact]
    public void Core_ShouldNotDependOnHostingAspNetCoreOrEntityFrameworkCore()
    {
        // Arrange
        var dependencies = GetResolvedDependencies("AgentLedger.Core");

        // Act
        var forbiddenLibraries = dependencies.Libraries
            .Where(name => name is "AgentLedger.Hosting" or "AgentLedger.EntityFrameworkCore"
                || name.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal)
                || name.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal))
            .ToArray();

        // Assert
        forbiddenLibraries.ShouldBeEmpty();
        dependencies.Frameworks.ShouldNotContain("Microsoft.AspNetCore.App");
    }

    #endregion

    #region AgentLedger.EntityFrameworkCore

    // A store implements the contract only; it must not pull the engine or a host into the
    // projects that reference it, nor ASP.NET Core.
    [Fact]
    public void EntityFrameworkCore_ShouldDependOnCommonButNotOnTheEngineOrAHost()
    {
        // Arrange
        var dependencies = GetResolvedDependencies("AgentLedger.EntityFrameworkCore");

        // Act
        var forbiddenLibraries = dependencies.Libraries
            .Where(name => name is "AgentLedger.Core" or "AgentLedger.Hosting"
                || name.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal))
            .ToArray();

        // Assert
        dependencies.Libraries.ShouldContain("AgentLedger.Common");
        forbiddenLibraries.ShouldBeEmpty();
        dependencies.Frameworks.ShouldNotContain("Microsoft.AspNetCore.App");
    }

    #endregion

    #region AgentLedger.Hosting

    // The hosting project serves worker services as well as web hosts, so it must not depend on
    // ASP.NET Core, directly or through another package.
    [Fact]
    public void Hosting_ShouldNotDependOnAspNetCore()
    {
        // Arrange
        var dependencies = GetResolvedDependencies("AgentLedger.Hosting");

        // Act
        var aspNetCoreLibraries = dependencies.Libraries
            .Where(name => name.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal))
            .ToArray();

        // Assert
        aspNetCoreLibraries.ShouldBeEmpty();
        dependencies.Frameworks.ShouldNotContain("Microsoft.AspNetCore.App");
    }

    #endregion

    private sealed record ProjectDependencies(string[] Libraries, string[] Frameworks);

    // Libraries are every package and project that restore resolved, direct or transitive.
    // Frameworks are the shared frameworks the project declares (the Web SDK declares
    // Microsoft.AspNetCore.App) plus the ones a package brings in.
    private static ProjectDependencies GetResolvedDependencies(string projectName)
    {
        var assetsPath = Path.Combine(FindRepositoryRoot(), projectName, "obj", "project.assets.json");
        File.Exists(assetsPath).ShouldBeTrue($"The restore output {assetsPath} is missing; build the solution first.");

        using var document = JsonDocument.Parse(File.ReadAllText(assetsPath));
        var root = document.RootElement;

        var libraries = root.GetProperty("libraries")
            .EnumerateObject()
            .Select(library => library.Name.Split('/')[0]);

        var declaredFrameworks = root.GetProperty("project")
            .GetProperty("frameworks")
            .EnumerateObject()
            .SelectMany(framework => framework.Value.TryGetProperty("frameworkReferences", out var references)
                ? references.EnumerateObject().Select(reference => reference.Name)
                : []);

        var packageFrameworks = root.GetProperty("targets")
            .EnumerateObject()
            .SelectMany(target => target.Value.EnumerateObject())
            .SelectMany(library => library.Value.TryGetProperty("frameworkReferences", out var references)
                ? references.EnumerateArray().Select(reference => reference.GetString() ?? string.Empty)
                : []);

        return new ProjectDependencies(
            Libraries: [.. libraries.Distinct()],
            Frameworks: [.. declaredFrameworks.Concat(packageFrameworks).Distinct()]);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "AgentLedger.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("The repository root with AgentLedger.slnx was not found.");
    }
}
