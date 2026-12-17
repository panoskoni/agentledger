using AgentLedger.Common.Constants;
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

    // An exception without a code is the one failure a caller cannot react to, so nobody may create
    // it.
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Constructor_GivenABlankErrorCode_ShouldThrowArgumentException(string errorCode)
    {
        // Act & Assert
        Should.Throw<ArgumentException>(() => new AgentLedgerException(errorCode, "A message."));
    }

    // A store outside the library throws this exception too. A code that is not in the register could
    // not be looked up by anybody, so it must fail where it is written.
    [Theory]
    [InlineData("AGLC9999-99")]
    [InlineData("aglc0101-01")]
    public void Constructor_GivenAnUnregisteredErrorCode_ShouldThrowArgumentException(string errorCode)
    {
        // Act & Assert
        Should.Throw<ArgumentException>(() => new AgentLedgerException(errorCode, "A message.")).ParamName.ShouldBe("errorCode");
    }

    // Every registered code must pass the check, or the library could not report its own failures.
    [Fact]
    public void Constructor_GivenEveryRegisteredErrorCode_ShouldAcceptIt()
    {
        // Arrange
        var codes = typeof(ErrorCodes).GetFields().Select(field => (string)field.GetRawConstantValue()!).ToList();

        // Act
        var exceptions = codes.ConvertAll(code => new AgentLedgerException(code, "A message."));

        // Assert
        exceptions.Select(exception => exception.ErrorCode).ShouldBe(codes);
        codes.ShouldNotBeEmpty();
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
