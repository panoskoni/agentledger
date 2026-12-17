using System.Text.Json;
using AgentLedger.Common.Constants;
using AgentLedger.Common.Exceptions;

namespace AgentLedger.Core.Helpers;

/// <summary>
/// Writes inputs, step results and outputs to the journal as JSON and reads them back.
/// </summary>
internal static class JournalSerializer
{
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
    /// <param name="format">The format of a value that needs its own, such as a model response; <c>null</c> for <see cref="JournalFormat.Value"/>.</param>
    public static string Serialize<T>(T value, JournalFormat? format = null)
    {
        return JsonSerializer.Serialize(value, (format ?? JournalFormat.Value).WriteOptions);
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
    /// Reads a recorded value as <typeparamref name="T"/>. Every failure, a missing value included,
    /// is <c>AGLC0202-01</c>, so a value the code cannot read never looks like a failure of the
    /// workflow.
    /// </summary>
    /// <remarks>
    /// A change that leaves no trace in the JSON still reads without an error: a new property that is
    /// neither <c>required</c> nor a constructor parameter, a property that lost its setter, and a
    /// recorded <c>null</c>. docs/DESIGN.md section 15 lists them.
    /// </remarks>
    /// <param name="json">The recorded JSON.</param>
    /// <param name="description">What the value is, for the error message, for example "step 'charge' of run ...".</param>
    /// <param name="format">The format the value was written with; <c>null</c> for <see cref="JournalFormat.Value"/>.</param>
    public static T Deserialize<T>(string? json, string description, JournalFormat? format = null)
    {
        format ??= JournalFormat.Value;

        if (json is null)
        {
            // A value of null is stored as the text "null", so there is nothing to read here.
            throw new AgentLedgerException(ErrorCodes.StepResultUnreadable, $"The journal holds no value for {description}.");
        }

        try
        {
            if (format.ExpectedMember is { } member)
            {
                EnsureMember(json, member);
            }

            return JsonSerializer.Deserialize<T>(json, format.ReadOptions)!;
        }
        catch (Exception exception)
        {
            // Not only a JsonException: an interface or a type with two constructors throws a
            // NotSupportedException, and a constructor that refuses the value throws what it likes.
            throw new AgentLedgerException(
                ErrorCodes.StepResultUnreadable,
                $"The JSON of {description} cannot be read as {typeof(T).Name}: the type changed after the value was recorded, or it cannot be read back from JSON at all. The inner exception names the cause.",
                exception);
        }
    }

    /// <summary>
    /// Reads a value back from its JSON before it is stored, and refuses one that loses a part of
    /// itself on the way, also when the read itself succeeds. Such a value is <c>AGLC0202-01</c> too.
    /// </summary>
    /// <remarks>
    /// For a value that a caller gives, which can be refused while nothing has happened yet. It writes
    /// the value more than once, so it is not for the result of a step: one that is created while it is
    /// enumerated would do its work again.
    /// </remarks>
    /// <param name="value">The value as the caller gave it.</param>
    /// <param name="json">The JSON of the value, from <see cref="Serialize"/>.</param>
    /// <param name="description">What the value is, for the error message.</param>
    public static T ReadBack<T>(T value, string json, string description)
    {
        var readBack = Deserialize<T>(json, description);
        string? lost;

        try
        {
            lost = LostValues.Find(value, json, readBack);
        }
        catch (Exception exception)
        {
            // The value that was read back cannot be written again, for example because a computed
            // property needs a member that is gone, or a field holds what JSON cannot write.
            throw new AgentLedgerException(
                ErrorCodes.StepResultUnreadable,
                $"The JSON of {description} does not hold everything that {typeof(T).Name} needs. The inner exception names the cause; mark a member that does not matter with [JsonIgnore].",
                exception);
        }

        return lost is null
            ? readBack
            : throw new AgentLedgerException(
                ErrorCodes.StepResultUnreadable,
                $"The JSON of {description} loses a value of {typeof(T).Name} at {lost}: it is not written, or it is not read back as it was. JSON leaves out the parts of a value tuple, public fields, internal properties, the members of a derived type and those that a collection type adds to its items, and does not set a property without a public setter or constructor parameter. Change the type, or mark a member that does not matter with [JsonIgnore].");
    }

    /// <summary>
    /// Refuses a result type with public fields that JSON leaves out, such as a value tuple, before the
    /// work that makes the result. Afterwards the work would be done and a part of its result gone.
    /// </summary>
    /// <remarks>
    /// Only what the type alone tells for certain. A property that is recorded and not read back, such
    /// as one with a private setter, may as well be computed again by a constructor.
    /// </remarks>
    /// <param name="description">What the result is, for the error message.</param>
    public static void EnsureEveryFieldIsWritten<T>(string description)
    {
        if (LostValues.FindUnwrittenField(typeof(T)) is { } field)
        {
            throw new AgentLedgerException(
                ErrorCodes.StepResultUnreadable,
                $"{description} was not executed, because JSON does not write the public field {field}, so its value would be lost. Return a type with properties, such as a record, or mark the field with [JsonInclude], or with [JsonIgnore] when it does not matter.");
        }
    }

    private static void EnsureMember(string json, string member)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind is not JsonValueKind.Object || !document.RootElement.TryGetProperty(member, out _))
        {
            throw new JsonException($"The JSON has no member '{member}', so it was recorded as a value of another type.");
        }
    }
}
