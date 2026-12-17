using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using AgentLedger.Common.Constants;
using AgentLedger.Common.Exceptions;
using AgentLedger.Common.Models;
using AgentLedger.Core.Helpers;
using Microsoft.Extensions.AI;

namespace AgentLedger.Core.Tests.Helpers;

// The JSON in these tests is what version 0.1.0 wrote, or what a later version could write; none of it
// comes from the serializer under test, so a change of the format cannot hide behind a round trip.
public class JournalSerializerTests
{
    private const string RecordedOrder = """{"OrderId":"order-1","Amount":25.00,"Note":"Gift","Label":"order-1: 25.00","State":1,"Lines":["shirt"]}""";

    #region Deserialize

    // Each change below used to resume with 0, null or an empty list in the place of a recorded value,
    // and the run went on with it, for example to a payment.
    [Theory]
    [InlineData(typeof(OrderWithARenamedParameter))]
    [InlineData(typeof(OrderWithARenamedProperty))]
    [InlineData(typeof(OrderWithoutTheAmount))]
    [InlineData(typeof(OrderWithANewParameter))]
    [InlineData(typeof(OrderWithANewNullableParameter))]
    [InlineData(typeof(OrderWithANewRequiredProperty))]
    [InlineData(typeof(OrderWithAnIgnoredParameter))]
    [InlineData(typeof(OrderWithAnotherCase))]
    [InlineData(typeof(IOrder))]
    [InlineData(typeof(OrderThatRefusesTheAmount))]
    public void Deserialize_GivenATypeThatNoLongerFits_ShouldThrowStepResultUnreadable(Type type)
    {
        // Act
        var exception = Should.Throw<AgentLedgerException>(() => Deserialize(type, """{"OrderId":"order-1","Amount":25.00}"""));

        // Assert
        exception.ErrorCode.ShouldBe(ErrorCodes.StepResultUnreadable);
        exception.InnerException.ShouldNotBeNull();
    }

    // A type that is no longer polymorphic does not know which of its cases was recorded.
    [Fact]
    public void Deserialize_GivenACaseOfATypeThatIsNoLongerPolymorphic_ShouldThrowStepResultUnreadable()
    {
        // Act & Assert
        Should.Throw<AgentLedgerException>(() => JournalSerializer.Deserialize<OrderWithoutTheAmount>("""{"$type":"gift","OrderId":"order-1"}""", "the order"))
            .ErrorCode.ShouldBe(ErrorCodes.StepResultUnreadable);
    }

    // The values that version 0.1.0 recorded for types that did not change must go on reading, or every
    // unfinished run would stop with the upgrade.
    [Fact]
    public void Deserialize_GivenAnOrderOfVersion010_ShouldReadEveryMember()
    {
        // Act
        var order = JournalSerializer.Deserialize<Order>(RecordedOrder, "the order");

        // Assert
        order.OrderId.ShouldBe("order-1");
        order.Amount.ShouldBe(25.00m);
        order.Note.ShouldBe("Gift");
        order.State.ShouldBe(OrderState.Paid);
        order.Lines.ShouldBe(["shirt"]);
    }

    // The ways to change a type while runs are unfinished, as docs/USAGE.md names them; each of them
    // must keep the recorded values.
    [Theory]
    [InlineData(typeof(OrderWithANewOptionalParameter), """OrderWithANewOptionalParameter { OrderId = order-1, Amount = 25, Currency = EUR }""")]
    [InlineData(typeof(OrderWithARenameThatKeepsTheName), """OrderWithARenameThatKeepsTheName { OrderId = order-1, Total = 25 }""")]
    [InlineData(typeof(OrderThatSkipsWhatWasRemoved), """OrderThatSkipsWhatWasRemoved { OrderId = order-1 }""")]
    [InlineData(typeof(OrderThatKeepsWhatWasRemoved), """order-1, Amount: 25""")]
    public void Deserialize_GivenATypeChangedWithCare_ShouldReadTheRecordedValues(Type type, string expected)
    {
        // Act
        var order = Deserialize(type, """{"OrderId":"order-1","Amount":25}""");

        // Assert
        order.ShouldNotBeNull().ToString().ShouldBe(expected);
    }

    // A property that is left out when it is null or the default is missing for exactly that reason.
    // Refusing it would stop a run only for some values, which no test of the host would find.
    [Fact]
    public void Deserialize_GivenAParameterThatWasLeftOutWhenEmpty_ShouldReadItAsEmpty()
    {
        // Arrange
        var json = JournalSerializer.Serialize(new OrderWithParametersLeftOutWhenEmpty("order-1", Note: null, Discount: 0));

        // Act
        var order = JournalSerializer.Deserialize<OrderWithParametersLeftOutWhenEmpty>(json, "the order");

        // Assert
        json.ShouldBe("""{"OrderId":"order-1"}""");
        order.ShouldBe(new OrderWithParametersLeftOutWhenEmpty("order-1", Note: null, Discount: 0));
    }

