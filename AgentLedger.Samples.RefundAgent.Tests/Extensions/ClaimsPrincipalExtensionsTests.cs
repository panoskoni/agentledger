using System.Security.Claims;
using AgentLedger.Samples.RefundAgent.Extensions;

namespace AgentLedger.Samples.RefundAgent.Tests.Extensions;

public class ClaimsPrincipalExtensionsTests
{
    #region HasScope

    // Identity servers write the scopes in different forms; every form must open the API, and a
    // token without the scope, or with one that only starts like it, must not.
    [Theory]
    [InlineData(new[] { "openid", "api" }, true)] // A JSON array, as the demo server writes it: one claim per scope.
    [InlineData(new[] { "openid api" }, true)] // One claim, the scopes separated by spaces.
    [InlineData(new[] { "openid profile", "offline_access api" }, true)] // Several claims, each with several scopes.
    [InlineData(new[] { "openid", "api.read" }, false)] // Another scope that starts like it.
    [InlineData(new string[0], false)] // No scope claim at all.
    public void HasScope_GivenTheScopeClaimsOfAToken_ShouldFindTheScopeInAnyForm(string[] scopeClaims, bool expected)
    {
        // Arrange
        var user = new ClaimsPrincipal(new ClaimsIdentity(scopeClaims.Select(value => new Claim("scope", value)), authenticationType: "Bearer"));

        // Act
        var hasScope = user.HasScope("api");

        // Assert
        hasScope.ShouldBe(expected);
    }

    #endregion
}
