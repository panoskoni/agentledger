using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace AgentLedger.Core.Tests.Architecture;

// The packages are installed one by one, so a host can end up with two versions of them. What one
// package uses of another must therefore be its public API, which the package validation watches.
public partial class PublicSurfaceTests
{
    #region InternalsVisibleTo

    // An internal member that another package uses can change without anybody noticing, and a host with
    // mixed versions then fails with a MethodAccessException at run time. Only tests may look inside.
    [Theory]
    [InlineData("AgentLedger.Common")]
    [InlineData("AgentLedger.Core")]
    [InlineData("AgentLedger.EntityFrameworkCore")]
    [InlineData("AgentLedger.Hosting")]
    public void Package_ShouldShowItsInternalsToTestsOnly(string projectName)
    {
        // Arrange
        var projectDirectory = Path.Combine(RepositoryRoot.Path, projectName);

        // Act
        var friends = XDocument.Load(Path.Combine(projectDirectory, $"{projectName}.csproj"))
            .Descendants("InternalsVisibleTo")
            .Select(element => (string?)element.Attribute("Include") ?? string.Empty)
            .Concat(GetFriendsInSource(projectDirectory))
            .ToArray();

        // Assert
        friends.Where(friend => !friend.EndsWith("Tests", StringComparison.Ordinal)).ShouldBeEmpty();
    }

    #endregion

    [GeneratedRegex("""InternalsVisibleTo(?:Attribute)?\s*\(\s*"(?<friend>[^"]+)""")]
    private static partial Regex FriendAttribute();

    // The attribute can also stand in a source file; the files under obj are generated from the
    // project file, which is read already.
    private static IEnumerable<string> GetFriendsInSource(string projectDirectory)
    {
        return Directory.EnumerateFiles(projectDirectory, "*.cs", SearchOption.AllDirectories)
            .Where(path => !Path.GetRelativePath(projectDirectory, path).StartsWith("obj", StringComparison.Ordinal))
            .SelectMany(path => FriendAttribute().Matches(File.ReadAllText(path)))
            .Select(match => match.Groups["friend"].Value);
    }
}
