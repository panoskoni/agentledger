using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace AgentLedger.Core.Helpers;

/// <summary>
/// Finds what a value loses on its way through JSON without an error: the parts of a value tuple,
/// public fields, internal properties and the members that a collection type adds to its items, which
/// are never written, and members that are written and not read back, such as a property with a private
/// setter or a collection without one.
/// </summary>
internal static class LostValues
{
    // Stands in a path for the members of a derived type that the declared type does not know.
    private const string MembersOfADerivedType = "*";

    // The members that the collections of the value being written add to their items. Writing is
    // synchronous, so the thread tells one comparison from another.
    [ThreadStatic]
    private static List<CollectionMember>? s_collectionMembers;

    private static readonly ConcurrentDictionary<Type, string?> s_unwrittenFields = new();
    private static readonly ConcurrentDictionary<Type, MemberInfo[]> s_membersOfCollections = new();
    private static readonly JsonSerializerOptions s_everyMember = CreateOptionsWithEveryMember();

    /// <summary>
    /// The path of the first value that was lost or changed between the value a caller gave and the
    /// one that was read back from its JSON, or <c>null</c> when nothing was.
    /// </summary>
    /// <remarks>
    /// - The values are compared and not the types, so a type with a computed property or with a field
    ///   that holds nothing is no loss. A member with a plain <c>[JsonIgnore]</c> is left out: its type
    ///   says that it does not matter.
    /// - The given value is written once more after the one that was read back. A member that the given
    ///   value itself writes differently now, such as an age that is computed from the clock, says
    ///   nothing about a loss and is passed over.
    /// </remarks>
    /// <param name="given">The value of the caller.</param>
    /// <param name="json">What the journal stores for it.</param>
    /// <param name="readBack">The value as it was read from <paramref name="json"/>.</param>
    public static string? Find<T>(T given, string json, T readBack)
    {
        using var stored = JsonDocument.Parse(json);
        var (after, membersAfter) = Write(readBack);
        using var documentAfter = after;
        var (before, membersBefore) = Write(given);
        using var documentBefore = before;

        return Find(stored.RootElement, after.RootElement, before.RootElement, "$") ?? FindInCollections(membersAfter, membersBefore);
    }

    /// <summary>
    /// The first public field, at any depth of a type, that JSON does not write, or <c>null</c> when
    /// there is none. It needs no value, so it can be asked before the work that makes one.
    /// </summary>
    /// <remarks>
    /// A field that its type ignores or includes with an attribute does not count, and neither does a
    /// read-only one, which its constructor may compute again.
    /// </remarks>
    public static string? FindUnwrittenField(Type type)
    {
        return s_unwrittenFields.GetOrAdd(type, static type => FindUnwrittenField(type, []));
    }

    // What the journal stores is what the value has to read back as. A field is not stored, so for a
    // field the given value says it.
    private static string? Find(JsonElement? stored, JsonElement? after, JsonElement? before, string path)
    {
        // Every element is visited once. A lookup by name or by index walks the JSON from its start, which
        // takes minutes for an input of some hundred thousand entries.
        if (after is { ValueKind: JsonValueKind.Object } objectAfter
            && before is { ValueKind: JsonValueKind.Object } objectBefore
            && stored is null or { ValueKind: JsonValueKind.Object })
        {
            var storedMembers = MembersOf(stored);
            var afterMembers = MembersOf(objectAfter);
            var beforeMembers = MembersOf(objectBefore);

            return storedMembers.Keys
                .Concat(afterMembers.Keys)
                .Concat(beforeMembers.Keys)
                .Distinct(StringComparer.Ordinal)
                .Select(name => Find(Member(storedMembers, name), Member(afterMembers, name), Member(beforeMembers, name), $"{path}.{name}"))
                .FirstOrDefault(lost => lost is not null);
        }

        if (after is { ValueKind: JsonValueKind.Array } arrayAfter
            && before is { ValueKind: JsonValueKind.Array } arrayBefore
            && arrayAfter.GetArrayLength() == arrayBefore.GetArrayLength()
            && (stored is null || (stored is { ValueKind: JsonValueKind.Array } arrayStored && arrayStored.GetArrayLength() == arrayAfter.GetArrayLength())))
        {
            var storedItems = stored is { } items
                ? items.EnumerateArray().Select(item => (JsonElement?)item)
                : Enumerable.Repeat<JsonElement?>(null, arrayAfter.GetArrayLength());

            return storedItems
                .Zip(arrayAfter.EnumerateArray(), arrayBefore.EnumerateArray())
                .Select((item, index) => Find(item.First, item.Second, item.Third, $"{path}[{index}]"))
                .FirstOrDefault(lost => lost is not null);
        }

        var expected = stored ?? before;

        return !AreSame(after, expected) && AreSame(before, expected) ? path : null;
    }

