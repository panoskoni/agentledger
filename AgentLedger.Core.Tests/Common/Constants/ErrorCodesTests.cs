using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgentLedger.Common.Constants;

namespace AgentLedger.Core.Tests.Common.Constants;

public partial class ErrorCodesTests
{
    #region ErrorCodes

    // A code that exists only in the source cannot be looked up by a caller, and a code that
    // exists only in the register is never raised; both are mistakes.
    [Fact]
    public void ErrorCodes_ShouldMatchTheRegisterExactly()
    {
        // Arrange
        var codesInSource = GetCodesInSource();

        // Act
        var codesInRegister = GetCodesInRegister();

        // Assert
        codesInSource.ShouldBe(codesInRegister, ignoreOrder: true);
    }

    // The format tells a caller at a glance whether the mistake is theirs (C) or the library's (S).
    [Fact]
    public void Register_ShouldOnlyContainCodesInTheAglFormat()
    {
        // Arrange
        var codesInRegister = GetCodesInRegister();

        // Act
        var invalidCodes = codesInRegister.Where(code => !AglFormat().IsMatch(code)).ToArray();

        // Assert
        invalidCodes.ShouldBeEmpty();
    }

    // Two failures that share a code cannot be told apart by a caller.
    [Fact]
    public void Register_ShouldNotContainDuplicateCodes()
    {
        // Arrange
        var codesInRegister = GetCodesInRegister();

        // Act
        var duplicates = codesInRegister.GroupBy(code => code).Where(group => group.Count() > 1).Select(group => group.Key).ToArray();

        // Assert
        duplicates.ShouldBeEmpty();
    }

    #endregion

    [GeneratedRegex(@"^AGL[CS]\d{4}-\d{2}$")]
    private static partial Regex AglFormat();

    // Every public string constant of ErrorCodes is a code; the class holds nothing else.
    private static string[] GetCodesInSource()
    {
        return
        [
            .. typeof(ErrorCodes)
                .GetFields(BindingFlags.Public | BindingFlags.Static)
                .Where(field => field.IsLiteral && field.FieldType == typeof(string))
                .Select(field => (string)field.GetRawConstantValue()!)
        ];
    }

    private static string[] GetCodesInRegister()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "ErrorCodes.json");
        using var document = JsonDocument.Parse(File.ReadAllText(path));

        var codes = new List<string>();
        foreach (var entry in document.RootElement.GetProperty("codes").EnumerateArray())
        {
            // A broken entry fails with a message that names it, instead of a KeyNotFoundException.
            if (!entry.TryGetProperty("code", out var code) || code.GetString() is not { } value)
            {
                Assert.Fail($"An entry in ErrorCodes.json has no \"code\": {entry}");
                continue;
            }

            codes.Add(value);
        }

        return [.. codes];
    }
}