    // The attribute also works on the whole type, and the writer then leaves out every empty property of
    // it. Such a value must read back too, or a run stops only when the value happens to be empty.
    [Fact]
    public void Deserialize_GivenATypeThatLeavesOutWhatIsEmpty_ShouldReadItAsEmpty()
    {
        // Arrange
        var withoutNulls = new OrderWithoutNulls("order-1", Note: null, Amount: 0);
        var withoutDefaults = new OrderWithoutDefaults("order-1", Note: null, Amount: 0);
        var withoutNullsJson = JournalSerializer.Serialize(withoutNulls);
        var withoutDefaultsJson = JournalSerializer.Serialize(withoutDefaults);

        // Act & Assert
        withoutNullsJson.ShouldBe("""{"OrderId":"order-1","Amount":0}""");
        withoutDefaultsJson.ShouldBe("""{"OrderId":"order-1"}""");
        JournalSerializer.Deserialize<OrderWithoutNulls>(withoutNullsJson, "the order").ShouldBe(withoutNulls);
        JournalSerializer.Deserialize<OrderWithoutDefaults>(withoutDefaultsJson, "the order").ShouldBe(withoutDefaults);
    }

    // What such a type always writes is still missed: a number that cannot be null, and a property whose
    // own attribute says that it is never left out.
    [Theory]
    [InlineData(typeof(OrderWithoutNulls), """{"OrderId":"order-1","Note":"Gift"}""")]
    [InlineData(typeof(OrderWithAnAmountThatIsAlwaysWritten), """{"OrderId":"order-1"}""")]
    public void Deserialize_GivenATypeThatLeavesOutWhatIsEmpty_ShouldStillMissWhatItAlwaysWrites(Type type, string json)
    {
        // Act & Assert
        Should.Throw<AgentLedgerException>(() => Deserialize(type, json)).ErrorCode.ShouldBe(ErrorCodes.StepResultUnreadable);
    }

    // A later version of a package can add a member to its types. A host on the older version must still
    // go on with the run, during a rolling upgrade and after a rollback, wherever the type appears.
    [Fact]
    public void Deserialize_GivenAMemberThatALaterPackageAdded_ShouldSkipIt()
    {
        // Act
        var decision = JournalSerializer.Deserialize<ApprovalDecision>("""{"$decision":"approved","DecidedBy":"alice@example.com","Comment":"Fine.","DecidedFrom":"portal"}""", "the decision");
        var nested = JournalSerializer.Deserialize<DecidedOrder>("""{"OrderId":"order-1","Decision":{"$decision":"rejected","DecidedBy":"bob@example.com","Comment":null,"DecidedFrom":"portal"}}""", "the order");
        var response = JournalSerializer.Deserialize<ChatResponse>("""{"messages":[{"role":"assistant","contents":[{"$type":"text","text":"Approved.","language":"en"}],"priority":1}],"region":"eu"}""", "the response", JournalFormat.ModelResponse);

        // Assert
        decision.ShouldBe(new ApprovalDecision.Approved { DecidedBy = "alice@example.com", Comment = "Fine." });
        nested.Decision.ShouldBe(new ApprovalDecision.Rejected { DecidedBy = "bob@example.com" });
        response.Text.ShouldBe("Approved.");
    }

    // A decision without the person who made it is no decision, also when the reading is tolerant.
    [Fact]
    public void Deserialize_GivenADecisionWithoutAPerson_ShouldThrowStepResultUnreadable()
    {
        // Act & Assert
        Should.Throw<AgentLedgerException>(() => JournalSerializer.Deserialize<ApprovalDecision>("""{"$decision":"approved","Comment":"Fine."}""", "the decision"))
            .ErrorCode.ShouldBe(ErrorCodes.StepResultUnreadable);
    }

