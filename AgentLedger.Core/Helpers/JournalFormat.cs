using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using AgentLedger.Common.Models;
using Microsoft.Extensions.AI;

namespace AgentLedger.Core.Helpers;

/// <summary>
/// How one kind of value is written to the journal as JSON and read back.
/// </summary>
/// <remarks>
/// Only the reading is strict. The written JSON is the same as in 0.1.0, and a stricter writer would
/// refuse the result of work that is already done.
/// </remarks>
internal sealed class JournalFormat
{
    // The types of these packages change with the package and not with the code of the workflow. A
    // member that a later version adds is skipped, so a run goes on after a rollback and on a host
    // that is not upgraded yet.
    private static readonly HashSet<string?> s_tolerantAssemblies =
    [
        typeof(ApprovalDecision).Assembly.GetName().Name,
        typeof(ChatResponse).Assembly.GetName().Name
    ];

    private JournalFormat(JsonSerializerOptions writeOptions, JsonSerializerOptions readOptions, string? expectedMember = null)
    {
        WriteOptions = writeOptions;
        ReadOptions = readOptions;
        ExpectedMember = expectedMember;
    }

    /// <summary>
    /// The inputs, step results and outputs of the workflow's own types. A recorded member that the
    /// type does not know is refused, and so is a missing constructor parameter without a default:
    /// either of them means that a value would be lost or made up.
    /// </summary>
    /// <remarks>
    /// General defaults keep the property names as they are declared, so the stored JSON reads like
    /// the C# types it came from.
    /// </remarks>
    public static JournalFormat Value { get; } = new(
        new JsonSerializerOptions(JsonSerializerDefaults.General),
        new JsonSerializerOptions(JsonSerializerDefaults.General)
        {
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            RespectRequiredConstructorParameters = true,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { AllowWhatIsNoMismatch } }
        });

    /// <summary>
    /// The response of a model call, with the options of Microsoft.Extensions.AI, which know its
    /// polymorphic contents. They skip what they do not know, so any recorded object would read as an
    /// empty response; the member every response is written with tells the two apart.
    /// </summary>
    public static JournalFormat ModelResponse { get; } = new(AIJsonUtilities.DefaultOptions, AIJsonUtilities.DefaultOptions, expectedMember: "messages");

    public JsonSerializerOptions WriteOptions { get; }

    public JsonSerializerOptions ReadOptions { get; }

    /// <summary>
    /// A member that every value of this kind is written with, if the options do not check one.
    /// </summary>
    public string? ExpectedMember { get; }

    private static void AllowWhatIsNoMismatch(JsonTypeInfo typeInfo)
    {
        if (typeInfo.Kind is not JsonTypeInfoKind.Object)
        {
            return;
        }

        if (s_tolerantAssemblies.Contains(typeInfo.Type.Assembly.GetName().Name))
        {
            typeInfo.UnmappedMemberHandling ??= JsonUnmappedMemberHandling.Skip;
        }

        // A parameter whose property is left out when it is null or the default is missing for
        // exactly that reason, so its default is the value that was recorded.
        foreach (var property in typeInfo.Properties.Where(property => property.AssociatedParameter is not null && IsLeftOutWhenEmpty(typeInfo, property)))
        {
            property.IsRequired = false;
        }
    }

    private static bool IsLeftOutWhenEmpty(JsonTypeInfo typeInfo, JsonPropertyInfo property)
    {
        return IgnoreConditionOf(typeInfo, property) switch
        {
            JsonIgnoreCondition.WhenWritingDefault => true,

            // On a type, this condition says nothing about a number, which is always written.
            JsonIgnoreCondition.WhenWritingNull => !property.PropertyType.IsValueType || Nullable.GetUnderlyingType(property.PropertyType) is not null,
            _ => false
        };
    }

    // The attribute of the property decides, and without one that of the type that is written; the
    // serializer does not look at the base classes of the type.
    internal static JsonIgnoreCondition? IgnoreConditionOf(JsonTypeInfo typeInfo, JsonPropertyInfo property)
    {
        var ofTheProperty = property.AttributeProvider?.GetCustomAttributes(typeof(JsonIgnoreAttribute), inherit: true).OfType<JsonIgnoreAttribute>().FirstOrDefault();

        return (ofTheProperty ?? typeInfo.Type.GetCustomAttribute<JsonIgnoreAttribute>(inherit: false))?.Condition;
    }
}
