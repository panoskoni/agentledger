using AgentLedger.Common.Exceptions;

namespace AgentLedger.Core.Tests.Common.Exceptions;

public class AgentLedgerExceptionTests
{
    #region Constructor

    // A caller reacts to the code, so it has to arrive unchanged.
    [Fact]
    public void Constructor_GivenAnErrorCode_ShouldExposeIt()
    {
        // Arrange
        const string ErrorCode = "AGLC0101-01";

        // Act
        var exception = new AgentLedgerException(ErrorCode, "The workflow name is missing.");

        // Assert
        exception.ErrorCode.ShouldBe(ErrorCode);
        exception.Message.ShouldBe("The workflow name is missing.");
    }

    // An exception without a code is the one failure a caller cannot react to, so the library must
    // not be able to create it.
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Constructor_GivenABlankErrorCode_ShouldThrowArgumentException(string errorCode)
    {
        // Act & Assert
        Should.Throw<ArgumentException>(() => new AgentLedgerException(errorCode, "A message."));
    }

    // Same rule for a missing code; .NET reports it with the more specific exception type.
    [Fact]
    public void Constructor_GivenANullErrorCode_ShouldThrowArgumentNullException()
    {
        // Act & Assert
        Should.Throw<ArgumentNullException>(() => new AgentLedgerException(null!, "A message."));
    }

    #endregion
}
