using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using AgentLedger.Common.Constants;
using AgentLedger.Common.Exceptions;
using AgentLedger.Common.Models;
using AgentLedger.Core.Helpers;
using Microsoft.Extensions.AI;

namespace AgentLedger.Core.Tests.Helpers;

// What an input or a settled output loses in JSON without any error of the serializer, and what only
// looks different after a round trip.
public class LostValuesTests
{
    private static readonly DateTimeOffset s_orderedAt = new(2026, 12, 3, 9, 0, 0, TimeSpan.FromHours(2));

    // Each of these values reads back without an error and with a part of it gone, so a run would
    // work with a default in its place.
    public static TheoryData<string, object, string> ValuesThatLoseAPart => new()
    {
        { "value tuple", ("order-7", 45.5m), "$.Item1" },
        { "public field", new OrderWithAField { OrderId = "order-7" }, "$.OrderId" },
        { "private setter", OrderWithAPrivateSetter.Create("order-7"), "$.OrderId" },
        { "collection without a setter", new OrderWithLines { Lines = { "shirt" } }, "$.Lines" },
        { "property over a private field", new OrderWithAStatus().Pay(), "$.Status" },
        { "id made by the constructor", new OrderWithAGeneratedId(), "$.Id" },
        { "zero left out under another default", new OrderWithRetries { Retries = 0 }, "$.Retries" },
        { "order of a stack", new Stack<int>([1, 2]), "$[0]" },
        { "tuple in a list", new List<(int, string)> { (1, "shirt") }, "$[0].Item1" },
        { "tuple in a dictionary", new Dictionary<string, (int Count, string Name)> { ["first"] = (1, "shirt") }, "$.first.Item1" },
        { "field in a loose member", new OrderWithALooseMember(new OrderWithAField { OrderId = "order-7" }), "$.Details.OrderId" },
        { "derived type in a member", new OrderWithAPayment(new CardPayment(25, "4242")), "$.Payment.*" },
        { "derived type in a list", new List<Payment> { new(10), new CardPayment(25, "4242") }, "$[1].*" },
        { "internal property", new OrderWithAnInternalProperty { OrderId = "order-7" }, "$.OrderId" },
        { "member of a list type", new OrderLines { "shirt" }.For("order-7"), "OrderLines.OrderId" },
        { "member of a list type behind an interface", new OrderWithASequence(new OrderLines { "shirt" }.For("order-7")), "OrderLines.OrderId" },
        { "member of a list type in a list", new List<OrderLines> { new(), new OrderLines { "shirt" }.For("order-7") }, "OrderLines.OrderId" },
        { "field of a dictionary type", new OrderPrices { ["shirt"] = 25 }.In("EUR"), "OrderPrices.Currency" }
    };

    // Each of these values is written differently after a round trip, or looks at first as if it lost
    // something, and the workflow gets all of it. Refusing one would break a host that does nothing
    // wrong.
    public static TheoryData<string, object> ValuesThatLoseNothing => new()
    {
        { "computed property", new OrderWithComputedProperties(2, 12.5m) },
        { "property that differs at every read", new OrderWithAChangingProperty("order-7") },
        { "ignored members", new OrderWithIgnoredMembers("order-7") { Secret = "4242", Cache = 7 } },
        { "members included by an attribute", OrderWithIncludedMembers.Create("order-7", 3) },
        { "member for other readers only", new OrderWithAMemberForReaders { OrderId = "order-7", Label = "Order 7" } },
        { "field that holds nothing", new OrderWithAField() },
        { "order of the properties", new OrderWithItsOwnOrder("order-7", 25) },
        { "1.0 that reads back as 1", new OrderWithARoundedAmount(1.0m) },
        { "scale of a decimal", new Payment(25.00m) },
        { "dates", new OrderWithDates(s_orderedAt, s_orderedAt.UtcDateTime, s_orderedAt.LocalDateTime, new DateTime(2026, 12, 3, 9, 0, 0, DateTimeKind.Unspecified), new DateOnly(2026, 12, 3), TimeSpan.FromMinutes(90.5)) },
        { "dictionaries", new OrderWithDictionaries(new() { ["b"] = 1, ["a"] = 2 }, new() { [7] = "seven" }, ImmutableDictionary.CreateRange(StringComparer.OrdinalIgnoreCase, [KeyValuePair.Create("b", 1), KeyValuePair.Create("a", 2)])) },
        { "set that ignores the case", new HashSet<string>(["b", "A"], StringComparer.OrdinalIgnoreCase) },
        { "polymorphic type", new Basket([new Book("Dune"), new Shirt("M")]) },
        { "approval decision", new OrderWithADecision(new ApprovalDecision.Approved { DecidedBy = "alice@example.com", Comment = "Fine." }) },
        { "JSON element", JsonSerializer.Deserialize<JsonElement>("""{ "amount": 1.0, "name": "é", "lines": [ 1, null ] }""") },
        { "JSON node", new JsonObject { ["amount"] = 1.0m, ["lines"] = new JsonArray(1, 2) } },
        { "loose member", new OrderWithALooseMember(new Payment(25.00m)) },
        { "missing loose member", new OrderWithALooseMember(null) },
        { "extension data", new OrderWithOtherMembers { Others = { ["amount"] = JsonSerializer.SerializeToElement(1.0m) } } },
        { "derived type without members of its own", new OrderWithAPayment(new GiftPayment(25)) },
        { "sequence that can be read once", new OrderWithASequence(ReadOnce("shirt", "shoes")) },
        { "nullable and empty members", new OrderWithParametersLeftOutWhenEmpty(null, 0) },
        { "chat message", new ChatMessage(ChatRole.User, "Refund order-7?") { AuthorName = "alice", AdditionalProperties = new() { ["priority"] = 1 } } },
        { "exact numbers", new[] { double.MaxValue, 0.1, -0.0 } },
        { "collection types whose members hold nothing", new List<object> { new OrderLines { "shirt" }, new OrderPrices { ["shirt"] = 25 } } },
        { "ignored member of a list type", new OrderLines { "shirt" }.Cached(7) },
        { "ignored internal property", new OrderWithAnInternalProperty { Cache = 7 } },
        { "capacity of a list", new List<string>(100) { "shirt" } },
        { "text", "order-7" }
    };

