using System.Security.Claims;
using AgentLedger.Samples.RefundAgent.Models;

namespace AgentLedger.Samples.RefundAgent.Tests.Models;

public class CallerTests
{
    #region FromUser

    // A user token of the demo server carries the client id of the portal next to the subject; the
    // subject must win, so every user stays a caller of their own.
    [Fact]
    public void FromUser_GivenASubjectAndAClientId_ShouldUseTheSubjectAndTheName()
    {
        // Arrange
        var user = User(("sub", "1"), ("name", "Alice Smith"), ("client_id", "interactive.confidential"));

        // Act
        var caller = Caller.FromUser(user);

        // Assert
        caller.ShouldBe(new Caller("1", "Alice Smith"));
    }

    // A client credentials token names only the client; the prefix keeps it apart from any subject.
    [Fact]
    public void FromUser_GivenOnlyAClientId_ShouldUseThePrefixedClientIdAsIdAndName()
    {
        // Arrange
        var user = User(("client_id", "1"));

        // Act
        var caller = Caller.FromUser(user);

        // Assert
        caller.ShouldBe(new Caller("client:1", "client:1"));
    }

    // A user without a name in the token is still shown as somebody.
    [Fact]
    public void FromUser_GivenASubjectWithoutAName_ShouldUseTheSubjectAsName()
    {
        // Arrange
        var user = User(("sub", "1"));

        // Act
        var caller = Caller.FromUser(user);

        // Assert
        caller.ShouldBe(new Caller("1", "1"));
    }

    // A token that names nobody cannot own a refund, so the policy refuses it.
    [Fact]
    public void FromUser_GivenNeitherASubjectNorAClientId_ShouldReturnNull()
    {
        // Arrange
        var user = User(("name", "Alice Smith"));

        // Act
        var caller = Caller.FromUser(user);

        // Assert
        caller.ShouldBeNull();
    }

    #endregion

    private static ClaimsPrincipal User(params (string Type, string Value)[] claims)
    {
        return new ClaimsPrincipal(new ClaimsIdentity(claims.Select(claim => new Claim(claim.Type, claim.Value)), authenticationType: "Bearer"));
    }
}