    // The options of a model response skip what they do not know, so the result of another step would
    // read as a response without messages.
    [Theory]
    [InlineData(RecordedOrder)]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("\"order-1\"")]
    public void Deserialize_GivenAModelResponseWithoutMessages_ShouldThrowStepResultUnreadable(string json)
    {
        // Act & Assert
        Should.Throw<AgentLedgerException>(() => JournalSerializer.Deserialize<ChatResponse>(json, "the response", JournalFormat.ModelResponse))
            .ErrorCode.ShouldBe(ErrorCodes.StepResultUnreadable);
    }

    // What JSON cannot show still reads without an error. docs/DESIGN.md section 15 lists these cases,
    // and a change of this test changes the list.
    [Fact]
    public void Deserialize_GivenAChangeThatLeavesNoTrace_ShouldReadTheDefault()
    {
        // Act
        var order = JournalSerializer.Deserialize<OrderWithSilentChanges>("""{"OrderId":"order-1","Amount":25.00,"Note":"Gift","Lines":["shirt"],"Reference":null,"State":7}""", "the order");

        // Assert
        order.Currency.ShouldBeNull();
        order.Amount.ShouldBe(0);
        order.Note.ShouldBeNull();
        order.Lines.ShouldBeEmpty();
        order.Reference.ShouldBeNull();
        order.State.ShouldBe((OrderState)7);
        JournalSerializer.Deserialize<Order>("null", "the order").ShouldBeNull();
        JournalSerializer.Deserialize<(int, string)>(JournalSerializer.Serialize((1, "shirt")), "the tuple").ShouldBe((0, null!));
    }

    #endregion

    // Calls Deserialize<type>(json) and lets its exception through as it is.
    private static object? Deserialize(Type type, string json)
    {
        return typeof(JournalSerializer)
            .GetMethod(nameof(JournalSerializer.Deserialize))!
            .MakeGenericMethod(type)
            .Invoke(obj: null, BindingFlags.DoNotWrapExceptions, binder: null, [json, "the order", null], culture: null);
    }

    private enum OrderState
    {
        Open,
        Paid
    }

    private interface IOrder
    {
        string OrderId { get; }

        decimal Amount { get; }
    }

    private sealed record Order(string OrderId, decimal Amount)
    {
        public string? Note { get; init; }

        public string Label => $"{OrderId}: {Amount}";

        public OrderState State { get; init; }

        public List<string> Lines { get; init; } = [];
    }

    private sealed record OrderWithARenamedParameter(string OrderId, decimal Total);

    private sealed record OrderWithARenamedProperty
    {
        public string? OrderId { get; init; }

        public decimal Total { get; init; }
    }

    private sealed record OrderWithoutTheAmount(string OrderId);

    private sealed record OrderWithANewParameter(string OrderId, decimal Amount, int Lines);

    private sealed record OrderWithANewNullableParameter(string OrderId, decimal Amount, string? Note);

    private sealed record OrderWithANewRequiredProperty(string OrderId, decimal Amount)
    {
        public required string Currency { get; init; }
    }

    private sealed record OrderWithAnIgnoredParameter(string OrderId, decimal Amount, [property: JsonIgnore] string Secret);

    private sealed record OrderWithAnotherCase(string OrderID, decimal Amount);

    private sealed record OrderThatRefusesTheAmount
    {
        public OrderThatRefusesTheAmount(string orderId, decimal amount)
        {
            OrderId = orderId;
            Amount = amount > 10 ? throw new ArgumentOutOfRangeException(nameof(amount)) : amount;
        }

        public string OrderId { get; }

        public decimal Amount { get; }
    }

    private sealed record OrderWithANewOptionalParameter(string OrderId, decimal Amount, string Currency = "EUR");

    private sealed record OrderWithARenameThatKeepsTheName(string OrderId, [property: JsonPropertyName("Amount")] decimal Total);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
    private sealed record OrderThatSkipsWhatWasRemoved(string OrderId);

    private sealed class OrderThatKeepsWhatWasRemoved
    {
        public string? OrderId { get; init; }

        [JsonExtensionData]
        public Dictionary<string, JsonElement> Others { get; init; } = [];

        public override string ToString()
        {
            return $"{OrderId}, {string.Join(", ", Others.Select(other => $"{other.Key}: {other.Value}"))}";
        }
    }

    private sealed record OrderWithParametersLeftOutWhenEmpty(
        string OrderId,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Note,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] decimal Discount);

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    private sealed record OrderWithoutNulls(string OrderId, string? Note, decimal Amount);

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    private sealed record OrderWithoutDefaults(string OrderId, string? Note, decimal Amount);

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    private sealed record OrderWithAnAmountThatIsAlwaysWritten(string OrderId, [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] decimal Amount);

    private sealed record DecidedOrder(string OrderId, ApprovalDecision Decision);

    private sealed record OrderWithSilentChanges(string OrderId)
    {
        // Added without the keyword required.
        public string? Currency { get; init; }

        [JsonIgnore]
        public decimal Amount { get; init; }

        public string? Note { get; private set; }

        public List<string> Lines { get; } = [];

        // Recorded as null, although the type says it cannot be.
        public string Reference { get; init; } = string.Empty;

        public OrderState State { get; init; }
    }
}