    // In the order of the JSON. The last of two members with one name counts, as it does for a reader.
    private static OrderedDictionary<string, JsonElement> MembersOf(JsonElement? element)
    {
        var members = new OrderedDictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var member in element?.EnumerateObject() ?? default)
        {
            members[member.Name] = member.Value;
        }

        return members;
    }

    private static (JsonDocument Document, List<CollectionMember> CollectionMembers) Write<T>(T value)
    {
        var members = s_collectionMembers = [];
        try
        {
            return (JsonSerializer.SerializeToDocument(value, s_everyMember), members);
        }
        finally
        {
            s_collectionMembers = null;
        }
    }

    // Both values are written in the same order, and only members that hold something are in the lists,
    // so the first difference is a loss.
    private static string? FindInCollections(List<CollectionMember> after, List<CollectionMember> before)
    {
        var same = after.Zip(before).TakeWhile(pair => pair.First == pair.Second).Count();

        return before.Concat(after.Skip(before.Count)).Skip(same).FirstOrDefault()?.Name;
    }

    private static JsonElement? Member(OrderedDictionary<string, JsonElement> members, string name)
    {
        return members.TryGetValue(name, out var member) ? member : null;
    }

    private static bool AreSame(JsonElement? first, JsonElement? second)
    {
        return first is { } one && second is { } other ? JsonElement.DeepEquals(one, other) : first is null && second is null;
    }

    private static string? FindUnwrittenField(Type type, HashSet<Type> seen)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (!seen.Add(type))
        {
            return null;
        }

        JsonTypeInfo typeInfo;
        try
        {
            typeInfo = s_everyMember.GetTypeInfo(type);
        }
        catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException or ArgumentException)
        {
            // A type that JSON cannot describe fails when its value is written or read, with an error
            // that names the cause.
            return null;
        }

        if (typeInfo.Kind is JsonTypeInfoKind.Enumerable or JsonTypeInfoKind.Dictionary)
        {
            return typeInfo.ElementType is { } elementType ? FindUnwrittenField(elementType, seen) : null;
        }

        foreach (var property in typeInfo.Properties.Where(property => property.Get is not null))
        {
            if (property.AttributeProvider is FieldInfo { IsInitOnly: false } field && !field.IsDefined(typeof(JsonIncludeAttribute)))
            {
                return $"{type.Name}.{field.Name}";
            }

            // A property that is not read back, such as a computed one, has nothing to lose, and one
            // with a converter of its own does not follow the contract of its type.
            if ((property.Set is not null || property.AssociatedParameter is not null)
                && property.CustomConverter is null
                && FindUnwrittenField(property.PropertyType, seen) is { } nested)
            {
                return nested;
            }
        }

        return (typeInfo.PolymorphismOptions?.DerivedTypes ?? [])
            .Select(derived => FindUnwrittenField(derived.DerivedType, seen))
            .FirstOrDefault(field => field is not null);
    }

    private static JsonSerializerOptions CreateOptionsWithEveryMember()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.General)
        {
            IncludeFields = true,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { ShowWhatIsLost } }
        };
        options.MakeReadOnly();

        return options;
    }

    private static void ShowWhatIsLost(JsonTypeInfo typeInfo)
    {
        if (typeInfo.Kind is JsonTypeInfoKind.Enumerable or JsonTypeInfoKind.Dictionary)
        {
            // JSON writes only the items. The callback gets the collection itself, also when it is
            // declared as an interface.
            typeInfo.OnSerializing = AddMembersOfCollection;
            return;
        }

        if (typeInfo.Kind is not JsonTypeInfoKind.Object)
        {
            return;
        }

        // Written for other readers of the JSON and never read back, because its type says so.
        foreach (var property in typeInfo.Properties.Where(property => JournalFormat.IgnoreConditionOf(typeInfo, property) is JsonIgnoreCondition.WhenReading).ToList())
        {
            typeInfo.Properties.Remove(property);
        }

        foreach (var property in typeInfo.Type.GetProperties(BindingFlags.Instance | BindingFlags.NonPublic).Where(IsInternalState))
        {
            if (typeInfo.Properties.All(member => member.Name != property.Name))
            {
                var member = typeInfo.CreateJsonPropertyInfo(property.PropertyType, property.Name);
                member.Get = property.GetValue;
                typeInfo.Properties.Add(member);
            }
        }

        // JSON writes a value by the type it is declared as, unless that type names its derived types.
        if (typeInfo.Type is { IsSealed: false, IsValueType: false })
        {
            var members = typeInfo.CreateJsonPropertyInfo(typeof(string[]), MembersOfADerivedType);
            members.Get = value => MembersBeyond(typeInfo, value.GetType());
            members.ShouldSerialize = (_, beyond) => beyond is not null;
            typeInfo.Properties.Add(members);
        }
    }

    // A private property is the business of its type, which may fill it again at any time. An internal
    // one is set by the code around the type, such as the caller that gives the input.
    private static bool IsInternalState(PropertyInfo property)
    {
        return property.GetMethod is { IsAssembly: true } or { IsFamilyOrAssembly: true } && IsState(property);
    }

    private static bool IsState(PropertyInfo property)
    {
        return property is { GetMethod: not null, SetMethod: not null }
            && property.GetIndexParameters().Length == 0
            && !IsIgnored(property);
    }

    private static bool IsIgnored(MemberInfo member)
    {
        return member.GetCustomAttribute<JsonIgnoreAttribute>() is { Condition: JsonIgnoreCondition.Always };
    }

    private static void AddMembersOfCollection(object collection)
    {
        foreach (var member in s_membersOfCollections.GetOrAdd(collection.GetType(), FindMembersOfCollection))
        {
            var (type, value) = member is PropertyInfo property
                ? (property.PropertyType, property.GetValue(collection))
                : (((FieldInfo)member).FieldType, ((FieldInfo)member).GetValue(collection));

            if (value is not null && !(type.IsValueType && value.Equals(RuntimeHelpers.GetUninitializedObject(type))))
            {
                s_collectionMembers?.Add(new CollectionMember($"{collection.GetType().Name}.{member.Name}", JsonSerializer.Serialize(value, type, s_everyMember)));
            }
        }
    }

    // What the collections of .NET have themselves, such as a capacity, says nothing about the value.
    private static MemberInfo[] FindMembersOfCollection(Type type)
    {
        const BindingFlags everyMember = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        var properties = type.GetProperties(everyMember).Where(property => property.GetMethod is { IsPublic: true } ? IsState(property) : IsInternalState(property));
        var fields = type.GetFields(everyMember).Where(field => field is { IsPublic: true, IsInitOnly: false } && !IsIgnored(field));

        return [.. properties.Concat<MemberInfo>(fields).Where(member => member.DeclaringType?.Namespace?.Split('.')[0] is not "System")];
    }

    private static string[]? MembersBeyond(JsonTypeInfo declared, Type actual)
    {
        if (actual == declared.Type)
        {
            return null;
        }

        string[] members = [.. s_everyMember.GetTypeInfo(actual).Properties.Where(property => property.Get is not null).Select(property => property.Name).Except(declared.Properties.Select(property => property.Name))];

        return members.Length > 0 ? members : null;
    }

    // A member that a collection type adds to its items, such as the customer of a list of lines.
    private sealed record CollectionMember(string Name, string Json);
}
