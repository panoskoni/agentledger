using AgentLedger.Samples.RefundAgent.Models;
using AgentLedger.Samples.RefundAgent.Options;
using AgentLedger.Samples.RefundAgent.Services;

namespace AgentLedger.Samples.RefundAgent.Tests.Services;

public class RefundApproversTests
{
    #region Includes

    // The last line of defence: whatever a configuration names, a machine does not approve.
    [Theory]
    [InlineData("2", false, true)]
    [InlineData("3", false, false)]
    [InlineData("2", true, false)]
    public void Includes_GivenACaller_ShouldAcceptOnlyAUserWhoIsNamed(string id, bool isMachine, bool expected)
    {
        // Arrange
        var approvers = new RefundApprovers(new RefundOptions { Approvers = ["1", "2"] });

        // Act
        var includes = approvers.Includes(new Caller(id, "Somebody", isMachine));

        // Assert
        includes.ShouldBe(expected);
    }

    #endregion
}