    #region Find

    [Theory]
    [MemberData(nameof(ValuesThatLoseAPart))]
    public void Find_GivenAValueThatLosesAPart_ShouldNameIt(string reason, object value, string expectedPath)
    {
        // Act
        var lost = FindAs(value);

        // Assert
        lost.ShouldBe(expectedPath, reason);
    }

    [Theory]
    [MemberData(nameof(ValuesThatLoseNothing))]
    public void Find_GivenAValueThatLosesNothing_ShouldFindNothing(string reason, object value)
    {
        // Act & Assert
        FindAs(value).ShouldBeNull(reason);
    }

    // The declared type of a value decides what JSON writes, so a derived type loses its own members
    // also when it is the whole value.
    [Fact]
    public void Find_GivenADerivedTypeAsItsBase_ShouldFindItsMembers()
    {
        // Act & Assert
        Find<Payment>(new CardPayment(25, "4242")).ShouldBe("$.*");
        Find<Payment>(new Payment(25)).ShouldBeNull();
        Find<Payment?>(null).ShouldBeNull();
        Find<Item>(new Book("Dune")).ShouldBeNull();
    }

    // The comparison runs while the caller waits, so its time has to grow with the input and not with
    // its square. The square takes more than a minute here, the linear walk well under a second; the
    // limit leaves room for a busy machine.
    [Fact]
    public void Find_GivenALargeValue_ShouldVisitEveryElementOnce()
    {
        // Arrange
        var payments = Enumerable.Range(0, 100_000).Select(index => new Payment(index)).ToList();
        var byName = Enumerable.Range(0, 100_000).ToDictionary(index => $"order-{index}", index => index);
        var watch = Stopwatch.StartNew();

        // Act
        var lostPayment = Find(payments);
        var lostName = Find(byName);

        // Assert
        lostPayment.ShouldBeNull();
        lostName.ShouldBeNull();
        watch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(20));
    }

    #endregion

    #region FindUnwrittenField

    // A step is refused by its type, before there is a value, so the field has to be found wherever the
    // type holds it.
    [Theory]
    [InlineData(typeof((int, string)), "ValueTuple`2.Item1")]
    [InlineData(typeof((int, string)?), "ValueTuple`2.Item1")]
    [InlineData(typeof(OrderWithAField), "OrderWithAField.OrderId")]
    [InlineData(typeof(List<OrderWithAField>), "OrderWithAField.OrderId")]
    [InlineData(typeof(Dictionary<string, OrderWithAField[]>), "OrderWithAField.OrderId")]
    [InlineData(typeof(OrderWithANestedField), "OrderWithAField.OrderId")]
    [InlineData(typeof(Shape), "Square.Side")]
    public void FindUnwrittenField_GivenATypeWithAField_ShouldNameIt(Type type, string expected)
    {
        // Act & Assert
        LostValues.FindUnwrittenField(type).ShouldBe(expected);
    }

    // Refusing one of these would stop a step that loses nothing.
    [Theory]
    [InlineData(typeof(object))]
    [InlineData(typeof(string))]
    [InlineData(typeof(Guid))]
    [InlineData(typeof(DateTimeOffset?))]
    [InlineData(typeof(JsonElement))]
    [InlineData(typeof(OrderWithComputedProperties))]
    [InlineData(typeof(OrderWithIgnoredMembers))]
    [InlineData(typeof(OrderWithIncludedMembers))]
    [InlineData(typeof(OrderWithAComputedField))]
    [InlineData(typeof(OrderWithAConvertedMember))]
    [InlineData(typeof(OrderWithDictionaries))]
    [InlineData(typeof(Basket))]
    [InlineData(typeof(Category))]
    [InlineData(typeof(ChatMessage))]
    [InlineData(typeof(ApprovalDecision))]
    [InlineData(typeof(IDisposable))]
    [InlineData(typeof(Action))]
    public void FindUnwrittenField_GivenATypeThatJsonWritesWhole_ShouldFindNothing(Type type)
    {
        // Act & Assert
        LostValues.FindUnwrittenField(type).ShouldBeNull();
    }

    #endregion

    #region ReadBack

    // A computed property that needs an ignored member throws once that member is gone; the caller has
    // to see the code of the library and not a NullReferenceException.
    [Fact]
    public void ReadBack_GivenAValueThatCannotBeWrittenAgain_ShouldThrowStepResultUnreadable()
    {
        // Arrange
        var value = new OrderWithACustomer { Customer = new Payment(25) };

        // Act
        var exception = Should.Throw<AgentLedgerException>(() => JournalSerializer.ReadBack(value, JournalSerializer.Serialize(value), "the order"));

        // Assert
        exception.ErrorCode.ShouldBe(ErrorCodes.StepResultUnreadable);
        exception.InnerException.ShouldNotBeNull();
    }

    #endregion

    // Find<T>(value) with the type of the value as T, as a workflow with that input type calls it.
    private static string? FindAs(object value)
    {
        return (string?)typeof(LostValuesTests)
            .GetMethod(nameof(Find), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(value.GetType())
            .Invoke(obj: null, BindingFlags.DoNotWrapExceptions, binder: null, [value], CultureInfo.InvariantCulture);
    }

    private static string? Find<T>(T value)
    {
        var json = JournalSerializer.Serialize(value);

        return LostValues.Find(value, json, JournalSerializer.Deserialize<T>(json, "the value"));
    }

    // A sequence that is used up once it was enumerated, such as the rows of a reader.
    private static IEnumerable<string> ReadOnce(params string[] values)
    {
        var rest = new Queue<string>(values);

        return Enumerable.Range(0, int.MaxValue).TakeWhile(_ => rest.Count > 0).Select(_ => rest.Dequeue());
    }

    private sealed class OrderWithAField
    {
        public string? OrderId;
    }

    private sealed class OrderWithAnInternalProperty
    {
        internal string? OrderId { get; init; }

        [JsonIgnore]
        internal int Cache { get; init; }
    }

    private sealed class OrderLines : List<string>
    {
        public string? OrderId { get; set; }

        [JsonIgnore]
        public int Cache { get; set; }

        public string Title => $"{Count} lines";

        public OrderLines For(string orderId)
        {
            OrderId = orderId;
            return this;
        }

        public OrderLines Cached(int value)
        {
            Cache = value;
            return this;
        }
    }

    private sealed class OrderPrices : Dictionary<string, decimal>
    {
        public string? Currency;

        public OrderPrices In(string currency)
        {
            Currency = currency;
            return this;
        }
    }

    private sealed class OrderWithAPrivateSetter
    {
        public string? OrderId { get; private set; }

        public static OrderWithAPrivateSetter Create(string orderId)
        {
            return new OrderWithAPrivateSetter { OrderId = orderId };
        }
    }

    private sealed class OrderWithLines
    {
        public List<string> Lines { get; } = [];
    }

    private sealed class OrderWithAStatus
    {
        private string _status = "open";

        public string Status => _status;

        public OrderWithAStatus Pay()
        {
            _status = "paid";
            return this;
        }
    }

    private sealed class OrderWithAGeneratedId
    {
        public Guid Id { get; } = Guid.NewGuid();
    }

    private sealed class OrderWithRetries
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public int Retries { get; init; } = 3;
    }

    private sealed record OrderWithALooseMember(object? Details);

    private record Payment(decimal Amount);

    private sealed record CardPayment(decimal Amount, string Card) : Payment(Amount);

    private sealed record GiftPayment(decimal Amount) : Payment(Amount);

    private sealed record OrderWithAPayment(Payment Payment);

    private sealed record OrderWithComputedProperties(int Count, decimal Price)
    {
        public decimal Total => Count * Price;

        public (int, decimal) Parts => (Count, Price);

        public IEnumerable<string> Labels => [$"{Count} pieces"];
    }

    private sealed record OrderWithAChangingProperty(string OrderId)
    {
        private static int s_reads;

        public int Age => Interlocked.Increment(ref s_reads);

        public Guid Stamp => Guid.NewGuid();
    }

    private sealed record OrderWithIgnoredMembers(string OrderId)
    {
        [JsonIgnore]
        public int Cache;

        [JsonIgnore]
        public string? Secret { get; init; }
    }

    private sealed class OrderWithIncludedMembers
    {
        [JsonInclude]
        public int Lines;

        [JsonInclude]
        public string? OrderId { get; private set; }

        // As the types of Microsoft.Extensions.AI store their experimental members.
        [JsonInclude]
        [JsonPropertyName("currency")]
        internal string? CurrencyCore { get; set; }

        public static OrderWithIncludedMembers Create(string orderId, int lines)
        {
            return new OrderWithIncludedMembers { OrderId = orderId, Lines = lines, CurrencyCore = "EUR" };
        }
    }

    private sealed class OrderWithAMemberForReaders
    {
        public string? OrderId { get; init; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenReading)]
        public string? Label { get; init; }
    }

    private sealed record OrderWithItsOwnOrder([property: JsonPropertyOrder(2)] string OrderId, [property: JsonPropertyOrder(1)] decimal Amount);

    private sealed record OrderWithARoundedAmount([property: JsonConverter(typeof(DoubleConverter))] decimal Amount);

    private sealed record OrderWithDates(DateTimeOffset At, DateTime Utc, DateTime Local, DateTime Unspecified, DateOnly Day, TimeSpan Took);

    private sealed record OrderWithDictionaries(Dictionary<string, int> ByName, SortedDictionary<int, string> ByNumber, ImmutableDictionary<string, int> Fixed);

    [JsonDerivedType(typeof(Book), "book")]
    [JsonDerivedType(typeof(Shirt), "shirt")]
    private abstract record Item;

    private sealed record Book(string Title) : Item;

    private sealed record Shirt(string Size) : Item;

    private sealed record Basket(IReadOnlyList<Item> Items);

    private sealed record OrderWithADecision(ApprovalDecision Decision);

    private sealed class OrderWithOtherMembers
    {
        [JsonExtensionData]
        public Dictionary<string, JsonElement> Others { get; init; } = [];
    }

    private sealed record OrderWithASequence(IEnumerable<string> Lines);

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    private sealed record OrderWithParametersLeftOutWhenEmpty(string? Note, decimal Discount);

    private sealed class OrderWithACustomer
    {
        [JsonIgnore]
        public Payment? Customer { get; init; }

        public decimal Paid => Customer!.Amount;
    }

    private sealed record OrderWithANestedField(string Id, OrderWithAField? Details);

    [JsonDerivedType(typeof(Square), "square")]
    private abstract class Shape;

    private sealed class Square : Shape
    {
        public int Side = 1;
    }

    // The constructor computes the field again when the value is read.
    private sealed class OrderWithAComputedField(decimal amount)
    {
        public readonly decimal Tax = amount / 5;

        public decimal Amount { get; } = amount;
    }

    private sealed class OrderWithAConvertedMember
    {
        [JsonConverter(typeof(FieldConverter))]
        public OrderWithAField? Details { get; init; }
    }

    private sealed record Category(string Name, Category? Parent, List<Category> Children);

    private sealed class FieldConverter : JsonConverter<OrderWithAField>
    {
        public override OrderWithAField Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            return new OrderWithAField { OrderId = reader.GetString() };
        }

        public override void Write(Utf8JsonWriter writer, OrderWithAField value, JsonSerializerOptions options)
        {
            writer.WriteStringValue(value.OrderId);
        }
    }

    // Reads a number without its scale, so 1.0 is written again as 1.
    private sealed class DoubleConverter : JsonConverter<decimal>
    {
        public override decimal Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            return (decimal)reader.GetDouble();
        }

        public override void Write(Utf8JsonWriter writer, decimal value, JsonSerializerOptions options)
        {
            writer.WriteNumberValue(value);
        }
    }
}
