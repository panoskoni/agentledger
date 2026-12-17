using System.Text.Json;
using AgentLedger.Common.Constants;
using AgentLedger.Common.Exceptions;

namespace AgentLedger.Core.Helpers;

/// <summary>
/// Writes inputs, step results and outputs to the journal as JSON and reads them back.
/// </summary>
internal static class JournalSerializer
{
    // General defaults keep the property names as they are declared, so the stored JSON reads
    // like the C# types it came from.
    private static readonly JsonSerializerOptions s_options = new(JsonSerializerDefaults.General);

    /// <summary>
    /// The name the journal records for the type of a value, so a later write can be checked
    /// against it.
    /// </summary>
    /// <remarks>
    /// The namespace and name, with the same for each type argument, but no assembly versions: a
    /// run can outlive a deployment, and the full name of a generic type would name the versions
    /// of the assemblies of its arguments, for example <c>List`1[[Shop.Charge, Shop, Version=1.2.0.0, ...]]</c>.
    /// </remarks>
    public static string TypeName<T>()
    {
        return typeof(T).ToString();
    }

    /// <param name="value">The value to store.</param>
    /// <param name="options">The options of a value that needs its own, such as a model response; <c>null</c> for the journal defaults.</param>
    public static string Serialize<T>(T value, JsonSerializerOptions? options = null)
    {
        return JsonSerializer.Serialize(value, options ?? s_options);
    }

    /// <summary>
    /// Whether two recorded values are the same: by value, so the order of the properties and the
    /// spelling of a number do not matter, while a property that only one of them has does.
    /// </summary>
    public static bool AreEqual(string firstJson, string secondJson)
    {
        if (string.Equals(firstJson, secondJson, StringComparison.Ordinal))
        {
            return true;
        }

        using var first = JsonDocument.Parse(firstJson);
        using var second = JsonDocument.Parse(secondJson);

        return JsonElement.DeepEquals(first.RootElement, second.RootElement);
    }

    /// <summary>
    /// Reads a recorded value as <typeparamref name="T"/>; a missing value reads as the default.
    /// </summary>
    /// <remarks>
    /// Only a value that no longer fits the type fails, such as text where a number was recorded.
    /// System.Text.Json skips properties it does not know and leaves missing ones at their default,
    /// so a renamed or removed property reads as its default without an error.
    /// </remarks>
    /// <param name="json">The recorded JSON.</param>
    /// <param name="description">What the value is, for the error message, for example "step 'charge' of run ...".</param>
    /// <param name="options">The options the value was written with; <c>null</c> for the journal defaults.</param>
    public static T Deserialize<T>(string? json, string description, JsonSerializerOptions? options = null)
    {
        if (json is null)
        {
            return default!;
        }

        try
        {
            return JsonSerializer.Deserialize<T>(json, options ?? s_options)!;
        }
        catch (JsonException exception)
        {
            throw new AgentLedgerException(
                ErrorCodes.StepResultUnreadable,
                $"The recorded value of {description} cannot be read as {typeof(T).Name}; the type probably changed after the run started.",
                exception);
        }
    }
}
